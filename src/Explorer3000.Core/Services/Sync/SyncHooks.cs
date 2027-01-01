using System.Diagnostics;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Wynik polecenia przed / po przebiegu.</summary>
public sealed record SyncHookRun(bool Ok, int ExitCode, bool TimedOut, bool Cancelled, string Output, string? StartError)
{
    /// <summary>Opis do dziennika i komunikatów (bez wyjścia programu).</summary>
    public string Describe(bool before) =>
        StartError != null ? L.T($"nie uruchomiło się: {StartError}")
        : TimedOut ? L.T("przekroczony limit czasu - zatrzymane")
        : Cancelled ? L.T("przerwane")
        : Ok ? L.T("zakończone poprawnie")
        : L.T($"zgłosiło błąd (kod {ExitCode})");
}

/// <summary>
/// Polecenia przed i po przebiegu zadania (D35, brief „kopie zapasowe” 5.5): program z argumentami bez powłoki
/// (<see cref="ScriptLaunch.SplitArgs"/>), folder roboczy = katalog domowy, limit czasu (po nim całe drzewo procesów
/// jest zatrzymywane). Zmienne środowiskowe: <c>E3K_JOB</c>, <c>E3K_JOB_ID</c>, <c>E3K_PHASE</c> (before / after),
/// a „po” także <c>E3K_RESULT</c> (ok / errors / held / cancelled). Wyjście (ostatnie 4000 znaków) trafia do dziennika.
/// </summary>
public static class SyncHooks
{
    public const string EnvJob = "E3K_JOB", EnvJobId = "E3K_JOB_ID", EnvPhase = "E3K_PHASE", EnvResult = "E3K_RESULT"; // i18n: bez tłumaczenia
    const int OutputLimit = 4000;

    /// <summary>Błąd ustawień polecenia (do pokazania przy zapisie zadania) albo null.</summary>
    public static string? Validate(SyncHook? hook)
    {
        if (hook == null || !hook.IsSet) return null;
        if (hook.Program.Any(char.IsControl)) return L.T("Nazwa programu nie może zawierać znaków nowej linii.");
        if (hook.TimeoutMinutes is < 1 or > 1440) return L.T("Limit czasu polecenia: od 1 do 1440 minut.");
        return ScriptLaunch.TrySplitArgs(hook.Arguments, out _, out var error, backslashEscapes: !OperatingSystem.IsWindows()) ? null : error;
    }

    /// <summary>Kod wyniku dla „po” (<c>E3K_RESULT</c>).</summary>
    public static string ResultCode(SyncResult r) =>
        r.Cancelled ? "cancelled" : r.SafetyBlocks > 0 && r.Errors.Count == r.SafetyBlocks ? "held" : r.Ok ? "ok" : "errors"; // i18n: bez tłumaczenia

    /// <summary>Uruchamia polecenie i czeka (do limitu czasu albo przerwania).</summary>
    public static SyncHookRun Run(SyncHook hook, SyncJob job, bool before, string? resultCode = null, CancellationToken ct = default) =>
        Run(hook, job, before, resultCode, ct, TimeSpan.FromMinutes(hook.TimeoutMinutes));

    /// <summary><see cref="Run(SyncHook, SyncJob, bool, string?, CancellationToken)"/> z dowolnym limitem (testy).</summary>
    internal static SyncHookRun Run(SyncHook hook, SyncJob job, bool before, string? resultCode, CancellationToken ct, TimeSpan timeout)
    {
        List<string> args;
        try { args = ScriptLaunch.SplitArgs(hook.Arguments, backslashEscapes: !OperatingSystem.IsWindows()); }
        catch (FormatException ex) { return new SyncHookRun(false, -1, false, false, "", ex.Message); }

        var output = new StringBuilder();
        void Append(string? line)
        {
            if (line == null) return;
            lock (output)
            {
                output.AppendLine(line);
                if (output.Length > OutputLimit * 2) output.Remove(0, output.Length - OutputLimit);
            }
        }

        Process p;
        try
        {
            var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(hook.Program.Trim()))
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment[EnvJob] = job.Name;
            psi.Environment[EnvJobId] = job.Id;
            psi.Environment[EnvPhase] = before ? "before" : "after"; // i18n: bez tłumaczenia
            if (resultCode != null) psi.Environment[EnvResult] = resultCode;
            p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Program się nie uruchomił. Sprawdź jego ścieżkę w zadaniu."));
        }
        catch (Exception ex)
        {
            return new SyncHookRun(false, -1, false, false, "", ex.Message);
        }

