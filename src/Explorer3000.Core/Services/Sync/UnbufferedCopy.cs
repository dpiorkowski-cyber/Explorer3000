using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Kopia dużego pliku na Windows przez <c>CopyFileEx</c> z <c>COPY_FILE_NO_BUFFERING</c>: dane omijają pamięć
/// podręczną systemu, więc kopiowanie idzie równo z prędkością wolniejszego dysku i nie wypycha innych
/// programów z pamięci. System sam zachowuje czas modyfikacji i atrybuty.
/// </summary>
[SupportedOSPlatform("windows")]
static class UnbufferedCopy
{
    const uint COPY_FILE_NO_BUFFERING = 0x00001000;
    const uint PROGRESS_CONTINUE = 0;
    const uint PROGRESS_CANCEL = 1;
    const int ERROR_REQUEST_ABORTED = 1235;

    delegate uint CopyProgressRoutine(long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
        uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CopyFileEx(string existingFileName, string newFileName, CopyProgressRoutine? progressRoutine,
        IntPtr data, IntPtr cancel, uint copyFlags);

    /// <summary>
    /// True, gdy plik skopiowano. False, gdy system odmówił (np. plik otwarty przez inny program do zapisu
    /// albo cel bez obsługi kopiowania bez buforowania) - wtedy zostaje zwykła kopia.
    /// Przerwanie (<paramref name="ct"/>) rzuca <see cref="OperationCanceledException"/>.
    /// </summary>
    public static bool TryCopy(string src, string dst, Action<long> onBytes, CancellationToken ct)
    {
        ExceptionDispatchInfo? failure = null;
        CopyProgressRoutine callback = (_, done, _, _, _, _, _, _, _) =>
        {
            if (ct.IsCancellationRequested) return PROGRESS_CANCEL;
            // Wyjątek (np. przerwanie operacji, która stoi wstrzymana) nie może przejść przez kod systemu: zamknąłby program.
            try { onBytes(done); }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
                return PROGRESS_CANCEL;
            }
            return PROGRESS_CONTINUE;
        };
        bool ok = CopyFileEx(LongPath(src), LongPath(dst), callback, IntPtr.Zero, IntPtr.Zero, COPY_FILE_NO_BUFFERING);
        int error = ok ? 0 : Marshal.GetLastWin32Error();
        GC.KeepAlive(callback);
        if (failure != null)
        {
            FileCopy.TryDelete(dst);
            failure.Throw();
        }
        if (ok) return true;
        if (error == ERROR_REQUEST_ABORTED && ct.IsCancellationRequested)
        {
            try { File.Delete(dst); } catch { }
            throw new OperationCanceledException(ct);
        }
        return false;
    }

    /// <summary>Ścieżka dla funkcji Win32 bez limitu 260 znaków (.NET robi to sam, P/Invoke nie).</summary>
    internal static string LongPath(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
}
