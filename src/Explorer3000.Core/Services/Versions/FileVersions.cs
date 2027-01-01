using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Wcześniejsza wersja pliku albo folderu, skądkolwiek pochodzi.</summary>
/// <param name="From">Skąd, np. „migawka snappera nr 123”.</param>
/// <param name="Saved">Kiedy zrobiono migawkę albo kopię.</param>
/// <param name="Modified">Czas modyfikacji samego pliku.</param>
public sealed record FileVersion(string From, DateTime Saved, DateTime Modified, long Size, bool IsDirectory)
{
    /// <summary>Gdzie leży, jeśli da się ją czytać wprost.</summary>
    public string? Path { get; init; }

    /// <summary>
    /// Wydobywa ją do podanego, pustego folderu i zwraca ścieżkę (gdy nie ma <see cref="Path"/>). Kopia ma czas i prawa oryginału.
    /// </summary>
    public Func<string, CancellationToken, string>? Extract { get; init; }

    /// <summary>Ile zapisów ma tę samą zawartość (migawki co godzinę powtarzają plik, który się nie zmienił).</summary>
    public int Repeats { get; init; } = 1;
    /// <summary>Taka sama jak plik, który leży tu teraz.</summary>
    public bool IsCurrent { get; init; }

    /// <summary>Czym różni się od pliku, który leży tu teraz: „starsza, mniejsza o 1,2 MB”. Pusty, gdy pliku już nie ma.</summary>
    public string Against(FileInfo? now)
    {
        if (now is not { Exists: true } || IsDirectory) return "";
        if (IsCurrent) return L.T("taka sama jak teraz");
        var age = FileDate.Local(now) - Modified;
        string when = age.Duration() <= FileVersions.Same ? L.T("ta sama data") : age > TimeSpan.Zero ? L.T("starsza") : L.T("nowsza");
        long more = Size - now.Length;
        return when + ", " + (more == 0 ? L.T("ten sam rozmiar") : more > 0 ? L.T($"większa o {Fmt.Size(more)}") : L.T($"mniejsza o {Fmt.Size(-more)}"));
    }
}

/// <summary>Miejsce, w którym mogą być wcześniejsze wersje.</summary>
/// <param name="Title">Do paska stanu, np. „kopia restic „Dom””.</param>
/// <param name="Find">Null: zajrzeć się nie da, a <paramref name="Hint"/> mówi, co z tym zrobić.</param>
public sealed record FileVersionSource(string Title, Func<CancellationToken, IReadOnlyList<FileVersion>>? Find)
{
    public string? Hint { get; init; }
    /// <summary>Polecenie do skopiowania, o którym mówi <see cref="Hint"/>.</summary>
    public string? Command { get; init; }
    /// <summary>System zapyta o hasło administratora, więc zaglądać tylko na prośbę użytkownika.</summary>
    public bool AsksPassword { get; init; }
}

/// <summary>
/// Wcześniejsze wersje jednego pliku albo folderu: migawki btrfs (snapper i program), kopie restic i wersje
/// z synchronizacji. Samo szukanie niczego nie zmienia.
/// </summary>
public static class FileVersions
{
    /// <summary>Czasy modyfikacji w tej tolerancji to ta sama wersja (FAT zapisuje co 2 s).</summary>
    internal static readonly TimeSpan Same = TimeSpan.FromSeconds(2);

    /// <summary>Gdzie szukać wersji tej ścieżki. Szybkie: nic jeszcze nie przegląda.</summary>
    public static IReadOnlyList<FileVersionSource> Sources(string path, IReadOnlyList<SyncJob> jobs)
    {
        path = PathUtil.Normalize(path);
        return [.. SnapshotVersions.Sources(path), .. SyncFileVersions.Sources(path, jobs), .. ResticVersions.Sources(path, jobs)];
    }

    /// <summary>
    /// Lista dla okna: jedna pozycja na zawartość, od najnowszej. Foldery zostają wszystkie, bo ich data nie mówi, czy
    /// w środku coś się zmieniło.
    /// </summary>
    public static IReadOnlyList<FileVersion> Merge(IEnumerable<FileVersion> found, string path)
    {
        var all = found.ToList();
        var result = all.Where(v => v.IsDirectory).OrderByDescending(v => v.Saved).ToList();
        var now = new FileInfo(path) is { Exists: true } file ? file : null;
        foreach (var size in all.Where(v => !v.IsDirectory).GroupBy(v => v.Size))
        {
            var group = new List<FileVersion>();
            void Close()
            {
                if (group.Count == 0) return;
                // Ta, którą można czytać wprost, a z takich najnowszy zapis.
                var best = group.OrderByDescending(v => v.Path != null).ThenByDescending(v => v.Saved).First();
                bool current = now != null && now.Length == best.Size && (FileDate.Local(now) - best.Modified).Duration() <= Same;
                result.Add(best with { Repeats = group.Count, IsCurrent = current });
                group.Clear();
            }
            foreach (var v in size.OrderBy(v => v.Modified))
            {
                if (group.Count > 0 && v.Modified - group[0].Modified > Same) Close();
                group.Add(v);
            }
            Close();
        }
        return result.OrderByDescending(v => v.IsDirectory ? v.Saved : v.Modified).ToList();
    }

    /// <summary>Nazwa dla wersji położonej obok obecnego pliku.</summary>
    public static string NameBeside(string path, FileVersion version) =>
        Sync.SyncVersionsBrowser.CopyName(Path.GetFileName(path), version.IsDirectory ? version.Saved : version.Modified);

    /// <summary>Plan przywrócenia wersji z <paramref name="source"/> obok obecnego pliku, pod nazwą z datą.</summary>
    public static TransferPlan RestorePlan(FileVersion version, string source, string path, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(path)!;
        var plan = new TransferPlan { TargetDir = folder, IsArranged = true, TemporarySource = version.Path == null };
        var dest = Path.Combine(folder, NameBeside(path, version));
        Transfer.Add(plan, source, PathUtil.Exists(dest) ? PathUtil.UniqueName(dest, version.IsDirectory) : dest, version.IsDirectory, ct);
        return plan;
    }

    /// <summary>
    /// Gotowa kopia wersji staje na miejscu obecnego pliku, a on idzie do kosza. Wcześniej nic się z nim nie dzieje, a gdy
    /// zamiana się nie uda, wraca.
    /// </summary>
    public static (TransferDone Step, TrashItem? Old) PutInPlace(TransferDone copy, string path, Func<string, TrashItem> toTrash, Func<TrashItem, string> restore)
    {
        var old = PathUtil.Exists(path) ? toTrash(path) : null;
        try { File.Move(copy.Dest, path); }
        catch when (old != null)
        {
            restore(old);
            throw;
        }
        return (copy with { Dest = path, Created = [.. copy.Created.Select(c => c with { Path = path, Stamp = FileStamp.Of(path) ?? c.Stamp })] }, old);
    }
}
