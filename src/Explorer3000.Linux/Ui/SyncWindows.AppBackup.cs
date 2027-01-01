using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>Pola kopii aplikacji w Podmanie w edytorze zadania: serwer, „Wykryj”, części kopii i klucz na serwerze.</summary>
public sealed partial class SyncJobWindow
{
    readonly StackPanel _appPart = new() { Spacing = 6 };
    readonly TextBox _aHost = new();
    readonly TextBox _aPort = new() { Width = 70 };
    readonly ComboBox _aProjects = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemTemplate = Pieces.ShortText };
    readonly StackPanel _aParts = new() { Spacing = 0 };
    readonly Notice _aStatus = new(2);
    readonly TextBlock _aKeyState = Steady.Lines(Look.Text("", 12, muted: true), 2);
    readonly TextBlock _aEmpty = Look.Text(L.T("Kliknij „Wykryj”, żeby zobaczyć, co można skopiować."), 12, muted: true);
    readonly ScrollViewer _aPartsScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    Slot? _aKeyPlace;
    readonly CheckBox _aTrial = new();
    readonly StackPanel _aKeyRow = new() { Spacing = 4 };
    readonly List<(CheckBox Box, AppPart Part)> _aChecks = new();
    AppBackupSettings _app = new();
    List<AppProject> _aFound = new();
    bool _aBusy, _aFilling;
    Button? _aDetect, _aInstall, _aRemove;

    void AddAppFields(SyncJob src)
    {
        _app = src.Backup?.App is { } saved
            ? JsonSerializer.Deserialize<AppBackupSettings>(JsonSerializer.Serialize(saved))!
            : new AppBackupSettings();
        if (_app.KeyFile.Length > 0) _aKeyProject = _app.Project;
        _aHost.Text = _app.Host;
        _aHost.PlaceholderText = L.T("puste = ten komputer; serwer: konto@serwer albo alias z ssh");
        _aPort.Text = _app.Port.ToString();
        var port = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
        var portLabel = Look.Text(L.T("Port:"), 13);
        portLabel.VerticalAlignment = VerticalAlignment.Center;
        port.Children.Add(portLabel);
        port.Children.Add(_aPort);
        _appPart.Children.Add(Labeled(Look.Text(L.T("Serwer:"), 13), _aHost, port));

        _aDetect = Look.Button(L.T("Wykryj"), () => _ = DetectAsync(), L.T("Szuka aplikacji uruchomionych w Podmanie. Niczego nie zmienia."));
        _aDetect.Margin = new Thickness(6, 0, 0, 0); // układ: raz, przy budowaniu okna
        _appPart.Children.Add(Labeled(Look.Text(L.T("Aplikacja:"), 13), _aProjects, _aDetect));
        _appPart.Children.Add(_aStatus);
        _aEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _aEmpty.VerticalAlignment = VerticalAlignment.Center;
        _aPartsScroll.Content = _aParts; // układ: raz, przy budowaniu okna
        _appPart.Children.Add(Look.Framed(new Panel { Height = 150, Children = { _aPartsScroll, _aEmpty } }, new Thickness(8)));

        _aTrial.Content = L.T("Po każdej kopii sprawdź na próbę, czy da się z niej odtworzyć bazy"); // układ: raz, przy budowaniu okna
        _aTrial.IsChecked = _app.TrialRestore;
        _appPart.Children.Add(_aTrial);

        _aInstall = Look.Button(L.T("Zainstaluj klucz na serwerze…"), () => _ = KeyAsync(install: true));
        _aRemove = Look.Button(L.T("Usuń klucz z serwera…"), () => _ = KeyAsync(install: false), L.T("Usuwa klucz kopii i pomocnika z serwera"));
        _aKeyRow.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _aInstall, _aRemove } });
        _aKeyRow.Children.Add(_aKeyState);
        _aKeyPlace = new Slot(_aKeyRow, shown: true);
        _appPart.Children.Add(_aKeyPlace);

        if (_app.Project.Length > 0)
        {
            _aFilling = true;
            _aProjects.ItemsSource = new[] { _app.Project };
            _aProjects.SelectedIndex = 0;
            _aFilling = false;
            ShowParts(_app.Parts.Select(p => (p, true, PartLabel(p), (string?)null)), new([], [], []));
        }
        _aProjects.SelectionChanged += (_, _) =>
        {
            int i = _aProjects.SelectedIndex;
            if (!_aFilling && i >= 0 && i < _aFound.Count) _ = SuggestAsync(_aFound[i].Name);
        };
        _aHost.TextChanged += (_, _) =>
        {
            AppState();
            CheckPrograms();
        };
        AppState();
    }

    static string PartLabel(AppPart p) => new AppManifestPart { Kind = p.Kind, Service = p.Service, Name = p.Name, Path = p.Path }.Label;

    string AppHostText => (_aHost.Text ?? "").Trim();

    /// <summary>Klucz należy do serwera, dla którego go zainstalowano.</summary>
    bool HasKey => _app.KeyFile.Length > 0 && AppHostText == _app.Host;

    /// <summary>Aplikacja z listy dozwolonych na serwerze; po wyborze innej klucz trzeba zainstalować jeszcze raz.</summary>
    string _aKeyProject = "";
    bool KeyFits => HasKey && _aKeyProject == _app.Project;

    void AppState()
    {
        bool server = AppHostText.Length > 0;
        _aKeyPlace!.Shown = server;
        var busy = L.T("Trwa praca z serwerem. Poczekaj, aż się skończy.");
        Pieces.Enable(_aDetect!, !_aBusy, busy);
        Pieces.Enable(_aInstall!, !_aBusy && !KeyFits, _aBusy ? busy : L.T("Klucz dla tej aplikacji jest już zainstalowany."));
        Pieces.Enable(_aRemove!, !_aBusy && HasKey, _aBusy ? busy : L.T("Na tym serwerze nie ma jeszcze klucza tego zadania."));
        _aKeyState.Text = KeyFits
            ? L.T("Klucz kopii zainstalowany: na serwerze potrafi tylko czytać dane wybranej aplikacji.")
            : HasKey ? L.T("Klucz kopii jest zainstalowany dla innej aplikacji - zainstaluj go jeszcze raz dla tej.")
            : L.T("Bez niego nie zapiszesz zadania. Najpierw kliknij „Wykryj”, a potem „Zainstaluj klucz na serwerze…”.");
    }

    /// <summary>Adres i port z pól; po zmianie serwera stary klucz nie obowiązuje.</summary>
    AppBackupSettings ReadApp()
    {
        if (AppHostText != _app.Host)
            (_app.KeyFile, _app.KeyHost, _app.KeyPort, _app.HostKeyAlias, _app.ProxyJump) = ("", null, null, null, null);
        _app.Host = AppHostText;
        _app.Port = int.TryParse((_aPort.Text ?? "").Trim(), out var p) ? p : AppHostText.Length == 0 ? 22 : 0;
        if (_aChecks.Count > 0) _app.Parts = _aChecks.Where(c => c.Box.IsChecked == true).Select(c => c.Part).ToList();
        _app.TrialRestore = _aTrial.IsChecked == true;
        return _app;
    }

    async Task DetectAsync()
    {
        if (_aBusy) return;
        var app = ReadApp();
        _aBusy = true;
        AppState();
        _aStatus.Info(L.T("Wykrywanie…"));
        try
        {
            _aFound = await Task.Run(() => AppDiscovery.Projects(new AppHost(app, useKey: false)));
            _aFilling = true;
            _aProjects.ItemsSource = _aFound.Select(p => $"{p.Name}  ({L.F("działa {0} z {1}", p.Running, p.Total)})").ToList();
            var index = _aFound.FindIndex(p => p.Name == app.Project);
            _aProjects.SelectedIndex = index >= 0 ? index : _aFound.Count == 1 ? 0 : -1;
            _aFilling = false;
            if (_aFound.Count == 0) _aStatus.Warn(L.T("Na tym koncie nie ma aplikacji uruchomionych w Podmanie przez compose. Uruchom aplikację i kliknij ponownie."), (L.T("Wykryj ponownie"), () => _ = DetectAsync()));
            else _aStatus.Info(L.T("Wybierz aplikację."));
            if (_aProjects.SelectedIndex >= 0)
            {
                _aBusy = false;
                await SuggestAsync(_aFound[_aProjects.SelectedIndex].Name);
            }
        }
        catch (Exception ex) { _aStatus.Error(ex.Message, (L.T("Spróbuj ponownie"), () => _ = DetectAsync())); }
        _aBusy = false;
        AppState();
    }

    async Task SuggestAsync(string project)
    {
        if (_aBusy) return;
        var app = ReadApp();
        _aBusy = true;
        AppState();
        _aStatus.Info(L.T("Sprawdzam, gdzie aplikacja trzyma dane…"));
        try
        {
            var (info, found) = await Task.Run(() =>
            {
                var host = new AppHost(app, useKey: false);
                var info = AppDiscovery.Project(host, project);
                return (info, AppDiscovery.Suggest(host, info));
            });
            // Zapisany wybór tego projektu zostaje; nowe elementy są odznaczone i opisane.
            var chosen = project == app.Project && app.Parts.Count > 0
                ? app.Parts.Select(p => $"{p.Kind}|{p.Service}|{p.Name}|{p.Path}").ToHashSet() : null;
            app.Project = project;
            app.KnownServices = info.Services.ToList();
            app.KnownVolumes = info.Volumes.Select(v => v.Name).ToList();
            app.KnownDatabases = found.Parts.Select(s => s.Part).Where(p => p.Kind is AppPartKind.Postgres or AppPartKind.MariaDb).Select(p => p.Service + "/" + p.Name).ToList();
            ShowParts(found.Parts.Select(s => (s.Part, chosen?.Contains($"{s.Part.Kind}|{s.Part.Service}|{s.Part.Name}|{s.Part.Path}") ?? s.Selected, s.Label, s.Note)), found);
            _aStatus.Info(L.T("Zaznacz, co ma być w kopii."));
            if (string.IsNullOrWhiteSpace(_bTarget.Text)) _bTarget.Text = Path.Combine(KnownPaths.Profile, AppBackup.DefaultRepositoryRoot, project);
            if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = L.F("Aplikacja {0}", project);
        }
        catch (Exception ex) { _aStatus.Error(ex.Message, (L.T("Spróbuj ponownie"), () => _ = SuggestAsync(project))); }
        _aBusy = false;
        AppState();
    }

    void ShowParts(IEnumerable<(AppPart Part, bool Selected, string Label, string? Note)> parts, AppSuggestions found)
    {
        _aParts.Children.Clear(); // układ: w ramce o stałej wysokości
        _aChecks.Clear();
        _aPartsScroll.Offset = default;
        foreach (var (part, selected, label, note) in parts)
        {
            var text = new TextBlock { Text = note == null ? label : $"{label} - {note}", TextWrapping = TextWrapping.Wrap };
            var box = new CheckBox { Content = text, IsChecked = selected, MinHeight = 28 };
            _aChecks.Add((box, part));
            _aParts.Children.Add(box);
        }
        // Wyjaśnienia zwykłym kolorem, a to, czego w kopii zabraknie, wyróżnione.
        foreach (var (line, alert) in found.Notes.Select(n => (n, false)).Concat(found.Warnings.Select(w => (w, true))))
        {
            var text = Look.Text(line, 12, muted: !alert);
            if (alert) text.Foreground = Look.Alert;
            text.TextWrapping = TextWrapping.Wrap;
            _aParts.Children.Add(text);
        }
        _aEmpty.IsVisible = _aParts.Children.Count == 0; // układ: nakładka w ramce o stałej wysokości
    }

    async Task KeyAsync(bool install)
    {
        if (_aBusy) return;
        var app = ReadApp();
        if (app.Host.Length == 0) return;
        if (app.Project.Length == 0)
        {
            _aStatus.Warn(L.T("Najpierw „Wykryj” i wybierz aplikację."), (L.T("Wykryj"), () => _ = DetectAsync()));
            return;
        }
        if (install && !await Dialogs.Confirm(this, L.T("Klucz kopii na serwerze"),
                L.F("Na serwerze {0} zmienią się trzy rzeczy (bez roota):", app.Host), L.T("Zainstaluj"), L.T("Anuluj"), AppKeySetup.Changes(app.Project)))
            return;
        if (!install && !await Dialogs.Confirm(this, L.T("Usunąć klucz z serwera?"),
                L.F("Z serwera {0} znikną klucz kopii i pomocnik. Kopie z tego serwera przestaną działać, dopóki nie zainstalujesz klucza ponownie. Zrobione już kopie zostają.", app.Host),
                L.T("Usuń klucz"), L.T("Anuluj")))
            return;
        var job = new SyncJob { Id = Result.Id, Kind = SyncJobKind.AppBackup, Backup = new SyncBackupSettings { App = app } };
        _aBusy = true;
        AppState();
        _aStatus.Info(install ? L.T("Instalowanie klucza…") : L.T("Usuwanie klucza…"));
        try
        {
            bool serverCleaned = true;
            await Task.Run(() =>
            {
                if (install) AppKeySetup.Install(job, CancellationToken.None);
                else serverCleaned = AppKeySetup.Uninstall(job, CancellationToken.None);
            });
            _aKeyProject = install ? app.Project : "";
            if (install) _aStatus.Ok(L.T("Klucz zainstalowany i sprawdzony. Zapisz zadanie, inaczej klucz zostanie na serwerze (usuwa go „Usuń klucz z serwera…”)."));
            else if (serverCleaned) _aStatus.Ok(L.T("Usunięto klucz i pomocnika z serwera."));
            else _aStatus.Warn(L.T("Usunięto ustawienia klucza, ale serwer został bez zmian (brak pliku klucza). Usuń ręcznie w ~/.ssh/authorized_keys na serwerze wiersz z „pomocnik-kopii.sh” zakończony „e3k-kopie”."));
        }
        catch (Exception ex) { _aStatus.Error(ex.Message, (L.T("Spróbuj ponownie"), () => _ = KeyAsync(install))); }
        _aBusy = false;
        AppState();
    }
}
