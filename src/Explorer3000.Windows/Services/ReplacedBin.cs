using System.IO;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// Kosz Windows na pliki zastępowane przy kopiowaniu i przenoszeniu. Stary plik trafia tam prosto ze swojego miejsca, więc
/// „Przywróć” w Koszu odkłada go do właściwego folderu. Linux: <see cref="FreedesktopTrash.ForReplaced"/>.
/// </summary>
public static class ReplacedBin
{
    public static ReplacedTrash Create()
    {
        var bins = RecycleBinReader.ForPreview(); // jeden odczyt ustawień Kosza na folder
        return new(path => Put(path, bins(path)), Restore, item => item.TrashedPath.Length > 0 && PathUtil.Exists(item.TrashedPath));
    }

    /// <summary>Czy stare wersje plików z tego folderu mają dokąd pójść i ile jest miejsca.</summary>
    public static TrashRoom RoomFor(string folder)
    {
        try
        {
            if (RecycleBinReader.For(folder) is not { Disabled: false } bin) return TrashRoom.None;
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
            return new TrashRoom(true, drive.AvailableFreeSpace, drive.TotalSize, bin.MaxBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return TrashRoom.None; }
    }

    static TrashItem Put(string path, RecycleBinSettings? bin)
    {
        // Czego Kosz nie przyjmie, Windows skasowałby od razu, bez pytania. Dlatego sprawdzamy przed, a nie po.
        if (bin == null) throw new IOException(L.T("ten dysk nie ma Kosza"));
        if (bin.Disabled) throw new IOException(L.T("Kosz tego dysku jest wyłączony"));
        if (path.Length >= 260) throw new IOException(L.T("ścieżka ma ponad 259 znaków, a takich plików Kosz Windows nie przyjmuje"));
        var info = new FileInfo(path);
        if (info is { Exists: true, LinkTarget: null } && bin.Loses(info.Length)) throw new IOException(L.T("plik jest większy niż Kosz tego dysku"));

        var before = DateTime.UtcNow.AddSeconds(-5);
        if (new WindowsSyncTrash().Recycle([path]).TryGetValue(path, out var error)) throw new IOException(error);
        var entry = RecycleBin.Entries(Path.GetPathRoot(path) ?? "", before).Where(e => PathUtil.SamePath(e.OriginalPath, path)).MaxBy(e => e.DeletedUtc);
        // Bez wpisu nowy plik i tak wchodzi na miejsce: starego już tu nie ma, a cofnięcie powie, że nie wróci.
        return new TrashItem(entry?.DataFile ?? "", entry?.InfoFile ?? "", path, DateTime.Now, Path.GetDirectoryName(entry?.DataFile) ?? "");
    }

    static string Restore(TrashItem item)
    {
        if (item.TrashedPath.Length == 0) throw new IOException(L.T("starej wersji nie ma w Koszu"));
        var dest = PathUtil.Exists(item.OriginalPath) ? PathUtil.UniqueName(item.OriginalPath, isDirectory: false) : item.OriginalPath;
        PathUtil.Move(item.TrashedPath, dest);
        try { File.Delete(item.InfoPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return dest;
    }
}
