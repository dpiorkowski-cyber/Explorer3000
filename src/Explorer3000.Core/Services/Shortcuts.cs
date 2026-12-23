using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Utworzony skrót: Cofnij usuwa go tylko wtedy, gdy wciąż jest tym samym skrótem.</summary>
public sealed record ShortcutItem(string Path, string Target, FileStamp Stamp);

/// <param name="Created">Ścieżki utworzonych skrótów (na dysku albo adresy na serwerze).</param>
/// <param name="Undoable">To, co da się cofnąć; skrótów na serwerze tu nie ma, jak innych operacji na serwerze.</param>
public sealed record ShortcutResult(List<string> Created, List<ShortcutItem> Undoable, List<string> Errors);

/// <summary>
/// Tworzenie skrótów do plików i folderów. Linux i serwer SFTP: dowiązanie symboliczne z pełną ścieżką celu, więc
/// skrót działa dalej po przeniesieniu go gdzie indziej. Windows: plik <c>.lnk</c> (<see cref="ShellLink"/>).
/// Istniejącego pliku skrót nigdy nie zastępuje, dostaje wtedy kolejną nazwę.
/// </summary>
public static class Shortcuts
{
    /// <summary>Powód, dla którego skrótów do tych elementów nie da się utworzyć w tym folderze; null - da się.</summary>
    /// <param name="folder">Null: obok każdego z elementów.</param>
    public static string? WhyNot(IReadOnlyList<string> targets, string? folder)
    {
        if (targets.Any(Archives.IsEntry) || folder != null && Archives.IsInside(folder))
            return L.T("Skrótu do pliku w archiwum ani wewnątrz archiwum nie da się utworzyć. Najpierw wypakuj pliki.");
        folder ??= targets.FirstOrDefault(RemotePath.IsRemote);
        if (!RemotePath.IsRemote(folder))
            return targets.Any(RemotePath.IsRemote) ? L.T("Skrót na dysku nie może prowadzić do pliku na serwerze.") : null;
        if (!RemotePath.TryParse(folder, out var server) || server.Protocol != RemoteProtocol.Sftp)
            return L.T("Skróty na serwerze działają tylko przez SFTP.");
        return targets.All(t => RemotePath.TryParse(t, out var p) && string.Equals(p.Authority, server.Authority, StringComparison.OrdinalIgnoreCase))
            ? null
            : L.T("Skrót na serwerze może prowadzić tylko do pliku albo folderu na tym samym serwerze.");
    }

    /// <summary>Tworzy skróty; błąd jednego nie zatrzymuje reszty. Wcześniej trzeba zapytać <see cref="WhyNot"/>.</summary>
    /// <param name="folder">Null: obok każdego z elementów.</param>
    public static Task<ShortcutResult> CreateAsync(IReadOnlyList<string> targets, string? folder, CancellationToken ct = default) =>
        targets.Any(RemotePath.IsRemote) ? CreateRemoteAsync(targets, folder, ct) : Task.Run(() => Create(targets, folder, ct), CancellationToken.None);

