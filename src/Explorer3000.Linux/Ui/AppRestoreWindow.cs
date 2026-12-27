using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Przywróć aplikację”: migawka kopii aplikacji jako nowa aplikacja (nowe wolumeny, nic istniejącego nie jest
/// nadpisywane) albo same pliki i zrzuty do folderu. Także klucz odzyskiwania repozytorium.
/// </summary>
public sealed class AppRestoreWindow : DialogWindow
{
    readonly SyncJob _job;
    readonly ListBox _list = new() { Height = 140, FontFamily = new FontFamily("monospace"), FontSize = 12 };
    readonly RadioButton _asApp = new() { GroupName = "jak", IsChecked = true };
    readonly RadioButton _asFiles = new() { GroupName = "jak" };
    readonly TextBox _name = new();
    readonly TextBox _target = new();
    readonly StackPanel _status = new() { Spacing = 4 };
    readonly WrapPanel _after = new() { IsVisible = false };
    readonly Button _instructions;
    readonly Button _restore;
    CancellationTokenSource _cts = new();
    List<ResticSnapshot> _snaps = new();
    bool _running;
    string _restored = "";

    public AppRestoreWindow(SyncJob job) : base(L.F("Przywróć aplikację: {0}", job.Name), 760)
    {
        _job = job;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var project = job.Backup?.App?.Project ?? "";
        Body.Children.Add(Look.Text(L.T("Migawki w repozytorium"), 14, bold: true));
        Body.Children.Add(Look.Text(job.Backup?.Target ?? "", 12, muted: true));
        Body.Children.Add(_list);

        _asApp.Content = L.T("Jako nową aplikację obok (działająca zostaje bez zmian)");
        _asFiles.Content = L.T("Tylko pliki do folderu (bazy jako pliki do ręcznego wczytania)");
        Body.Children.Add(_asApp);
        _name.Text = AppRestore.SuggestName(project);
        var nameRow = new DockPanel { Margin = new Thickness(24, 0, 0, 0) };
        var nameLabel = Look.Text(L.T("Nazwa nowej aplikacji:"), 13);
        nameLabel.VerticalAlignment = VerticalAlignment.Center;
        nameLabel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(nameLabel, Dock.Left);
        nameRow.Children.Add(nameLabel);
        nameRow.Children.Add(_name);
        Body.Children.Add(nameRow);
        Body.Children.Add(_asFiles);
        _asApp.IsCheckedChanged += (_, _) => nameRow.IsVisible = _asApp.IsChecked == true;

        Body.Children.Add(Look.Text(L.T("Folder (pusty albo nowy):"), 13));
        _target.Text = Path.Combine(KnownPaths.Profile, L.F("{0}-przywrocone", project));
        var browse = Look.Button("…", async () =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder przywracania"), _target.Text) is { } p) _target.Text = p;
        }, L.T("Wybierz folder"));
        browse.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_target);
        Body.Children.Add(row);
        // Stała wysokość: lista rzeczy do poprawienia przewija się w środku, a okno nie rośnie.
        Body.Children.Add(new ScrollViewer { Content = _status, Height = 132 });
        _instructions = Look.Button(L.T("Otwórz instrukcję"), () => _ = OpenWith.OpenAsync(AppRestore.InstructionsFile(_restored)));
        var show = Look.Button(L.T("Pokaż folder"), () => Desktop.Open(_restored));
        show.Margin = new Thickness(6, 0, 0, 0);
        _after.Children.Add(_instructions);
        _after.Children.Add(show);
        Body.Children.Add(_after);
        Reserve(_after);

        _restore = AddButton(L.T("Przywróć"), () => _ = RestoreAsync(), primary: true);
        _restore.IsEnabled = false;
        AddButton(L.T("Zamknij"), () =>
        {
            if (_running) _cts.Cancel();
            else Close();
        });
        _list.SelectionChanged += (_, _) => _restore.IsEnabled = !_running && _list.SelectedIndex >= 0;
        Opened += async (_, _) => await LoadAsync();
        Closing += (_, _) => _cts.Cancel();
    }

    void Say(string text, IBrush? color = null, bool bold = false)
    {
        _status.Children.Clear();
        Add(text, color ?? Look.Muted, bold);
    }

    void Add(string text, IBrush color, bool bold = false)
    {
        var line = Look.Text(text, 13, bold: bold);
        line.Foreground = color;
        line.TextWrapping = TextWrapping.Wrap;
        _status.Children.Add(line);
    }

    /// <summary>Wynik: co powstało, a pod spodem w osobnych wierszach to, co trzeba poprawić przed uruchomieniem.</summary>
    void ShowResult(string folder, string? app, IReadOnlyList<string> fixes)
    {
        _restored = folder;
        _instructions.IsVisible = app != null;
        _after.IsVisible = true;
        if (app == null)
        {
            Say(L.F("Gotowe. Pliki i zrzuty baz są w folderze {0}.", folder), Look.Ok, bold: true);
            return;
        }
        Say(L.F("Gotowe. Przywrócono aplikację {0}, ale nie jest jeszcze uruchomiona.", app), Look.Ok, bold: true);
        if (fixes.Count == 0)
        {
            Add(L.T("Nie trzeba nic poprawiać. Jak ją uruchomić, opisuje instrukcja."), Look.TextColor);
            return;
        }
        Add(L.T("Zanim ją uruchomisz, popraw te ustawienia. Instrukcja mówi, gdzie i na co:"), Look.Warning);
        foreach (var fix in fixes) Add("• " + fix, Look.TextColor);
    }

    async Task LoadAsync()
    {
        Say(L.T("Wczytywanie listy migawek…"));
        try
        {
            _snaps = (await Task.Run(() => ResticBackup.Snapshots(_job, _cts.Token))).OrderByDescending(s => s.Time).ToList();
            _list.ItemsSource = _snaps.Select(s => $"{s.Time:yyyy-MM-dd HH:mm}  {s.Id[..Math.Min(8, s.Id.Length)]}").ToList();
            Say(_snaps.Count == 0 ? L.T("Repozytorium nie ma jeszcze migawek.") : L.F("Migawek: {0}. Wybierz jedną.", _snaps.Count));
            if (_snaps.Count > 0) _list.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Say(ex.Message, Look.Error); }
    }

    async Task RestoreAsync()
    {
        if (_running || _list.SelectedIndex < 0) return;
        var snap = _snaps[_list.SelectedIndex];
        var target = (_target.Text ?? "").Trim();
        if (target.StartsWith('~')) target = KnownPaths.Profile + target[1..];
        var name = _asApp.IsChecked == true ? (_name.Text ?? "").Trim() : null;
        if (AppRestore.Problem(_job, target, name) is { } problem)
        {
            Say(problem, Look.Error);
            return;
        }
        _running = true;
        _restore.IsEnabled = false;
        _after.IsVisible = false;
        var progress = new Progress<string>(t => { if (_running) Say(t); });
        var cts = _cts = new CancellationTokenSource();
        using var busy = App.Ops.Busy(cts.Cancel); // zamknięcie programu pyta
        try
        {
            var result = await Task.Run(() => AppRestore.Run(_job, snap.Id, target, name, cts.Token, progress));
            _running = false;
            if (result.Cancelled) Say(L.T("Przerwano przywracanie."));
            else if (!result.Ok) Say(string.Join("\n", result.Errors), Look.Error);
            else ShowResult(target, name, result.SafetyMessages);
        }
        catch (Exception ex) { Say(ex.Message, Look.Error); }
        _running = false;
        _restore.IsEnabled = _list.SelectedIndex >= 0;
    }

    /// <summary>Drugie hasło repozytorium, pokazane raz do zapisania poza komputerem.</summary>
    public static async Task RecoveryKeyAsync(Window owner, SyncJob job)
    {
        if (!await Dialogs.Confirm(owner, L.T("Klucz odzyskiwania"),
                L.T("Dodać do kopii drugie, zapasowe hasło? Przyda się, gdy zginie ten komputer albo jego magazyn haseł. Zapisz je w menedżerze haseł albo na papierze."),
                L.T("Utwórz"), L.T("Anuluj"))) return;
        string password;
        try { password = await Task.Run(() => AppKeySetup.AddRecoveryKey(job, CancellationToken.None)); }
        catch (Exception ex)
        {
            await Dialogs.Info(owner, L.T("Klucz odzyskiwania"), ex.Message);
            return;
        }
        var window = new DialogWindow(L.T("Klucz odzyskiwania"), 520);
        var text = Look.Text(L.F("Zapasowe hasło do kopii w {0}. Program pokazuje je tylko teraz.", job.Backup?.Target ?? ""), 13);
        text.TextWrapping = TextWrapping.Wrap;
        window.Body.Children.Add(text);
        window.Body.Children.Add(new TextBox { Text = password, IsReadOnly = true, FontFamily = new FontFamily("monospace"), FontSize = 16 });
        window.AddButton(L.T("Kopiuj"), async () => { if (window.Clipboard is { } clip) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clip, password); });
        window.AddButton(L.T("Zapisane, zamknij"), () => window.Close(true), primary: true);
        await window.ShowOverAsync(owner);
    }
}
