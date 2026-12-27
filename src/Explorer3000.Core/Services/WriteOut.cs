using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Explorer3000.Services;

/// <summary>
/// Zapis na dysk tego, co system trzyma jeszcze w pamięci. Skopiowany plik wygląda na gotowy, zanim jego treść trafi na
/// dysk: zanik prądu albo psujący się nośnik zabiera wtedy kopię bez słowa. Przy przenoszeniu oryginał wolno usunąć
/// dopiero po udanym <see cref="Flush"/>. Linux zapisuje cały dysk naraz, Windows pozwala na to tylko administratorowi,
/// więc tam idzie plik po pliku.
/// </summary>
sealed class WriteOut : IDisposable
{
    const int EIO = 5, ENOSPC = 28, EDQUOT = 122;

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int open_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "syncfs", SetLastError = true)]
    static extern int syncfs_(SafeFileHandle folder);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    static extern int fsync_(SafeFileHandle file);

    /// <summary>Do testów: dysk, który nie przyjmuje zapisu.</summary>
    internal static readonly AsyncLocal<bool> Broken = new();

    /// <summary>Linux: po jednym folderze na każdy dysk docelowy.</summary>
    readonly Dictionary<ulong, SafeFileHandle> _disks = new();
    /// <summary>Windows: kopie, których zapis nie jest jeszcze potwierdzony.</summary>
    readonly List<string> _files = new();

    /// <summary>
    /// Woła się przed pierwszym zapisem w tym folderze: Linux pamięta błędy zapisu od chwili otwarcia, więc otwarty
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

    /// <summary>Gotowa kopia, już pod docelową nazwą.</summary>
    public void Wrote(string file)
    {
        if (OperatingSystem.IsWindows()) _files.Add(file);
    }

    /// <summary>
    /// Czeka, aż wszystko będzie na dysku. <see cref="IOException"/>: dysk zgłosił błąd zapisu od czasu <see cref="Watch"/>.
    /// System plików bez tej funkcji (część montowań FUSE) nie jest błędem.
    /// </summary>
    public void Flush()
    {
        bool failed = Broken.Value;
        foreach (var disk in _disks.Values) failed |= syncfs_(disk) != 0 && IsWriteError(Marshal.GetLastPInvokeError());
        if (OperatingSystem.IsWindows() && _files.Count > 0)
        {
            failed |= !WindowsFlush.Files(_files);
            _files.Clear();
        }
        if (failed) throw Failure();
    }

    /// <summary>Jeden plik, np. przeniesiony do kosza na innym dysku. Wyjątek jak w <see cref="Flush"/>.</summary>
    public static void Sync(string file)
    {
        bool failed = Broken.Value;
        if (OperatingSystem.IsWindows()) failed |= !WindowsFlush.Files([file]);
        else if (OperatingSystem.IsLinux())
        {
            const int nonBlocking = 0x800, closeOnExec = 0x80000;
            int fd = open_(file, nonBlocking | closeOnExec);
            if (fd < 0) return; // plik bez prawa odczytu
            using var handle = new SafeFileHandle(fd, ownsHandle: true);
            failed |= fsync_(handle) != 0 && IsWriteError(Marshal.GetLastPInvokeError());
        }
        if (failed) throw Failure();
    }

    static bool IsWriteError(int error) => error is EIO or ENOSPC or EDQUOT;

    static IOException Failure() =>
        new(L.T("Dysk docelowy zgłosił błąd zapisu. Część kopii może być uszkodzona, więc oryginały zostają. Sprawdź dysk, zanim spróbujesz ponownie."));

    public void Dispose()
    {
        foreach (var disk in _disks.Values) disk.Dispose();
        _disks.Clear();
    }
}

