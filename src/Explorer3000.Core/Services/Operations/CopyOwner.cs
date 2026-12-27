using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>
/// Właściciel tego, co tworzy root wykonujący operację za użytkownika (<see cref="AdminTransfer"/>). Kopia należy do tego,
/// do kogo folder, w którym powstaje: w katalogu domowym do użytkownika, w <c>/etc</c> do roota. Zastępująca plik
/// przejmuje jego właściciela, a przeniesiony element zachowuje swojego.
/// </summary>
static class CopyOwner
{
    /// <summary>Null: wyłączone (zwykłe kopiowanie), true: przenoszenie. Osobno dla wątku, który wykonuje operację.</summary>
    [ThreadStatic] static bool? _move;

    internal static void Follow(bool move) => _move = move;

    internal static void Stop() => _move = null;

    /// <param name="replaces">Plik, którego miejsce zajmie <paramref name="made"/>.</param>
    internal static void Apply(string source, string made, string? replaces = null)
    {
        if (_move is not { } move) return;
        var model = move ? source : replaces != null && FsEntry.Exists(replaces) ? replaces : Path.GetDirectoryName(made)!;
        if (UnixNative.Stat(model, follow: !move && model != replaces, out var st)) lchown_(made, st.Uid, st.Gid); // FAT nie ma właścicieli
    }

    /// <summary>
    /// Bez setuid i setgid: program użytkownika, który działa z prawami właściciela, po skopiowaniu przez roota dawałby
    /// je każdemu.
    /// </summary>
    internal static UnixFileMode Allowed(UnixFileMode mode) =>
        _move == null ? mode : mode & ~(UnixFileMode.SetUser | UnixFileMode.SetGroup);

    [DllImport("libc", EntryPoint = "lchown", SetLastError = true)]
    static extern int lchown_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint owner, uint group);
}
