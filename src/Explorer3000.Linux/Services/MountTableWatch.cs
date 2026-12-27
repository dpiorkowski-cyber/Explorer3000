using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Explorer3000.Services;

/// <summary>
/// Mówi od razu, że coś zamontowano albo odmontowano, także gdy zrobił to inny program (kopia zapasowa, Plasma, terminal).
/// Bez tego „Miejsca” dowiadywały się dopiero przy następnym odczycie, a dysk otwarty z powiadomienia stał jeszcze z kłódką.
/// </summary>
public static class MountTableWatch
{
    /// <summary>Na wątku okna.</summary>
    public static event Action? Changed;

    /// <summary>Jedno podłączenie to kilka zmian z rzędu, a zaszyfrowany dysk zamyka się dopiero chwilę po odmontowaniu.</summary>
    const int SettleMilliseconds = 400;

    static bool _started;

    /// <summary>Raz na proces, z wątku okna.</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        new Thread(Run) { IsBackground = true, Name = "mountinfo" }.Start();
    }

    static void Run()
    {
        try
        {
            // Jądro zgłasza zmianę na otwartym pliku (proc(5), /proc/pid/mounts), nie trzeba go czytać w kółko.
            using var table = File.OpenHandle("/proc/self/mountinfo");
            var poll = new PollFd { Fd = (int)table.DangerousGetHandle(), Events = POLLPRI };
            while (true)
            {
                poll.Revents = 0;
                int ready = Poll(ref poll, 1, -1);
                if (ready < 0 && Marshal.GetLastPInvokeError() != EINTR) return; // zostaje odczyt co 3 s
                if (ready <= 0) continue;
                Thread.Sleep(SettleMilliseconds);
                Dispatcher.UIThread.Post(() => Changed?.Invoke());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // jak wyżej
    }

    const short POLLPRI = 2;
    const int EINTR = 4;

    [StructLayout(LayoutKind.Sequential)]
    struct PollFd
    {
        public int Fd;
        public short Events, Revents;
    }

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    static extern int Poll(ref PollFd fds, nuint count, int timeout);
}
