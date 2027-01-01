using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Wspólne ustawienia kilku komputerów: folder, hasło pliku i synchronizacja.</summary>
public sealed class SharedSettingsWindow : DialogWindow
{
    static SharedSettingsOptions Options => App.Config.SharedSettings;

    readonly TextBlock _folder = Look.Text("", 13);
    readonly TextBlock _password = Look.Text("", 12, muted: true);
    readonly Button _set;
    readonly CheckBox _atStart = new() { Content = L.T("Synchronizuj przy starcie programu") };
    readonly TextBlock _state = Look.Text("", 14, bold: true);
    readonly TextBlock _detail = Look.Text("", 12);
    readonly TextBlock _news = Look.Text("", 12, bold: true);
    /// <summary>Zawsze na swoim miejscu, przed pierwszą synchronizacją z opisem, co się tu pojawi.</summary>
    readonly TextBox _result = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 130, PlaceholderText = L.T("Tu pojawi się, co zmieniła synchronizacja.") };
    /// <summary>Gdy coś nie działa: sprawdzenie od nowa, a przy pliku z nowszej wersji aktualizacja programu.</summary>
    readonly Button _retry = new() { Content = L.T("Sprawdź ponownie") };
    readonly Slot _retrySlot;
    readonly Button _sync, _off, _close;

    bool _busy, _newer;
    string _stamp = "";
    static SharedSettingsWindow? _open;

    public SharedSettingsWindow() : base(L.T("Wspólne ustawienia"), 620)
    {
        Body.Children.Add(Look.Text(L.T("Hosty, ulubione, motywy, skróty i wyszukiwania takie same na kilku komputerach, przez jeden zaszyfrowany plik w folderze, który sam się kopiuje (chmura, udział sieciowy). Zapamiętane hasła i klucze SSH nie są wysyłane. Układ okna, dyski i zadania synchronizacji zostają osobne."), 13));
        Body.Children.Add(Look.Text(L.T("Folder"), 14, bold: true));
        var pick = Look.Button(L.T("Wybierz…"), () => _ = PickFolderAsync());
        pick.Margin = new Thickness(8, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        _folder.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        row.Children.Add(Steady.Line(_folder));
        Body.Children.Add(row);
        Body.Children.Add(Look.Text(L.T("Hasło pliku"), 14, bold: true));
        Body.Children.Add(Steady.Lines(_password, 2));
        _set = Look.Button(L.T("Ustaw hasło pliku…"), () => _ = SetPasswordAsync());
        Steady.Captions(_set, L.T("Ustaw hasło pliku…"), L.T("Wpisz hasło pliku…"));
        Body.Children.Add(new WrapPanel { Children = { _set } });
        Body.Children.Add(_atStart);
        // Każda część stanu ma swoje linie, więc zmiana stanu nie przesuwa reszty okna.
        _news.Foreground = Look.Held; // żółty
        _state.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        _state.Text = L.T("Sprawdzam…");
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
        Body.Children.Add(new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0), Children = { head, Steady.Lines(_detail, 3), Steady.Line(_news) } });
        Body.Children.Add(_result);
        _atStart.IsChecked = Options.AtStart;
        _atStart.IsCheckedChanged += (_, _) =>
        {
            Options.AtStart = _atStart.IsChecked == true;
            App.Ops.Save();
        };

        _sync = AddButton(L.T("Synchronizuj teraz"), () => _ = SyncAsync(), primary: true);
        _off = AddButton(L.T("Wyłącz"), () => _ = TurnOffAsync());
        _close = AddButton(L.T("Zamknij"), () => Close(false));
        Pieces.Enable(_sync, false, L.T("Sprawdzam…"));
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Opened += (_, _) => _ = RefreshAsync();
        // Plik z innego komputera przychodzi z chmury, gdy okno jest otwarte: stan zmienia się sam.
        var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        watch.Tick += async (_, _) =>
        {
            watch.Stop();
            var folder = Options.Folder;
            if (!_busy && await Task.Run(() => SharedSettingsSync.Stamp(folder)) != _stamp) await RefreshAsync();
            if (IsVisible) watch.Start();
        };
        Opened += (_, _) => watch.Start();
        Closed += (_, _) => watch.Stop();
        Opened += (_, _) => _open = this;
        Closed += (_, _) => _open = null;
    }

    /// <summary>Okno się zamyka, a sprawdzanie i pytanie o instalację prowadzi okno główne.</summary>
    void CheckForUpdates()
    {
        var main = (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
        Close(false);
        main?.RunCommand(Cmd.Updates);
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
        window = new SharedSettingsWindow();
        window.Opened += (_, _) => _ = window.SyncIfReadyAsync();
        _ = window.ShowDialog<bool>(owner);
    }

    async Task SyncIfReadyAsync()
    {
        await RefreshAsync();
        if (_sync.IsEnabled) await SyncAsync();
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

    async Task PickFolderAsync()
    {
        if (await FolderPickerWindow.PickAsync(this, L.T("Folder wspólnych ustawień"), Options.Folder) is not { } path) return;
        if (path != Options.Folder)
        {
            Options.Folder = path;
            SharedSettingsSync.Forget(); // inny folder: nic nie usuwać na podstawie stanu z poprzedniego
            App.Ops.Save();
        }
        await RefreshAsync();
    }

    async Task SetPasswordAsync()
    {
        if (string.IsNullOrEmpty(Options.Folder)) await PickFolderAsync();
        if (Options.Folder is not { Length: > 0 } folder) return;
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var file = new SharedSettingsSync(folder, "").FilePath;
        string? password = null;
        if (File.Exists(file))
        {
            // Plik już jest (z drugiego komputera): hasło musi do niego pasować.
            await VaultDialogs.PasswordPrompt(this, L.T("Hasło wspólnych ustawień"), L.T("W folderze jest już plik wspólnych ustawień. Wpisz jego hasło."), L.T("Dalej"),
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
                }));
        }
        else
        {
            password = await VaultDialogs.NewPassword(this, L.T("Hasło wspólnych ustawień"),
                L.T("Tym hasłem szyfrowany jest plik w folderze. Ktoś, kto ma plik, może próbować je zgadnąć, więc nie może być krótkie.")
                + "\n\n" + L.T("Masz już wspólne ustawienia na innym komputerze? Anuluj i poczekaj, aż plik pobierze się do tego folderu."), L.T("Ustaw"));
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
                if (!await Dialogs.Retry(this, L.T("Wspólne ustawienia"), L.T($"Nie udało się zapamiętać hasła: {SystemMessages.Explain(ex)}\n\nSprawdź, czy pęk kluczy systemu (KWallet albo GNOME Keyring) jest odblokowany."))) break;
            }
        }
        await RefreshAsync();
    }

    async Task SyncAsync()
    {
        if (_busy || !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        _busy = true;
        Body.IsEnabled = false;
        foreach (var b in new[] { _sync, _off, _close }) Pieces.Enable(b, false, L.T("Poczekaj, aż skończy się synchronizacja."));
        _state.Text = L.T("Synchronizuję…");
        _state.Foreground = Look.Muted;
        Cursor = new Cursor(StandardCursorType.Wait);
        try
        {
            var message = await SharedSettingsUi.RunAsync(this);
            if (message != null) _result.Text = message;
        }
        finally
        {
            _busy = false;
            Body.IsEnabled = true;
            Pieces.Enable(_close, true, "");
            Cursor = null;
            await RefreshAsync();
        }
    }

    async Task TurnOffAsync()
    {
        if (string.IsNullOrEmpty(Options.Folder)) return;
        if (!await Dialogs.Confirm(this, L.T("Wspólne ustawienia"),
                L.T("Przestać synchronizować na tym komputerze? Ustawienia tutaj i plik w folderze zostają bez zmian. Program zapomni hasło pliku, więc przy ponownym włączeniu wpiszesz je jeszcze raz."), L.T("Wyłącz"), L.T("Anuluj")))
            return;
        Options.Folder = null;
        Options.AtStart = false;
        _atStart.IsChecked = false;
        SharedSettingsSync.Forget();
        var secrets = Remote.Secrets;
        try { await Task.Run(() => secrets?.Delete(SharedSettingsSync.SecretTarget)); }
        catch (Exception ex) { ErrorLog.Write(ex, "shared-settings"); }
        App.Ops.Save();
        _result.Text = "";
        await RefreshAsync();
    }
}
