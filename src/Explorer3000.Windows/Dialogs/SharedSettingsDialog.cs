using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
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
    readonly TextBox _result = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    readonly Wpf.Ui.Controls.Button _sync = new() { Content = L.T("Synchronizuj teraz"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
    readonly StackPanel _body = new();
    bool _busy;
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
        row.Children.Add(_folder);
        _body.Children.Add(row);
        _body.Children.Add(Header(L.T("Hasło pliku")));
        _body.Children.Add(_password);
        _set.Click += (_, _) => _ = SetPasswordAsync();
        _body.Children.Add(_set);
        _body.Children.Add(_atStart);
        // Stała wysokość: zmiana stanu nie przesuwa reszty okna.
        _state.FontWeight = FontWeights.SemiBold;
        _detail.Margin = new Thickness(0, 2, 0, 0);
        _detail.TextTrimming = TextTrimming.CharacterEllipsis;
        _detail.MaxHeight = 50;
        _news.Foreground = Look.Held; // żółty
        _news.FontWeight = FontWeights.SemiBold;
        _news.Margin = new Thickness(0, 2, 0, 0);
        _body.Children.Add(new StackPanel { Height = 76, Margin = new Thickness(0, 14, 0, 0), Children = { _state, _detail, _news } });
        _body.Children.Add(_result);
        _password.MinHeight = 32;
        Reserve(_result);
        _atStart.IsChecked = Options.AtStart;
        _atStart.Click += (_, _) =>
        {
            Options.AtStart = _atStart.IsChecked == true;
            App.Ops.SaveConfig();
        };

        _sync.Click += (_, _) => _ = SyncAsync();
        var off = new Button { Content = L.T("Wyłącz"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        off.Click += (_, _) => _ = TurnOffAsync();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { _sync, off, close },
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
        _detail.Text = status.Detail;
        _detail.ToolTip = status.Detail.Length > 0 ? status.Detail : null;
        _news.Text = status.News;
        _news.Visibility = status.News.Length > 0 ? Visibility.Visible : Visibility.Collapsed; // stała wysokość jest w panelu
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
        _sync.IsEnabled = !string.IsNullOrEmpty(Options.Folder) && (has || locked);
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
            var prompt = new PasswordPromptDialog(L.T("Hasło wspólnych ustawień"), L.T("W folderze jest już plik wspólnych ustawień. Wpisz jego hasło."),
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
        try { await Task.Run(() => secrets!.Set(SharedSettingsSync.SecretTarget, "", password)); }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, L.T($"Nie udało się zapamiętać hasła:\n{ex.Message}"), L.T("Wspólne ustawienia"));
        }
        await RefreshAsync();
    }

    async Task SyncAsync()
    {
        if (_busy || !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        _busy = true;
        _body.IsEnabled = _sync.IsEnabled = false;
        Cursor = Cursors.Wait;
        try
        {
            var message = await SharedSettingsUi.RunAsync(this);
            if (message != null)
            {
                _result.Text = message;
                _result.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _busy = false;
            _body.IsEnabled = true;
            Cursor = null;
            await RefreshAsync();
        }
    }

    async Task TurnOffAsync()
    {
        if (_busy || string.IsNullOrEmpty(Options.Folder)) return;
        if (new CautionDialog(L.T("Wspólne ustawienia"),
                L.T("Przestać synchronizować na tym komputerze? Ustawienia tutaj i plik w folderze zostają bez zmian."), L.T("Wyłącz")) { Owner = this }.ShowDialog() != true)
            return;
        Options.Folder = null;
        Options.AtStart = false;
        _atStart.IsChecked = false;
        SharedSettingsSync.Forget();
        var secrets = Remote.Secrets;
        try { await Task.Run(() => secrets?.Delete(SharedSettingsSync.SecretTarget)); }
        catch (Exception ex) { ErrorLog.Write(ex, "shared-settings"); }
        App.Ops.SaveConfig();
        _result.Visibility = Visibility.Collapsed;
        await RefreshAsync();
    }
}
