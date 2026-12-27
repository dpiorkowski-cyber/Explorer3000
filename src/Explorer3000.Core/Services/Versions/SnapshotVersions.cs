using System.Globalization;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Wersje z migawek btrfs: snappera (<c>.snapshots</c>) i programu (<c>.explorer3000-migawki</c>).</summary>
static partial class SnapshotVersions
{
    internal const string Snapper = ".snapshots", Own = ".explorer3000-migawki";

    [GeneratedRegex(@"<date>([0-9: -]+)</date>", RegexOptions.CultureInvariant)]
    private static partial Regex SnapperDate();

    /// <summary>Podwolumen z migawkami i ścieżka pliku w nim; null, gdy ten plik nie jest w żadnym.</summary>
    internal static (string Root, string Relative)? Locate(string path, IReadOnlyList<MountEntry> mounts)
    {
        if (Path.GetDirectoryName(path) is not { } folder) return null;
        var real = Path.Combine(FsEntry.RealPath(folder), Path.GetFileName(path));
        // Osobno zamontowany podwolumen nie wchodzi do migawki tego, który jest nad nim.
        var mount = FileSystems.MountOf(real, mounts)?.MountPoint;
        for (var at = Path.GetDirectoryName(real); at != null; at = Path.GetDirectoryName(at))
        {
            if (Path.GetFileName(at) is Snapper or Own) return null; // to już jest migawka
            if (!Directory.Exists(Path.Combine(at, Snapper)) && !Directory.Exists(Path.Combine(at, Own))) continue;
            return mount == null || FileSystems.MountOf(at, mounts)?.MountPoint == mount ? (at, Path.GetRelativePath(at, real)) : null;
        }
        return null;
    }

    public static IEnumerable<FileVersionSource> Sources(string path)
    {
        if (!OperatingSystem.IsLinux() || Locate(path, FileSystems.Mounts()) is not var (root, relative)) yield break;
        bool closed = Directory.Exists(Path.Combine(root, Snapper)) && !CanList(Path.Combine(root, Snapper));
        yield return new FileVersionSource(L.T("migawki btrfs"), ct => Find(root, relative, ct));
        if (!closed) yield break;
        var title = L.T("migawki snappera, które czyta tylko administrator");
        if (RootHelper.IsInstalled && RootHelper.HasSource(root))
            yield return new FileVersionSource(title, ct => RootHelper.Versions(root, relative, ct)) { AsksPassword = true };
        else
        {
            var config = root == "/" ? "root" : Path.GetFileName(root);
            yield return new FileVersionSource(title, null)
            {
                Hint = L.T($"W {root} są migawki snappera, ale czyta je tylko administrator. Dostęp dla siebie włączysz raz, tym poleceniem w terminalu (gdy konfiguracja nazywa się inaczej niż „{config}”, nazwę pokaże „sudo snapper list-configs”):"),
                Command = $"sudo snapper -c {config} set-config ALLOW_USERS={Environment.UserName} SYNC_ACL=yes",
            };
        }
    }

    static bool CanList(string folder)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static IReadOnlyList<FileVersion> Find(string root, string relative, CancellationToken ct)
    {
        var found = new List<FileVersion>();
        foreach (var (kind, folder) in new[] { (Snapper, Path.Combine(root, Snapper)), (Own, Path.Combine(root, Own)) })
        {
            IEnumerable<string> entries;
            try { entries = Directory.Exists(folder) ? Directory.GetDirectories(folder) : []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var id = Path.GetFileName(entry);
                bool snapper = kind == Snapper;
                if (Taken(snapper, id, entry) is { } taken && Read(snapper, id, taken, Path.Combine(snapper ? Path.Combine(entry, "snapshot") : entry, relative)) is { } version)
                    found.Add(version);
            }
        }
        return found;
    }

    /// <summary>Kiedy zrobiono migawkę; null, gdy to nie jest migawka.</summary>
    static DateTime? Taken(bool snapper, string id, string entry)
    {
        if (!snapper) return OwnTime(id);
        if (!id.All(char.IsAsciiDigit)) return null;
        try { return SnapperTime(SnapperDate().Match(File.ReadAllText(Path.Combine(entry, "info.xml"))).Groups[1].Value) ?? Directory.GetCreationTime(entry); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Snapper zapisuje UTC.</summary>
    internal static DateTime? SnapperTime(string text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    internal static DateTime? OwnTime(string id) =>
        DateTime.TryParseExact(id, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    internal static string Name(bool snapper, string id) => snapper ? L.T($"migawka snappera nr {id}") : L.T("migawka programu");

    static FileVersion? Read(bool snapper, string id, DateTime taken, string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists) return file.LinkTarget != null ? null : new FileVersion(Name(snapper, id), taken, FileDate.Local(file), file.Length, false) { Path = path };
            var folder = new DirectoryInfo(path);
            return folder.Exists && folder.LinkTarget == null ? new FileVersion(Name(snapper, id), taken, FileDate.Local(folder), 0, true) { Path = path } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