        // Koniec wyjścia liczymy sami: WaitForExit bez limitu czeka na zamknięcie potoku, a ten trzyma też każdy program
        // zostawiony przez polecenie w tle - przebieg stałby mimo limitu czasu i „Przerwij”.
        var outEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drained = Task.WhenAll(outEnd.Task, errEnd.Task);
        try
        {
            p.OutputDataReceived += (_, e) => { if (e.Data == null) outEnd.TrySetResult(); else Append(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data == null) errEnd.TrySetResult(); else Append(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.StandardInput.Close();

            var deadline = DateTime.UtcNow + timeout;
            bool timedOut = false, cancelled = false;
            while (!p.WaitForExit(200))
            {
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                if (DateTime.UtcNow > deadline) { timedOut = true; break; }
            }
            if (timedOut || cancelled)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                p.WaitForExit(5000);
            }
            drained.Wait(2000); // dokończ czytanie wyjścia
            string text;
            lock (output) text = output.ToString().Trim();
            if (text.Length > OutputLimit) text = "…" + text[^OutputLimit..];
            int code = timedOut || cancelled ? -1 : p.ExitCode;
            return new SyncHookRun(!timedOut && !cancelled && code == 0, code, timedOut, cancelled, text, null);
        }
        finally
        {
            // Program w tle dalej pisze do potoku: czytamy (i wyrzucamy), żeby nie dostał SIGPIPE; sprzątamy po nim.
            if (drained.IsCompleted) p.Dispose();
            else _ = drained.ContinueWith(_ => p.Dispose(), TaskScheduler.Default);
        }
    }

    /// <summary>Wpis do dziennika przebiegu (akcja „Polecenie przed / po”, ścieżka = program, błąd = opis + wyjście).</summary>
    public static SyncLogItem LogItem(SyncHook hook, bool before, SyncHookRun run)
    {
        var action = before ? L.T("Polecenie przed") : L.T("Polecenie po");
        if (!run.Ok)
            return new(DateTime.Now, action, hook.Program, 0, run.Describe(before) + (run.Output.Length > 0 ? "\n" + run.Output : ""));
        // Sukces to nie błąd: opis w akcji, z pierwszym wierszem wyjścia (cały raport ma jeden wiersz na wpis).
        var first = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        if (first.Length > 120) first = first[..120] + "…";
        return new(DateTime.Now, $"{action} ({run.Describe(before)})" + (first.Length > 0 ? ": " + first : ""), hook.Program);
    }

    /// <summary>Komunikat dla wyniku, gdy „przed” się nie udało (przebieg wstrzymany).</summary>
    public static string BeforeFailedMessage(SyncHook hook, SyncHookRun run) =>
        L.T($"Polecenie przed synchronizacją ({hook.Program}): {run.Describe(true)} - przebieg wstrzymany.");

    public static string AfterFailedMessage(SyncHook hook, SyncHookRun run) =>
        L.T($"Polecenie po synchronizacji ({hook.Program}): {run.Describe(false)}.");

    /// <summary>
    /// „Przed” w przebiegu: null = można dalej (brak polecenia albo sukces); inaczej wynik wstrzymanego przebiegu
    /// z wpisem w dzienniku (bez „po” - „przed” się nie udało).
    /// </summary>
    public static SyncResult? RunBefore(SyncJob job, List<SyncLogItem> log, CancellationToken ct = default)
    {
        if (job.Before is not { IsSet: true } hook) return null;
        var run = Run(hook, job, before: true, ct: ct);
        log.Add(LogItem(hook, true, run));
        if (run.Ok) return null;
        var result = new SyncResult { Cancelled = run.Cancelled };
        result.Log.AddRange(log);
        var msg = BeforeFailedMessage(hook, run);
        if (!run.Cancelled)
        {
            result.SafetyMessages.Add(msg);
            result.Errors.Add(msg);
        }
        return result;
    }

    /// <summary>„Po” na końcu przebiegu (gdy „przed” się udało albo go nie ma): wpis w dzienniku, błąd dopisany do wyniku.</summary>
    public static void RunAfter(SyncJob job, SyncResult result, IEnumerable<SyncLogItem>? beforeLog = null)
    {
        if (beforeLog != null) result.Log.InsertRange(0, beforeLog);
        if (job.After is not { IsSet: true } hook) return;
        var run = Run(hook, job, before: false, ResultCode(result));
        result.Log.Add(LogItem(hook, false, run));
        if (!run.Ok) result.Errors.Add(AfterFailedMessage(hook, run));
    }
}
