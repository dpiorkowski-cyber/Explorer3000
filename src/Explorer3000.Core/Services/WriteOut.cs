using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Explorer3000.Services;

/// <summary>
/// Zapis na dysk tego, co system trzyma jeszcze w pamięci. Skopiowany plik wygląda na gotowy, zanim jego treść trafi na
/// dysk: zanik prądu albo psujący się nośnik zabiera wtedy kopię bez słowa. Przy przenoszeniu oryginał wolno usunąć
/// dopiero po udanym <see cref="Flush"/>. Tylko Linux, w innych systemach nic nie robi.
/// </summary>
sealed class WriteOut : IDisposable
{
    const int EIO = 5, ENOSPC = 28, EDQUOT = 122;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int open_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "syncfs", SetLastError = true)]
    static extern int syncfs_(SafeFileHandle folder);

    /// <summary>Do testów: dysk, który nie przyjmuje zapisu.</summary>
    internal static readonly AsyncLocal<bool> Broken = new();

    /// <summary>Po jednym folderze na każdy dysk docelowy.</summary>
    readonly Dictionary<ulong, SafeFileHandle> _disks = new();

    /// <summary>
    /// Woła się przed pierwszym zapisem w tym folderze: system pamięta błędy zapisu od chwili otwarcia, więc otwarty
    /// dopiero na końcu nie powiedziałby o wcześniejszych.
    /// </summary>
    public void Watch(string folder)
    {
        const int directory = 0x10000, closeOnExec = 0x80000;
        if (!OperatingSystem.IsLinux() || FileIdentity.Of(folder, follow: true)?.Volume is not { } disk || _disks.ContainsKey(disk)) return;
        // O_DIRECTORY ma inną wartość na ARM, a bez niego folder otwiera się tak samo.
        int flags = RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.X86 ? directory | closeOnExec : closeOnExec;
        int file = open_(folder, flags);
        if (file >= 0) _disks[disk] = new SafeFileHandle(file, ownsHandle: true);
    }

    /// <summary>
    /// Czeka, aż wszystko będzie na dysku. <see cref="IOException"/>: dysk zgłosił błąd zapisu od czasu <see cref="Watch"/>.
    /// System plików bez tej funkcji (część montowań FUSE) nie jest błędem.
    /// </summary>
    public void Flush()
    {
        bool failed = Broken.Value;
        foreach (var disk in _disks.Values) failed |= syncfs_(disk) != 0 && Marshal.GetLastPInvokeError() is EIO or ENOSPC or EDQUOT;
        if (failed)
            throw new IOException(L.T("Dysk docelowy zgłosił błąd zapisu. Część kopii może być uszkodzona, więc oryginały zostają. Sprawdź dysk, zanim spróbujesz ponownie."));
    }

    public void Dispose()
    {
        foreach (var disk in _disks.Values) disk.Dispose();
        _disks.Clear();
    }
}
