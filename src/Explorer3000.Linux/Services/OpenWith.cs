using System.Diagnostics;
using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Otwieranie plików na Linuksie: domyślnym programem przez <c>xdg-open</c> (ten sam wybór co w Dolphinie / Nemo),
/// a gdy system nie ma programu dla typu - okno „Otwórz za pomocą” zamiast ciszy. Do tego lista programów dla typu
/// i zapis „zawsze otwieraj tym programem” w <c>mimeapps.list</c> (<see cref="MimeAssociations"/>).
/// </summary>
public static class OpenWith
{
    static List<DesktopApp>? _apps;
    static DateTime _loaded;

    /// <summary>Zainstalowane programy (odświeżane co 30 s - nowo zainstalowany program widać bez restartu).</summary>
    public static List<DesktopApp> AllApps
    {
        get
        {
            if (_apps == null || DateTime.UtcNow - _loaded > TimeSpan.FromSeconds(30))
            {
                _apps = DesktopApps.All();
                _loaded = DateTime.UtcNow;
            }
            return _apps;
        }
    }

    /// <summary>Typ pliku i programy dla niego (domyślny pierwszy).</summary>
    public static (string Mime, List<DesktopApp> Apps, DesktopApp? Default) For(string path)
    {
        var mime = MimeAssociations.TypeOf(path);
        var (apps, def) = MimeAssociations.AppsFor(mime, AllApps);
        return (mime, apps, def);
    }

    /// <summary>
    /// Otwiera plik domyślnym programem. Gdy <c>xdg-open</c> zgłosi, że nie umie (brak programu dla typu, brak
    /// narzędzia pulpitu), pokazuje „Otwórz za pomocą” z wyjaśnieniem. Program, który dalej działa po 10 s (np. okno
    /// wyboru programu KDE), uznajemy za sukces.
    /// </summary>
    public static async Task OpenAsync(string path)
    {
        // Poza pulpitami z własnym narzędziem (Hyprland, Sway, niri, i3, brak pulpitu) xdg-open zgaduje typ przez
        // `file` (każdy .md to text/plain), a nieznany plik daje przeglądarce - program wybieramy sami według tej samej
        // specyfikacji co KDE i GNOME.
        if (!XdgOpenHasNativeOpener(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")))
        {
            var (mime, _, def) = For(path);
            if (def != null) await LaunchAsync(def, [path]);
            else await ChooseAsync([path], L.T($"Nie ustawiono programu do otwierania plików typu {mime}."));
            return;
        }
        int? code = await RunXdgOpenAsync(path);
        if (code is null or 0)
        {
            // Program wybrany przez pulpit - zwykle ten sam, który wskazuje mimeapps.list.
            if (code == 0)
            {
                var (_, apps, current) = For(path);
                WindowRaise.AfterLaunch(current ?? apps.FirstOrDefault(), [path]);
            }
            return;
        }
        var name = Path.GetFileName(path);
        var reason = code == -1
            ? L.T("Nie znaleziono xdg-open (pakiet xdg-utils).")
            : L.T($"System nie ma programu do otwierania pliku „{name}”.");
        await ChooseAsync([path], reason);
    }

    /// <summary>
    /// Pulpity, dla których xdg-open woła narzędzie pulpitu (kde-open, gio, exo-open…) zamiast trybu ogólnego - lista
    /// z funkcji detectDE w xdg-open (xdg-utils 1.2).
    /// </summary>
    public static bool XdgOpenHasNativeOpener(string? currentDesktop) =>
        (currentDesktop ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(d =>
            d.StartsWith("GNOME", StringComparison.OrdinalIgnoreCase)
            || d.ToUpperInvariant() is "KDE" or "CINNAMON" or "X-CINNAMON" or "ENLIGHTENMENT" or "DEEPIN" or "LXDE" or "LXQT" or "MATE" or "XFCE");

    /// <summary>Kod wyjścia xdg-open; null - działa dłużej niż 10 s; -1 - nie dało się uruchomić.</summary>
    static async Task<int?> RunXdgOpenAsync(string path)
    {
        try
        {
            // Bez przekierowania wyjścia: uruchomiony program dziedziczy deskryptory i trzymałby potok.
            var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            using var p = Process.Start(psi);
            if (p == null) return -1;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await p.WaitForExitAsync(cts.Token);
                return p.ExitCode;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Okno „Otwórz za pomocą” dla plików; <paramref name="reason"/> - wyjaśnienie nad listą (np. brak programu).</summary>
    public static async Task ChooseAsync(IReadOnlyList<string> files, string? reason = null)
    {
        if (files.Count == 0) return;
        var (mime, apps, def) = For(files[0]);
        var choice = await OpenWithWindow.Ask(App.Ops.Owner, files, mime, apps, def, AllApps, reason);
        if (choice == null) return;
        if (choice.Value.Always) SetDefault(mime, choice.Value.App);
        await LaunchAsync(choice.Value.App, files);
    }

    /// <summary>Wybór programu domyślnego dla typu pliku (bez otwierania). Zwraca wybrany program albo null.</summary>
    public static async Task<DesktopApp?> ChooseDefaultAsync(string path, Avalonia.Controls.Window? owner = null)
    {
        var (mime, apps, def) = For(path);
        var choice = await OpenWithWindow.Ask(owner ?? App.Ops.Owner, [path], mime, apps, def, AllApps, null, chooseDefault: true);
        if (choice == null) return null;
        SetDefault(mime, choice.Value.App);
        return choice.Value.App;
    }

    /// <summary>Domyślny typ dla „Zmień…”: bez opcji dla nieznanych plików binarnych (zmieniłby program dla wszystkich).</summary>
    public static bool CanChooseDefault(string path) => MimeAssociations.TypeOf(path) != "application/octet-stream";

    /// <summary>Uruchamia program dla plików (%F / %U - jedno wywołanie, inaczej po jednym na plik). Błąd pokazuje sam.</summary>
    public static async Task LaunchAsync(DesktopApp app, IReadOnlyList<string> files)
    {
        var dir = Path.GetDirectoryName(files[0]) ?? "/";
        foreach (var argv in DesktopApps.BuildArgvs(app.Exec, files))
        {
            if (app.Terminal)
            {
                if (Desktop.RunInTerminal(argv, dir, app.Name, pause: false) is { } error) App.Ops.Warn(error);
                continue;
            }
            var result = await Launcher.StartAsync(argv[0], argv.Skip(1).ToList(), dir);
            if (result.Error != null)
            {
                App.Ops.Warn(L.T($"Nie udało się uruchomić {app.Name}:\n{result.Error}"));
                return;
            }
        }
        if (!app.Terminal) WindowRaise.AfterLaunch(app, files);
    }

    /// <summary>„Zawsze otwieraj tym programem”: zapis w mimeapps.list, KDE dostaje odświeżoną bazę programów.</summary>
    public static void SetDefault(string mime, DesktopApp app)
    {
        try
        {
            MimeAssociations.SetDefault(mime, app.Id);
            // KDE (kde-open, Dolphin) czyta powiązania z bazy ksycoca; zwykle odświeża ją sam, to tylko przyspiesza.
            foreach (var tool in new[] { "kbuildsycoca6", "kbuildsycoca5" })
                if (Desktop.Which(tool) != null)
                {
                    Desktop.Run(tool, []);
                    break;
                }
            App.Ops.Status(L.T($"Pliki typu {mime} będą otwierane w {app.Name} (także w innych programach)."));
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zapisać domyślnego programu:\n{ex.Message}"));
        }
    }
}
