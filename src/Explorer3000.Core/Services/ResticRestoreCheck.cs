using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// „restic restore” domyślnie nadpisuje istniejące pliki (przywracanie do „/” - także oryginały). Przed przywróceniem do
/// niepustego folderu sprawdzamy więc, które pliki migawki już w nim są, i okno pyta. Lista z „restic ls” (działa też
/// w starszych wersjach restic, które nie mają „--overwrite”).
/// </summary>
public static class ResticRestoreCheck
{
    const int ExampleLimit = 5;

    public sealed record Conflicts(int Count, IReadOnlyList<string> Examples);

    /// <summary>Pusty albo nieistniejący folder - nie ma czego nadpisać, więc listy migawki nie trzeba.</summary>
    public static bool CanOverwrite(string target) => Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any();

    /// <summary>Pliki migawki, które już są w <paramref name="target"/> i które przywrócenie zastąpi.</summary>
    public static Conflicts Find(SyncJob job, string snapshotId, string target, CancellationToken ct = default)
    {
        if (!CanOverwrite(target)) return new(0, []);
        var pass = SyncBackups.Secrets?.Get(ResticBackup.PasswordTarget(job));
        if (string.IsNullOrEmpty(pass))
            throw new InvalidOperationException(L.T("Brak hasła repozytorium restic w magazynie haseł systemu - ustaw je w edytorze zadania."));
        var env = new Dictionary<string, string> { ["RESTIC_REPOSITORY"] = job.Backup!.Target.Trim(), ["RESTIC_PASSWORD"] = pass };
        int count = 0;
        var examples = new List<string>();
        // Wiersz po wierszu: migawka z milionem plików to setki MB listy.
        ExternalTool.Check(ExternalTool.Exe("restic"), new[] { "ls", "--json", snapshotId }, ct, env, line =>
        {
            if (Existing(line, target) is not { } file) return;
            count++;
            if (examples.Count < ExampleLimit) examples.Add(file);
        }, TimeSpan.FromMinutes(30), keepOutput: false);
        return new(count, examples);
    }

    /// <summary>Wiersz „restic ls --json”: plik albo dowiązanie, pod którego miejscem w <paramref name="target"/> coś już jest.</summary>
    public static string? Existing(string line, string target)
    {
        if (!line.StartsWith('{')) return null;
        using var doc = JsonDocument.Parse(line);
        var node = doc.RootElement;
        // Pierwszy wiersz to opis migawki (bez „type”); foldery są łączone z istniejącymi, nie zastępowane.
        if (!node.TryGetProperty("type", out var type) || type.GetString() == "dir") return null;
        if (!node.TryGetProperty("path", out var path) || path.GetString() is not { Length: > 0 } source) return null;
        var destination = Destination(target, source);
        return PathUtil.Exists(destination) ? destination : null;
    }

    /// <summary>Gdzie restic zapisze ścieżkę z migawki („/home/x”, w Windows „/C/Users/x”) w folderze docelowym.</summary>
    public static string Destination(string target, string snapshotPath) =>
        Path.Combine(target, snapshotPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
}