/// <summary>Potwierdzony zapis plików na Windows bez praw administratora.</summary>
[SupportedOSPlatform("windows")]
static class WindowsFlush
{
    const uint NoSync = 2; // dane idą na dysk, ale bez opróżniania pamięci samego dysku
    const int ERROR_INVALID_FUNCTION = 1, ERROR_ACCESS_DENIED = 5, ERROR_NOT_SUPPORTED = 50, ERROR_INVALID_PARAMETER = 87;

    [StructLayout(LayoutKind.Sequential)]
    struct IoStatusBlock
    {
        public IntPtr Status, Information;
    }

    /// <summary>FILE_BASIC_INFO: razem z czasem zmiany wpisu, którego .NET nie ustawia.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct BasicInfo
    {
        public long Created, Accessed, Written, Changed;
        public uint Attributes;
    }

    [DllImport("ntdll.dll")]
    static extern int NtFlushBuffersFileEx(SafeFileHandle file, uint flags, IntPtr parameters, uint size, out IoStatusBlock status);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FlushFileBuffers(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out BasicInfo info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, in BasicInfo info, int size);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    /// <summary>
    /// False, gdy któregoś pliku nie udało się zapisać albo już go nie ma (odłączony dysk). Kilka naraz: dysk talerzowy
    /// sam układa sobie wtedy kolejność. Pamięć dysku opróżnia raz, na końcu, dla każdego dysku.
    /// </summary>
    public static bool Files(IReadOnlyList<string> files)
    {
        bool failed = false;
        var last = new System.Collections.Concurrent.ConcurrentDictionary<ulong, string>();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, (file, state) =>
        {
            try
            {
                using var handle = Open(file);
                if (handle == null) return;
                if (NtFlushBuffersFileEx(handle, NoSync, IntPtr.Zero, 0, out _) == 0) last[FileIdentity.Of(file, follow: true)?.Volume ?? 0] = file;
                else if (!Whole(handle)) failed = true; // np. FAT: tylko pełny zapis
            }
            catch (IOException) { failed = true; }
            if (failed) state.Stop();
        });
        foreach (var file in last.Values)
        {
            if (failed) break;
            try
            {
                using var handle = Open(file);
                if (handle != null && !Whole(handle)) failed = true;
            }
            catch (IOException) { failed = true; }
        }
        return !failed;
    }

    static bool Whole(SafeFileHandle file) =>
        FlushFileBuffers(file) || Marshal.GetLastPInvokeError() is ERROR_INVALID_FUNCTION or ERROR_ACCESS_DENIED or ERROR_NOT_SUPPORTED or ERROR_INVALID_PARAMETER;

    /// <summary>Null, gdy pliku nie wolno otworzyć do zapisu (prawa, inny program): nie ma jak sprawdzić, ale to nie błąd dysku.</summary>
    static SafeFileHandle? Open(string path)
    {
        const int sharingViolation = unchecked((int)0x80070020), lockViolation = unchecked((int)0x80070021);
        try { return File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); }
        catch (UnauthorizedAccessException) { return OpenReadOnly(path); }
        catch (IOException ex) when (ex.HResult is sharingViolation or lockViolation) { return null; }
    }

    /// <summary>Plik „tylko do odczytu”: atrybut znika na chwilę otwarcia, a czasy zostają co do joty (po nich Cofnij poznaje kopię).</summary>
    static SafeFileHandle? OpenReadOnly(string path)
    {
        const uint attributesOnly = 0x180; // FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES
        const uint readOnly = 1, normal = 0x80;
        using var entry = CreateFile(LongPath(path), attributesOnly, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (entry.IsInvalid || !GetFileInformationByHandleEx(entry, 0, out var info, Marshal.SizeOf<BasicInfo>()) || (info.Attributes & readOnly) == 0) return null;
        var open = info with { Attributes = (info.Attributes & ~readOnly) is var rest && rest == 0 ? normal : rest };
        if (!SetFileInformationByHandle(entry, 0, open, Marshal.SizeOf<BasicInfo>())) return null;
        try { return File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { SetFileInformationByHandle(entry, 0, info, Marshal.SizeOf<BasicInfo>()); }
    }

    /// <summary>.NET sam radzi sobie z długą ścieżką, P/Invoke nie.</summary>
    static string LongPath(string path) => Sync.UnbufferedCopy.LongPath(path);
}

/// <summary>
/// Druga połowa przeniesienia na inny dysk, wspólna dla przenoszenia, cofania i ponawiania: oryginał znika dopiero, gdy
/// jego kopia jest na dysku, a nie tylko w pamięci. Czekanie po każdym z tysięcy małych plików trwałoby bez końca, więc
/// skończone kroki czekają na wspólny zapis.
/// </summary>
/// <param name="confirm">False: źródło jest tymczasowe (wypakowane archiwum), można je usunąć bez czekania.</param>
sealed class RemovalAfterWrite(List<string> errors, CancellationToken ct, bool confirm, Action? onWriteError = null) : IDisposable
{
    const long FlushBytes = 256L * 1024 * 1024;
    const int FlushEveryMs = 2000;

    readonly WriteOut _writeOut = new();
    readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
    List<(string Source, Action<bool> Remove)> _waiting = new();
    readonly System.Diagnostics.Stopwatch _since = new();
    long _unflushed;

    /// <summary>Przerywa kopiowanie po błędzie zapisu (i razem z <c>ct</c>).</summary>
    public CancellationToken Token => _stop.Token;
    /// <summary>Dysk docelowy zgłosił błąd zapisu: dalej nie kopiujemy, a żaden oryginał już nie znika.</summary>
    public bool Failed { get; private set; }
    /// <summary>Do <see cref="TreeCopy.RemoveSources"/>, wspólne dla wszystkich kroków.</summary>
    public HashSet<(ulong, ulong, ulong)> Unlinked { get; } = new();

    /// <summary>Przed kopiowaniem elementu do <paramref name="dest"/>.</summary>
    public void Before(string dest)
    {
        if (confirm) _writeOut.Watch(Path.GetDirectoryName(dest)!);
    }

    /// <summary>Po skopiowaniu każdego pliku.</summary>
    public void Wrote(string file, long bytes)
    {
        _unflushed += bytes;
        if (!confirm) return;
        _writeOut.Wrote(file);
        if (_unflushed >= FlushBytes) Flush();
    }

    /// <summary><paramref name="remove"/> dostaje true, gdy kopie są na dysku i <paramref name="source"/> można usunąć.</summary>
    public void Later(string source, Action<bool> remove)
    {
        if (_waiting.Count == 0) _since.Restart();
        _waiting.Add((source, remove));
    }

    /// <summary>Pod tą ścieżką albo w tym folderze ma nie być już nic, co tylko czeka na usunięcie.</summary>
    public void RemoveInside(string path)
    {
        if (_waiting.Any(w => PathUtil.IsSameOrInside(w.Source, path))) RemoveNow();
    }

    public void RemoveIfDue()
    {
        if (_since.ElapsedMilliseconds >= FlushEveryMs || _unflushed >= FlushBytes) RemoveNow();
    }

    public void RemoveNow()
    {
        if (_waiting.Count == 0) return;
        Flush();
        var ready = _waiting;
        _waiting = new();
        foreach (var (source, remove) in ready)
        {
            try { remove(!Failed); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(source)}: {ex.Message}"); }
        }
    }

    void Flush()
    {
        _unflushed = 0;
        if (!confirm || Failed) return; // system mówi o błędzie raz: późniejszy udany zapis niczego nie naprawia
        try { _writeOut.Flush(); }
        catch (IOException ex)
        {
            Failed = true;
            errors.Add(ex.Message);
            onWriteError?.Invoke();
            _stop.Cancel();
        }
    }

    public void Dispose()
    {
        _writeOut.Dispose();
        _stop.Dispose();
    }
}