    internal static ShortcutResult Create(IReadOnlyList<string> targets, string? folder, CancellationToken ct = default)
    {
        var result = new ShortcutResult(new(), new(), new());
        foreach (var target in targets)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                WinNames.Check(target);
                if (!FsEntry.Exists(target)) throw new FileNotFoundException(L.T($"Element „{PathUtil.DisplayName(target)}” już nie istnieje."));
                var dir = folder ?? Path.GetDirectoryName(target.TrimEnd(Path.DirectorySeparatorChar)) ?? target;
                foreach (var name in Names(PathUtil.DisplayName(target), Directory.Exists(target)))
                {
                    var path = Path.Combine(dir, name);
                    if (FsEntry.Exists(path)) continue;
                    try { Make(target, path); }
                    catch (IOException) when (FsEntry.Exists(path)) { continue; } // ktoś zajął nazwę w tej chwili
                    Add(result, target, path);
                    break;
                }
            }
            catch (Exception ex) { result.Errors.Add($"{PathUtil.DisplayName(target)}: {ex.Message}"); }
        }
        return result;
    }

    static void Add(ShortcutResult result, string target, string path)
    {
        result.Created.Add(path);
        if (FileStamp.Of(path) is { } stamp) result.Undoable.Add(new ShortcutItem(path, target, stamp));
    }

    static void Make(string target, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            ShellLink.Create(target, path);
            return;
        }
        try { File.CreateSymbolicLink(path, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !FsEntry.Exists(path))
        {
            throw new IOException(L.T($"nie udało się utworzyć dowiązania (dysk docelowy go nie obsługuje albo brak uprawnień): {ex.Message}"), ex);
        }
    }

    static async Task<ShortcutResult> CreateRemoteAsync(IReadOnlyList<string> targets, string? folder, CancellationToken ct)
    {
        var result = new ShortcutResult(new(), new(), new());
        var taken = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            var label = RemotePath.Name(target);
            try
            {
                ct.ThrowIfCancellationRequested();
                var entry = await Remote.StatAsync(target, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Element „{label}” już nie istnieje."));
                var dir = folder ?? RemotePath.Parent(target) ?? target;
                if (!taken.TryGetValue(dir, out var names))
                    taken[dir] = names = (await Remote.ListAsync(dir, ct).ConfigureAwait(false)).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
                var name = Names(label, entry.IsDirectory, windows: false).First(n => !names.Contains(n));
                var path = RemotePath.Combine(dir, name);
                await Remote.CreateLinkAsync(target, path, ct).ConfigureAwait(false);
                names.Add(name);
                result.Created.Add(path);
            }
            // Anulowane logowanie albo „Przerwij” kończy całość - inaczej pytanie wracałoby przy każdym elemencie.
            catch (OperationCanceledException ex) when (ct.IsCancellationRequested || ex is RemoteCancelledException) { break; }
            catch (Exception ex) { result.Errors.Add($"{label}: {ex.Message}"); }
        }
        return result;
    }

    /// <summary>
    /// Kolejne nazwy do wypróbowania. Linux i serwer: najpierw nazwa celu (wolna w innym folderze), potem
    /// „raport - skrót.pdf” - z rozszerzeniem na końcu, żeby skrót otwierał się tym samym programem.
    /// Windows: „raport.pdf - skrót.lnk”, jak w Eksploratorze.
    /// </summary>
    internal static IEnumerable<string> Names(string target, bool isDirectory, bool? windows = null)
    {
        bool lnk = windows ?? OperatingSystem.IsWindows();
        // Dysk („C:\”) i katalog główny nie mają nazwy, która mogłaby być nazwą pliku.
        if (target.EndsWith('/') || lnk && target.EndsWith('\\')) target = target.TrimEnd('/', '\\', ':') is { Length: > 0 } drive ? drive : L.T("Dysk");
        if (!lnk) yield return target;
        for (int i = 1; ; i++)
        {
            var tail = L.T(" - skrót") + (i == 1 ? "" : $" ({i})");
            yield return lnk ? PathUtil.WithTail(target, true, tail + ".lnk") : PathUtil.WithTail(target, isDirectory, tail);
        }
    }

    /// <summary>Usuwa utworzone skróty (Cofnij). Podmieniony w międzyczasie na co innego zostaje. Cel zawsze zostaje.</summary>
    public static (List<ShortcutItem> Done, List<string> Errors) Undo(IReadOnlyList<ShortcutItem> items)
    {
        var done = new List<ShortcutItem>();
        var errors = new List<string>();
        foreach (var item in items)
        {
            var name = Path.GetFileName(item.Path);
            try
            {
                if (!FsEntry.Exists(item.Path)) errors.Add(L.T($"{name}: już go nie ma w pierwotnym miejscu"));
                else if (!IsSame(item)) errors.Add(L.T($"{name}: to już nie ten sam skrót, zostaje"));
                else
                {
                    File.Delete(item.Path);
                    done.Add(item);
                }
            }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }
        return (done, errors);
    }

    static bool IsSame(ShortcutItem item) => OperatingSystem.IsWindows()
        ? !Directory.Exists(item.Path) && FileStamp.Of(item.Path) is { } now && item.Stamp.Unchanged(now)
        : FsEntry.LinkTarget(item.Path) == item.Target;

    /// <summary>Tworzy cofnięte skróty jeszcze raz, pod tymi samymi nazwami (Ponów).</summary>
    public static ShortcutResult Redo(IReadOnlyList<ShortcutItem> items)
    {
        var result = new ShortcutResult(new(), new(), new());
        foreach (var item in items)
        {
            var name = Path.GetFileName(item.Path);
            try
            {
                if (FsEntry.Exists(item.Path)) throw new IOException(L.T($"Plik „{name}” już istnieje."));
                Make(item.Target, item.Path);
                Add(result, item.Target, item.Path);
            }
            catch (Exception ex) { result.Errors.Add($"{name}: {ex.Message}"); }
        }
        return result;
    }
}
