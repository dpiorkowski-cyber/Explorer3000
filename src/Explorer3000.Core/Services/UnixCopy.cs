using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Explorer3000.Services;

/// <summary>
/// Kopiowanie na Linuksie bez przepisywania danych: klon na btrfs i XFS (kopia od razu gotowa, wspólne bloki rozdzielają
/// się dopiero przy zapisie) oraz mapa pustych miejsc w pliku (obrazy dysków), żeby kopia nie zajęła więcej niż oryginał.
/// </summary>
static class UnixCopy
{
    const nuint FiClone = 0x40049409; // _IOW(0x94, 9, int): ten sam numer na x64 i arm64
    const int SeekData = 3, SeekHole = 4;
    const int ENXIO = 6;

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int ioctl_(SafeFileHandle target, nuint request, SafeFileHandle source);

    [DllImport("libc", EntryPoint = "lseek", SetLastError = true)]
    static extern long lseek_(SafeFileHandle file, long offset, int whence);

    public static bool Supported => OperatingSystem.IsLinux() && UnixNative.Supported;

    [DllImport("libc", EntryPoint = "posix_fadvise", SetLastError = true)]
    static extern int posix_fadvise(SafeFileHandle file, long offset, long length, int advice);

    /// <summary>Zapisuje plik na dysk i zwalnia jego kopię w pamięci: następny odczyt pokaże to, co naprawdę zostało zapisane.</summary>
    /// <returns>False: dysk nie przyjął zapisu, więc zgodna treść w pamięci niczego nie dowodzi.</returns>
    public static bool ForgetCached(string path)
    {
        const int dontNeed = 4;
        if (!Supported) return true;
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            RandomAccess.FlushToDisk(file);
            _ = posix_fadvise(file, 0, 0, dontNeed);
            return true;
        }
        catch (UnauthorizedAccessException) { return true; } // prawa oryginału bez odczytu: porównanie powie resztę
        catch (IOException) { return false; }
    }

    /// <summary>
    /// Cała treść <paramref name="source"/> w <paramref name="target"/> bez kopiowania danych. False: inny dysk, inny
    /// system plików albo plik wyłączony z klonowania (<c>chattr +C</c>) - wtedy trzeba skopiować zwyczajnie.
    /// </summary>
    public static bool TryClone(SafeFileHandle source, SafeFileHandle target)
    {
        if (!Supported) return false;
        try { return ioctl_(target, FiClone, source) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>
    /// Najbliższy kawałek z danymi od pozycji <paramref name="from"/>; null, gdy do końca pliku nie ma już danych.
    /// System plików, który nie zna pustych miejsc, podaje cały plik jako dane.
    /// </summary>
    public static (long Start, long End)? NextData(SafeFileHandle file, long from)
    {
        long start = lseek_(file, from, SeekData);
        if (start < 0) return Marshal.GetLastPInvokeError() == ENXIO ? null : (from, long.MaxValue);
        long end = lseek_(file, start, SeekHole);
        return (start, end > start ? end : long.MaxValue);
    }
}
