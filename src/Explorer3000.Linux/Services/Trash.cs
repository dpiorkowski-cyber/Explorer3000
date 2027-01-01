using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Kosz freedesktop.org (ten sam co w Dolphinie, Nautilusie, Nemo) - logika w <see cref="FreedesktopTrash"/> (Core, z testami).
/// </summary>
public static class Trash
{
    static FreedesktopTrash Impl => FreedesktopTrash.System;

    public static TrashItem MoveToTrash(string path) => Impl.MoveToTrash(path);

    public static string Restore(TrashItem item) => Impl.Restore(item);

    public static List<TrashItem> List() => Impl.List();

    public static void Delete(TrashItem item) => Impl.Delete(item);

    public static List<string> Empty() => Impl.Empty();

    public static bool IsEmpty() => Impl.IsEmpty();

    /// <summary>Kosz na pliki zastępowane przy kopiowaniu i przenoszeniu.</summary>
    public static ReplacedTrash ForReplaced() => Impl.ForReplaced();

    /// <summary>Czy stare wersje plików z tego folderu mają dokąd pójść i ile jest miejsca.</summary>
    public static TrashRoom RoomFor(string folder) => Impl.RoomFor(folder);

    /// <summary>Foldery <c>info</c> wszystkich koszy - do obserwowania zmian (także z Dolphina).</summary>
    public static List<string> InfoDirs() => Impl.TrashDirs().Select(t => Path.Combine(t.Dir, "info")).ToList();
}
