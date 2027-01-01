using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Portal;

namespace Explorer3000.Linux.Services.Portal;

/// <summary>
/// Proces <c>explorer3000 --portal</c>, uruchamiany przez D-Bus. Kolejność: zajęcie nazwy na szynie (xdp przy starcie
/// czeka na <c>Properties</c>), dopiero potem Avalonia. Gdy Avalonia nie wstanie (brak ekranu), usługa działa dalej
/// i każde wywołanie przekazuje do okna systemowego. Po 10 minutach bez okna proces się kończy.
/// </summary>
public static class PortalHost
{
    static readonly TimeSpan IdleExit = TimeSpan.FromMinutes(10);
    static readonly TaskCompletionSource<bool> UiReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    static PortalState _state = new();
    static readonly object StateLock = new();
    static MimeGlobs? _mime;

    public static bool Active { get; private set; }

    /// <summary>Konfiguracja eksploratora tylko do odczytu (foldery paneli, przypięte, ulubione, ukryte pliki).</summary>
    public static AppConfig Config { get; private set; } = null!;

    public static int Run(string[] args)
    {
        Active = true;
        Log(L.T($"Start (pid {Environment.ProcessId})"));
        _state = PortalState.Load();
        _state.NoteStartup(DateTime.UtcNow);
        _state.Save();
        bool safeMode = _state.SafeMode(DateTime.UtcNow);
        if (safeMode) Log(L.T("Tryb bezpieczny: dwie awarie w ciągu doby, wywołania idą do okna systemowego."));

        PortalService? service;
        try
        {
            service = PortalService.StartAsync(new ChooserUi(), () => safeMode, Log).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log(L.T($"Brak połączenia z szyną sesji: {ex.Message}"));
            return 1;
        }
        if (service == null) return 0; // działa już inny proces

        var idle = new Thread(() => WatchIdle(service)) { IsBackground = true, Name = "portal-idle" };
        idle.Start();

        try
        {
            Config = ConfigService.Load();
            ConfigService.ReadOnly = true; // ten proces nie może zapisać stanu z chwili startu na zmiany z programu
            return Program.BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception ex)
        {
            Log(L.T($"Interfejs nie wystartował, zostaje tylko okno systemowe: {ex.Message}"));
            UiReady.TrySetResult(false);
            while (!(service.ActiveRequests == 0 && DateTime.UtcNow - service.LastActivityUtc > IdleExit)) Thread.Sleep(1000);
            service.StopAsync().GetAwaiter().GetResult();
            return 0;
        }
    }

    /// <summary>Wołane z <see cref="App.OnFrameworkInitializationCompleted"/> w trybie portalu.</summary>
    public static void OnUiReady()
    {
        _mime = LoadMime();
        UiReady.TrySetResult(true);
        Log(L.T("Interfejs gotowy"));
    }

    static void WatchIdle(PortalService service)
    {
        while (true)
        {
            Thread.Sleep(TimeSpan.FromSeconds(15));
            if (service.ActiveRequests > 0 || DateTime.UtcNow - service.LastActivityUtc < IdleExit) continue;
            Log(L.T("Koniec po bezczynności"));
            try { service.StopAsync().Wait(TimeSpan.FromSeconds(3)); } catch { }
            Dispatcher.UIThread.Post(() =>
            {
                if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime l) l.Shutdown();
            });
            Thread.Sleep(TimeSpan.FromSeconds(5));
            Environment.Exit(0);
        }
    }

    static MimeGlobs LoadMime()
    {
        static string? Read(string p)
        {
            try { return File.Exists(p) ? File.ReadAllText(p) : null; }
            catch { return null; }
        }
        var globs = Read("/usr/share/mime/globs2");
        return globs == null
            ? MimeGlobs.CreateBuiltIn()
            : MimeGlobs.Parse(globs, Read("/usr/share/mime/aliases"), Read("/usr/share/mime/subclasses"));
    }

    // ------------------------------------------------------------------ dziennik

    static readonly object LogLock = new();

    /// <summary>Dziennik w <c>~/.cache/Explorer3000/portal.log</c> (do 256 KB) i na stderr (journal).</summary>
    public static void Log(string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}";
        try { Console.Error.WriteLine("[explorer3000 portal] " + text); } catch { }
        lock (LogLock)
        {
            try
            {
                var dir = Path.Combine(KnownPaths.Profile, ".cache/Explorer3000");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "portal.log");
                if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
                    File.Move(file, file + ".1", overwrite: true);
                File.AppendAllText(file, line + "\n");
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ okno

    sealed class ChooserUi : IChooserUi
    {
        public async Task<ChooserOutcome> ShowAsync(FileChooserRequest request, CancellationToken closeRequested)
        {
            var ready = await Task.WhenAny(UiReady.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            if (ready != UiReady.Task || !UiReady.Task.Result) throw new InvalidOperationException(L.T("Interfejs niedostępny."));

            lock (StateLock)
            {
                _state.NoteWindowOpened();
                _state.Save();
            }
            Log(L.T($"{request.Mode}: '{request.Title}' od '{request.AppId}'"));

            FileChooserWindow window;
            try
            {
                window = await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var w = new FileChooserWindow(request, Config, _state, _mime ?? MimeGlobs.CreateBuiltIn());
                    ScreenAreas.Watch(w);
                    w.Show();
                    return w;
                });
            }
            catch
            {
                // Okno się nie otworzyło: liczymy jak awarię (dwie w ciągu doby = tryb bezpieczny), a wywołanie idzie do gtk.
                lock (StateLock)
                {
                    _state.NoteWindowFailed(DateTime.UtcNow);
                    _state.Save();
                }
                throw;
            }
            await using var reg = closeRequested.Register(() => Dispatcher.UIThread.Post(window.CloseByCaller));
            var outcome = await window.Result;

            lock (StateLock)
            {
                _state.NoteWindowClosed();
                _state.Save();
            }
            return outcome;
        }
    }
}
