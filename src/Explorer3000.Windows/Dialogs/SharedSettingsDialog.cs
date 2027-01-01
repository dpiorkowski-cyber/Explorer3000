using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Wspólne ustawienia kilku komputerów: folder, hasło pliku i synchronizacja.</summary>
public sealed class SharedSettingsDialog : DialogBase
{
    static SharedSettingsOptions Options => App.Config.SharedSettings;

    readonly TextBlock _folder = Label("", size: 13);
    readonly TextBlock _password = Label("", secondary: true, size: 12);
    readonly Button _set = new() { Content = L.T("Ustaw hasło pliku…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
    readonly CheckBox _atStart = new() { Content = L.T("Synchronizuj przy starcie programu"), Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _state = Label("");
    readonly TextBlock _detail = Label("", size: 12);
    readonly TextBlock _news = Label("", size: 12);
    /// <summary>Zawsze na swoim miejscu, przed pierwszą synchronizacją z opisem, co się tu pojawi.</summary>
    readonly Wpf.Ui.Controls.TextBox _result = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, ClearButtonEnabled = false, Margin = new Thickness(0, 10, 0, 0), PlaceholderText = L.T("Tu pojawi się, co zmieniła synchronizacja.") };
    /// <summary>Gdy coś nie działa: sprawdzenie od nowa, a przy pliku z nowszej wersji aktualizacja programu.</summary>
    readonly Button _retry = new() { Content = L.T("Sprawdź ponownie") };
    readonly Slot _retrySlot;
    readonly Wpf.Ui.Controls.Button _sync = new() { Content = L.T("Synchronizuj teraz"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _off = new() { Content = L.T("Wyłącz"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _close = new() { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true };
    readonly StackPanel _body = new();
    bool _busy, _newer;
    string _stamp = "";
    static SharedSettingsDialog? _open;

    public SharedSettingsDialog() : base(L.T("Wspólne ustawienia"), 620)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        _body.Children.Add(Label(L.T("Hosty, ulubione, motywy, skróty i wyszukiwania takie same na kilku komputerach, przez jeden zaszyfrowany plik w folderze, który sam się kopiuje (chmura, udział sieciowy). Zapamiętane hasła i klucze SSH nie są wysyłane. Układ okna, dyski i zadania synchronizacji zostają osobne."), size: 13));
        _body.Children.Add(Header(L.T("Folder")));
        var pick = new Button { Content = L.T("Wybierz…"), Margin = new Thickness(8, 0, 0, 0) };
        pick.Click += (_, _) => PickFolder();
        var row = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        _folder.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(Steady.Line(_folder));
        _body.Children.Add(row);
        _body.Children.Add(Header(L.T("Hasło pliku")));
        _body.Children.Add(Steady.Lines(_password, 2));
        _set.Click += (_, _) => _ = SetPasswordAsync();
        Steady.Captions(_set, L.T("Ustaw hasło pliku…"), L.T("Wpisz hasło pliku…"));
        _body.Children.Add(_set);
        _body.Children.Add(_atStart);
        // Każda część stanu ma swoje linie, więc zmiana stanu nie przesuwa reszty okna.
        _state.FontWeight = FontWeights.SemiBold;
        _state.VerticalAlignment = VerticalAlignment.Center;
        _state.Text = L.T("Sprawdzam…");
        _detail.Margin = new Thickness(0, 2, 0, 0);
        _news.Foreground = Look.Held; // żółty
        _news.FontWeight = FontWeights.SemiBold;
        _news.Margin = new Thickness(0, 2, 0, 0);
        Steady.Captions(_retry, L.T("Sprawdź ponownie"), L.T("Sprawdź aktualizacje"));
        _retry.Click += (_, _) =>
        {
            if (!_newer) _ = RefreshAsync();
            else CheckForUpdates();
        };
        _retrySlot = new Slot(_retry);
        var head = new DockPanel();
        DockPanel.SetDock(_retrySlot, Dock.Right);
        head.Children.Add(_retrySlot);
        head.Children.Add(Steady.Line(_state));
        _body.Children.Add(new StackPanel { Margin = new Thickness(0, 14, 0, 0), Children = { head, Steady.Lines(_detail, 3), Steady.Line(_news) } });
        _body.Children.Add(_result);
        _atStart.IsChecked = Options.AtStart;
        _atStart.Click += (_, _) =>
        {
            Options.AtStart = _atStart.IsChecked == true;
            App.Ops.SaveConfig();
        };

        _sync.Click += (_, _) => _ = SyncAsync();
        _off.Click += (_, _) => _ = TurnOffAsync();
        _close.Click += (_, _) => Close();
        Pieces.Enable(_sync, false, L.T("Sprawdzam…"));
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { _sync, _off, _close },
        };
        var root = new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { _body, footer } };
        SetBody(root);
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Loaded += (_, _) => _ = RefreshAsync();
        // Plik z innego komputera przychodzi z chmury, gdy okno jest otwarte: stan zmienia się sam.
        var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        watch.Tick += async (_, _) =>
        {
            watch.Stop();
            var folder = Options.Folder;
            if (!_busy && await Task.Run(() => SharedSettingsSync.Stamp(folder)) != _stamp) await RefreshAsync();
            if (IsVisible) watch.Start();
        };
        Loaded += (_, _) => watch.Start();
        Closed += (_, _) => watch.Stop();
        Loaded += (_, _) => _open = this;
        Closed += (_, _) => _open = null;
    }

    /// <summary>Kliknięcie w powiadomieniu o zmianach z drugiego komputera: to samo co „Synchronizuj teraz” w tym oknie.</summary>
    public static void OpenAndSync(Window owner)
    {
        if (_open is { } window)
        {
            window.Activate();
            _ = window.SyncIfReadyAsync();
            return;
        }
        window = new SharedSettingsDialog { Owner = owner };
        window.Loaded += (_, _) => _ = window.SyncIfReadyAsync();
        window.ShowDialog();
    }

    async Task SyncIfReadyAsync()
    {
        await RefreshAsync();
        if (_sync.IsEnabled) await SyncAsync();
    }

    static TextBlock Header(string text)
    {
        var t = Label(text);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 14, 0, 4);
        return t;
    }

    async Task RefreshAsync()
    {
        _folder.Text = string.IsNullOrEmpty(Options.Folder) ? L.T("Nie wybrano") : Options.Folder;
        var secrets = Remote.Secrets;
        bool locked = App.Hosts.IsLocked;
        var folder = Options.Folder;
        var (has, stamp, status) = await Task.Run(() =>
        {
            var password = locked ? null : secrets?.Get(SharedSettingsSync.SecretTarget);
            var before = SharedSettingsSync.Stamp(folder);
            return (password != null, before, SharedSettingsSync.Status(folder, password, locked));
        });
        _stamp = stamp;
        _state.Text = "●  " + status.Title;
        _news.Text = status.News;
        _retrySlot.Shown = status.Health == SharedHealth.Fails;
        // Plik zapisany przez nowszy program: ponowne sprawdzanie nic nie da, pomaga aktualizacja.
        _newer = status.Detail == L.T("Wspólne ustawienia zapisała nowsza wersja programu. Zaktualizuj program na tym komputerze.");
        _retry.Content = _newer ? L.T("Sprawdź aktualizacje") : L.T("Sprawdź ponownie");
        var detail = SystemMessages.Explain(status.Detail);
        // Zły albo zepsuty plik: sam powód nie mówi, co dalej.
        if (status.Title == L.T("Nie działa.") && !_newer)
            detail += "\n" + L.T("Przywróć dobry plik z historii wersji chmury albo wybierz inny folder.");
        _detail.Text = detail;
        _state.Foreground = status.Health switch
        {
            SharedHealth.Works => Look.Ok,
            SharedHealth.Todo => Look.Warning,
            SharedHealth.Fails => Look.Error,
            _ => Look.Muted,
        };
        _set.Content = status.AsksPassword ? L.T("Wpisz hasło pliku…") : L.T("Ustaw hasło pliku…");
        _password.Text = locked ? L.T("W zaszyfrowanej bazie hostów (zablokowana).")
            : has ? L.T($"Zapamiętane w {HostsVaultUi.SecretsPlace}. Na drugim komputerze wpisz to samo.")
            : status.AsksPassword ? L.T("Niewpisane. To hasło, które ustawiasz na pierwszym komputerze.")
            : L.T("Nieustawione. To samo hasło wpiszesz na drugim komputerze; bez niego pliku nie da się odczytać.");
        var why = string.IsNullOrEmpty(Options.Folder) ? L.T("Najpierw wybierz folder.")
            : !has && !locked ? L.T("Najpierw ustaw albo wpisz hasło pliku.") : null;
        Pieces.Enable(_sync, why == null && !_busy, why ?? L.T("Synchronizacja już trwa."));
        Pieces.Enable(_off, !string.IsNullOrEmpty(Options.Folder) && !_busy, L.T("Wspólne ustawienia nie są włączone na tym komputerze."));
    }

    /// <summary>Okno się zamyka, a sprawdzanie i pytanie o instalację prowadzi okno główne.</summary>
    void CheckForUpdates()
    {
        var main = Application.Current?.MainWindow as MainWindow;
        Close();
        main?.RunCommand(Cmd.Updates);
    }

    void PickFolder()
    {
        if (FolderPickerDialog.Pick(this, L.T("Folder wspólnych ustawień"), Options.Folder) is not { } path) return;
        if (path != Options.Folder)
        {
            Options.Folder = path;
            SharedSettingsSync.Forget(); // inny folder: nic nie usuwać na podstawie stanu z poprzedniego
            App.Ops.SaveConfig();
        }
        _ = RefreshAsync();
    }

    async Task SetPasswordAsync()
    {
        if (string.IsNullOrEmpty(Options.Folder)) PickFolder();
        if (Options.Folder is not { Length: > 0 } folder) return;
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var file = new SharedSettingsSync(folder, "").FilePath;
        string? password = null;
        if (File.Exists(file))
        {
            // Plik już jest (z drugiego komputera): hasło musi do niego pasować.
            var prompt = new PasswordPromptDialog(L.T("Hasło wspólnych ustawień"), L.T("W folderze jest już plik wspólnych ustawień. Wpisz jego hasło."), L.T("Dalej"),
                pw => Task.Run<string?>(() =>
                {
                    try
                    {
                        new SharedSettingsSync(folder, pw).Load();
                        password = pw;
                        return null;
                    }
                    catch (Exception ex) when (ex is SharedSettingsException or WrongPasswordException or InvalidDataException)
                    {
                        return ex.Message;
                    }
                })) { Owner = this };
            if (prompt.ShowDialog() != true) return;
        }
        else
        {
            var dialog = new NewPasswordDialog(L.T("Hasło wspólnych ustawień"),
                L.T("Tym hasłem szyfrowany jest plik w folderze. Ktoś, kto ma plik, może próbować je zgadnąć, więc nie może być krótkie.")
                + "\n\n" + L.T("Masz już wspólne ustawienia na innym komputerze? Anuluj i poczekaj, aż plik pobierze się do tego folderu."), L.T("Ustaw")) { Owner = this };
            if (dialog.ShowDialog() == true) password = dialog.NewPassword;
        }
        if (password == null) return;
        var secrets = Remote.Secrets;
        while (true)
        {
            try
            {
                await Task.Run(() => secrets!.Set(SharedSettingsSync.SecretTarget, "", password));
                break;
            }
            catch (Exception ex)
            {
                if (!ChoiceDialog.Retry(this, L.T("Wspólne ustawienia"), L.T($"Nie udało się zapamiętać hasła: {SystemMessages.Explain(ex)}\n\nSprawdź, czy Menedżer poświadczeń Windows działa."))) break;
            }
        }
        await RefreshAsync();
    }

    async Task SyncAsync()
    {
        if (_busy || !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        _busy = true;
        _body.IsEnabled = false;
        foreach (var b in new FrameworkElement[] { _sync, _off, _close }) Pieces.Enable(b, false, L.T("Poczekaj, aż skończy się synchronizacja."));
        _state.Text = L.T("Synchronizuję…");
        _state.Foreground = Look.Muted;
        Cursor = Cursors.Wait;
        try
        {
            var message = await SharedSettingsUi.RunAsync(this);
            if (message != null) _result.Text = message;
        }
        finally
        {
            _busy = false;
            _body.IsEnabled = true;
            Pieces.Enable(_close, true, "");
            Cursor = null;
            await RefreshAsync();
        }
    }

    async Task TurnOffAsync()
    {
        if (_busy || string.IsNullOrEmpty(Options.Folder)) return;
        if (new CautionDialog(L.T("Wspólne ustawienia"),
                L.T("Przestać synchronizować na tym komputerze? Ustawienia tutaj i plik w folderze zostają bez zmian. Program zapomni hasło pliku, więc przy ponownym włączeniu wpiszesz je jeszcze raz."), L.T("Wyłącz")) { Owner = this }.ShowDialog() != true)
            return;
        Options.Folder = null;
        Options.AtStart = false;
        _atStart.IsChecked = false;
        SharedSettingsSync.Forget();
        var secrets = Remote.Secrets;
        try { await Task.Run(() => secrets?.Delete(SharedSettingsSync.SecretTarget)); }
        catch (Exception ex) { ErrorLog.Write(ex, "shared-settings"); }
        App.Ops.SaveConfig();
        _result.Text = "";
        await RefreshAsync();
    }
}
