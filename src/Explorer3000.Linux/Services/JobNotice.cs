using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Powiadomienie o zadaniu, które się nie udało albo jest nieaktualne: z przyciskiem „Pokaż log”. Działa też z harmonogramu,
/// czyli z procesu bez okna. Pulpit bez przycisków w powiadomieniach dostaje w treści miejsce, gdzie log leży.
/// </summary>
public static class JobNotice
{
    /// <summary>Uruchomienie programu od razu z logiem zadania (kliknięcie w powiadomienie z harmonogramu).</summary>
    public const string LogFlag = "--pokaz-log";

    /// <summary>Początek wiadomości do działającego okna: nie zaczyna się tak żadna ścieżka ani adres.</summary>
    const string LogMessage = "\u0001log:";

    /// <summary>Przycisk działa, dopóki żyje proces, który pokazał powiadomienie, więc proces z harmonogramu chwilę czeka.</summary>
    static readonly TimeSpan WaitForClick = TimeSpan.FromSeconds(60);

    static ButtonNotifications? _bus;
    static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>Z działającego programu. Nie wołać z wątku okna bez <c>Task.Run</c>: zapasowe powiadomienie potrafi czekać 10 s.</summary>
    public static async Task ShowAsync(SyncJob job, string title, string body, Action showLog)
    {
        await OneAtATime.WaitAsync();
        try
        {
            if (await ShowWithButton(job, title, body, showLog)) return;
        }
        finally { OneAtATime.Release(); }
        SendPlain(job, title, body);
    }

    /// <summary>Z harmonogramu: wraca po kliknięciu albo po minucie.</summary>
    public static void ShowAndWait(SyncJob job, string title, string body)
    {
        using var clicked = new ManualResetEventSlim();
        try
        {
            if (ShowWithButton(job, title, body, clicked.Set).GetAwaiter().GetResult())
            {
                if (clicked.Wait(WaitForClick)) OpenProgram(job.Id);
                return;
            }
        }
        catch (Exception ex) { ErrorLog.Write(ex, "notification"); }
        SendPlain(job, title, body);
    }

    static async Task<bool> ShowWithButton(SyncJob job, string title, string body, Action showLog)
    {
        if (!SyncRunner.HasLog(job)) return false;
        return await TryShowAsync(title, body, L.T("Pokaż log"), showLog);
    }

    /// <summary>Powiadomienie z jednym przyciskiem. False: pulpit nie ma przycisków, pokaż zwykłe z radą w treści.</summary>
    public static async Task<bool> TryShowAsync(string title, string body, string label, Action clicked)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                _bus ??= await ButtonNotifications.ConnectAsync();
                if (_bus == null) return false;
                await _bus.ShowAsync(0, title, body, "dialog-warning", [("default", label), ("log", label)], _ => clicked());
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Usługa powiadomień mogła ruszyć od nowa (restart Plasmy): druga próba łączy się jeszcze raz.
                Trace.WriteLine("Notifications: " + ex.Message);
                _bus?.Dispose();
                _bus = null;
            }
        }
        return false;
    }

    static void SendPlain(SyncJob job, string title, string body) =>
        DesktopNotify.Send(title, SyncRunner.HasLog(job) ? body + "\n" + L.T("Szczegóły: panel ulubionych, prawy klik na zadaniu, „Pokaż log”.") : body, "dialog-warning");

    /// <summary>Systemd kończy razem z usługą wszystko, co ona uruchomiła, więc okno startuje jako osobna usługa.</summary>
    static void OpenProgram(string jobId)
    {
        var exe = Environment.ProcessPath ?? "explorer3000";
        var command = Environment.GetEnvironmentVariable("INVOCATION_ID") != null && Desktop.Which("systemd-run") is { } run
            ? new[] { run, "--user", "--collect", "--quiet", exe, LogFlag, jobId }
            : [exe, LogFlag, jobId];
        try
        {
            using var p = Process.Start(new ProcessStartInfo(command[0], command[1..]) { UseShellExecute = false });
        }
        catch (Exception ex) { ErrorLog.Write(ex, "notification"); }
    }

    /// <summary>Wiadomość do działającego okna z argumentów programu albo null.</summary>
    public static string? MessageFromArgs(string[] args)
    {
        int i = Array.IndexOf(args, LogFlag);
        return i >= 0 && i + 1 < args.Length ? LogMessage + args[i + 1] : null;
    }

    /// <summary>Zadanie z wiadomości <see cref="MessageFromArgs"/> albo null, gdy to zwykła ścieżka.</summary>
    public static string? JobIdFromMessage(string? message) =>
        message?.StartsWith(LogMessage, StringComparison.Ordinal) == true ? message[LogMessage.Length..] : null;
}
