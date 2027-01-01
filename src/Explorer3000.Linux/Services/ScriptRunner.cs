using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Skrypty i programy z panelu ulubionych uruchomione bez terminala. Działają niezależnie od Explorer3000
/// (<see cref="Desktop.StartDetached"/>), wyjście idzie do pliku w ~/.cache/Explorer3000/runs. Koniec poznajemy po
/// wyjściu samego procesu (nie po końcu wyjścia - dzieci odłączone przez setsid mogą trzymać plik długo), wtedy
/// powiadomienie z kodem i ostatnimi liniami wyniku przy błędzie. Nic nie jest zabijane poza jawnym „Zatrzymaj”.
/// </summary>
public static class ScriptRunner
{
    sealed class Run
    {
        public required string Key;
        public required string Name;
        public required Process Process;
        public required int Pid;
        public string? Unit;
        public string? Log;
        public bool Stopped;
    }

    static readonly List<Run> _running = new();

    /// <summary>Zmiana listy działających (zawsze w wątku interfejsu).</summary>
    public static event Action? Changed;

    static string LogDir => Path.Combine(KnownPaths.Profile, ".cache/Explorer3000/runs");

    public static bool IsRunning(string key)
    {
        lock (_running) return _running.Any(r => r.Key == key);
    }

    /// <summary>
    /// Uruchamia <paramref name="command"/> w tle. <paramref name="notifySuccess"/> = false: powiadomienie tylko
    /// przy błędzie (programy z oknem - ich zamknięcie to nie wiadomość). Wyjątek, gdy nie wystartował.
    /// </summary>
    public static void Start(string key, string name, IReadOnlyList<string> command, string dir, bool notifySuccess)
    {
        string? log = null;
        try
        {
            Directory.CreateDirectory(LogDir);
            CleanOldLogs();
            log = Path.Combine(LogDir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.log");
            File.WriteAllBytes(log, []);
        }
        catch
        {
            log = null; // bez pliku wyniku też da się uruchomić, tylko powiadomienie będzie bez treści
        }
        var p = Desktop.StartDetached(command, dir, log, Path.GetFileName(command[0]), out var unit);
        var run = new Run { Key = key, Name = name, Process = p, Pid = p.Id, Unit = unit, Log = log };
        lock (_running) _running.Add(run);
        Changed?.Invoke();
        _ = Task.Run(() => Watch(run, notifySuccess));
    }

    static void Watch(Run run, bool notifySuccess)
    {
        int code;
        try
        {
            run.Process.WaitForExit(); // bez przekierowań: czeka tylko na proces, nie na koniec wyjścia dzieci
            code = run.Process.ExitCode;
        }
        catch
        {
            code = -1;
        }
        finally
        {
            run.Process.Dispose();
        }
        string tail = "";
        if (run.Log != null)
        {
            tail = ReadTail(run.Log);
            // Po błędzie plik zostaje na przycisk „Pokaż log” (stare sprząta CleanOldLogs). Odłączone dzieci mogą jeszcze
            // pisać do usuniętego - usuwamy tylko wpis, otwarty plik działa dalej.
            if (code == 0 || run.Stopped) try { File.Delete(run.Log); } catch { }
        }
        lock (_running) _running.Remove(run);

        if (!run.Stopped && (code != 0 || notifySuccess))
        {
            var title = code == 0 ? L.T($"Zakończono: {run.Name}") : L.T($"Błąd: {run.Name}");
            var body = code == 0 ? L.T("Skończone bez błędu") : L.T($"Program zgłosił błąd (kod {code})") + (tail.Length > 0 ? "\n" + tail : "");
            if (code == 0 || run.Log == null) DesktopNotify.Send(title, body);
            else Failed(run.Name, run.Log, title, body);
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (run.Stopped) App.Ops?.Status(L.T($"Zatrzymano: {run.Name}"));
            else App.Ops?.Status(code == 0 ? L.T($"Zakończono: {run.Name}") : L.T($"{run.Name}: program zgłosił błąd (kod {code})"));
            Changed?.Invoke();
        });
    }

    /// <summary>Skrypt skończył się błędem: przycisk pokazuje cały wynik.</summary>
    static void Failed(string name, string log, string title, string body)
    {
        void Show() => Dispatcher.UIThread.Post(() =>
        {
            string text;
            try { text = File.ReadAllText(log); }
            catch (Exception ex) { text = L.T($"Nie da się odczytać wyniku: {SystemMessages.Explain(ex)}\nUruchom skrypt jeszcze raz."); }
            var shown = text.Length > 0 ? "```\n" + text.Replace("```", "` ` `") + "\n```" : L.T("Skrypt nic nie wypisał.");
            new Ui.ReportWindow(L.T($"Wynik: {name}"), shown, log, guide: true).Show();
        });
        if (JobNotice.TryShowAsync(title, body, L.T("Pokaż log"), Show).GetAwaiter().GetResult()) return;
        DesktopNotify.Send(title, body + "\n" + L.T($"Cały wynik jest w pliku {log}"));
    }

    static string ReadTail(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var len = Math.Min(fs.Length, 8192);
            fs.Seek(-len, SeekOrigin.End);
            var buf = new byte[len];
            fs.ReadExactly(buf);
            return ScriptLaunch.Tail(System.Text.Encoding.UTF8.GetString(buf));
        }
        catch
        {
            return "";
        }
    }

    static void CleanOldLogs()
    {
        // Pliki zostają, gdy Explorer3000 zamknięto przed końcem skryptu.
        foreach (var f in Directory.EnumerateFiles(LogDir, "*.log"))
            try
            {
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)) File.Delete(f);
            }
            catch { }
    }

    /// <summary>
    /// „Zatrzymaj”: kończy skrypt i jego potomków - całą jednostkę systemd (procesy, które same się nie przeniosły
    /// do własnej jednostki), bez systemd grupę procesów skryptu (setsid zrobił z niego lidera).
    /// </summary>
    public static void Stop(string key)
    {
        List<Run> runs;
        lock (_running) runs = _running.Where(r => r.Key == key).ToList();
        foreach (var r in runs)
        {
            r.Stopped = true;
            bool done = false;
            if (r.Unit != null && Desktop.Which("systemctl") is { } systemctl)
            {
                try
                {
                    using var p = Process.Start(new ProcessStartInfo(systemctl)
                    {
                        UseShellExecute = false,
                        ArgumentList = { "--user", "stop", r.Unit },
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    });
                    done = p != null && p.WaitForExit(15_000) && p.ExitCode == 0;
                }
                catch { }
            }
            if (!done)
            {
                kill(-r.Pid, 15 /* SIGTERM */);
                kill(r.Pid, 15);
            }
        }
    }

    [DllImport("libc", SetLastError = true)]
    static extern int kill(int pid, int sig);
}
