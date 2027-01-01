using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Wspólne kawałki okien sejfu: kolory, stopka z przyciskiem, który można wyłączyć na czas sprawdzania.</summary>
static class VaultUi
{
    public static readonly Brush Error = Look.Error;
    public static readonly Brush Warning = Look.Warning;

    public static TextBlock Note(string text, Brush? brush = null, double size = 12)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = new Thickness(0, 6, 0, 0) };
        if (brush != null) t.Foreground = brush;
        else t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    public static (FrameworkElement Footer, Wpf.Ui.Controls.Button Ok) Footer(string okText, Action ok, FrameworkElement? left = null)
    {
        var okButton = new Wpf.Ui.Controls.Button { Content = okText, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        okButton.Click += (_, _) => ok();
        var cancel = new Button { Content = L.T("Anuluj"), IsCancel = true, MinWidth = 90 };
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(okButton);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        footer.Children.Add(left ?? new Border());
        return (footer, okButton);
    }
}

/// <summary>
/// Jedno hasło ze sprawdzeniem (odblokowanie bazy, plik do importu, potwierdzenie obecnego hasła). Sprawdzanie idzie
/// w tle (Argon2 trwa ułamek sekundy), a przy złym haśle okno zostaje otwarte z komunikatem - można spróbować znowu.
/// </summary>
public sealed class PasswordPromptDialog : DialogBase
{
    readonly PasswordBox _box = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly Func<string, Task<string?>> _check;
    readonly Wpf.Ui.Controls.Button _ok;
    bool _busy;

    /// <summary>Zamknięte przyciskiem dodatkowym (np. „Nie pamiętam hasła…”).</summary>
    public bool ExtraChosen { get; private set; }

    /// <param name="check">Sprawdza hasło: null = dobre (okno się zamyka), inaczej komunikat błędu.</param>
    /// <param name="extra">Dodatkowy przycisk w lewym dolnym rogu; zamyka okno z <see cref="ExtraChosen"/>.</param>
    public PasswordPromptDialog(string title, string text, string submit, Func<string, Task<string?>> check, string? hint = null, string? extra = null)
        : base(title, 500)
    {
        _check = check;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(text));
        body.Children.Add(_box);
        if (hint != null) body.Children.Add(VaultUi.Note(hint));
        Status.Clear(); // miejsce na błąd jest od początku
        Button? left = null;
        if (extra != null)
        {
            left = new Button { Content = extra, HorizontalAlignment = HorizontalAlignment.Left };
            left.Click += (_, _) =>
            {
                if (_busy) return;
                ExtraChosen = true;
                DialogResult = false;
            };
        }
        var (footer, ok) = VaultUi.Footer(submit, () => _ = SubmitAsync(), left);
        _ok = ok;
        body.Children.Add(footer);
        SetBody(body);
        Loaded += (_, _) => _box.Focus();
        Closing += (_, args) => { if (_busy) args.Cancel = true; };
    }

    async Task SubmitAsync()
    {
        if (_busy) return;
        var pw = _box.Password;
        if (pw.Length == 0)
        {
            ShowError(L.T("Wpisz hasło."));
            return;
        }
        _busy = true;
        _ok.IsEnabled = _box.IsEnabled = false;
        Status.Info(L.T("Sprawdzam hasło…"));
        Cursor = Cursors.Wait;
        string? error;
        try { error = await _check(pw); }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            _busy = false;
            Cursor = null;
            _ok.IsEnabled = _box.IsEnabled = true;
        }
        if (error == null)
        {
            DialogResult = true;
            return;
        }
        ShowError(error);
        _box.Clear();
        _box.Focus();
    }

    void ShowError(string text) => Status.Error(text);
}

/// <summary>Nowe hasło wpisywane dwa razy (opcjonalnie z obecnym), z ostrzeżeniem o krótkim haśle (nie blokuje).</summary>
public sealed class NewPasswordDialog : DialogBase
{
    readonly PasswordBox? _current;
    readonly PasswordBox _new = new();
    readonly PasswordBox _repeat = new();
    string _weak = "";
    readonly Func<string, Task<string?>>? _checkCurrent;
    readonly Wpf.Ui.Controls.Button _ok;
    bool _busy;

    public string NewPassword { get; private set; } = "";

    /// <param name="checkCurrent">Podane: pole „Obecne hasło” i jego sprawdzenie (null = dobre, inaczej komunikat).</param>
    public NewPasswordDialog(string title, string intro, string okText, Func<string, Task<string?>>? checkCurrent = null) : base(title, 540)
    {
        _checkCurrent = checkCurrent;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(intro, size: 13));
        var grid = RemoteUi.Form(out var row);
        grid.Margin = new Thickness(0, 10, 0, 0);
        if (checkCurrent != null)
        {
            _current = new PasswordBox();
            row(L.T("Obecne hasło"), _current, null);
        }
        row(L.T("Nowe hasło"), _new, null);
        row(L.T("Powtórz"), _repeat, null);
        body.Children.Add(grid);
        Status.Clear(); // miejsce na ostrzeżenie o słabym haśle i na błąd
        _new.PasswordChanged += (_, _) =>
        {
            _weak = HostsVault.PasswordWarning(_new.Password) ?? "";
            ShowWeak();
        };
        _repeat.PasswordChanged += (_, _) => ShowWeak();
        var (footer, ok) = VaultUi.Footer(okText, () => _ = SubmitAsync());
        _ok = ok;
        body.Children.Add(footer);
        SetBody(body);
        Loaded += (_, _) => ((UIElement?)_current ?? _new).Focus();
        Closing += (_, args) => { if (_busy) args.Cancel = true; };
    }

    async Task SubmitAsync()
    {
        if (_busy) return;
        if (_current != null && _current.Password.Length == 0) { ShowError(L.T("Wpisz obecne hasło.")); return; }
        if (_new.Password.Length == 0) { ShowError(L.T("Wpisz nowe hasło.")); return; }
        if (_new.Password != _repeat.Password) { ShowError(L.T("Hasła się różnią. Wpisz to samo hasło w obu polach.")); return; }
        if (_current != null && _checkCurrent != null)
        {
            _busy = true;
            _ok.IsEnabled = false;
            Status.Info(L.T("Sprawdzam obecne hasło…"));
            Cursor = Cursors.Wait;
            string? error;
            try { error = await _checkCurrent(_current.Password); }
            catch (Exception ex) { error = ex.Message; }
            finally
            {
                _busy = false;
                Cursor = null;
                _ok.IsEnabled = true;
            }
            if (error != null)
            {
                ShowError(error);
                _current.Clear();
                _current.Focus();
                return;
            }
        }
        NewPassword = _new.Password;
        DialogResult = true;
    }

    void ShowWeak()
    {
        if (_weak.Length > 0) Status.Warn(_weak);
        else Status.Clear();
    }

    void ShowError(string text) => Status.Error(text);
}

/// <summary>Podgląd importu: co jest w pliku, duplikaty, co z nimi zrobić, klucze o zajętych nazwach.</summary>
public sealed class HostsImportDialog : DialogBase
{
    readonly RadioButton _skip = new() { Content = L.T("Pomiń (zostaw te w bazie)"), GroupName = "dup" };
    readonly RadioButton _replace = new() { Content = L.T("Zastąp importowanymi"), GroupName = "dup" };
    readonly RadioButton _both = new() { Content = L.T("Zachowaj oba (importowany z dopiskiem „(import)”)"), GroupName = "dup" };
    readonly CheckBox _overwrite = new() { Margin = new Thickness(0, 6, 0, 0) };

    public DuplicatePolicy Policy => _replace.IsChecked == true ? DuplicatePolicy.Replace : _both.IsChecked == true ? DuplicatePolicy.KeepBoth : DuplicatePolicy.Skip;
    public bool OverwriteKeys => _overwrite.IsChecked == true;

    public HostsImportDialog(HostsImport import, IReadOnlyList<HostEntry> duplicates, IReadOnlyList<string> keyConflicts, DuplicatePolicy defaultPolicy, string secretsGoTo)
        : base(L.T("Import hostów"), 600)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(import.Encrypted ? L.T($"{Path.GetFileName(import.SourcePath)} (zaszyfrowany)") : L.T($"{Path.GetFileName(import.SourcePath)} (lista hostów bez haseł)")));
        var created = import.Encrypted ? "\n" + L.T($"Zapisany: {import.Content.CreatedUtc.ToLocalTime():g}") : "";
        body.Children.Add(VaultUi.Note(L.T($"Hosty: {import.HostCount}\nZapamiętane hasła: {import.SecretCount}\nKlucze SSH: {import.KeyCount}{created}"), size: 13));
        if (import.SecretCount > 0) body.Children.Add(VaultUi.Note(L.T($"Hasła trafią do: {secretsGoTo}.")));

        if (duplicates.Count > 0)
        {
            var names = string.Join(", ", duplicates.Take(8).Select(d => d.DisplayName)) + (duplicates.Count > 8 ? L.T($" i {duplicates.Count - 8} więcej") : "");
            var head = Label(L.T($"Już w bazie ({duplicates.Count}): {names}"), size: 13);
            head.Margin = new Thickness(0, 14, 0, 4);
            body.Children.Add(head);
            foreach (var rb in new[] { _skip, _replace, _both })
            {
                rb.Margin = new Thickness(0, 3, 0, 0);
                body.Children.Add(rb);
            }
            body.Children.Add(VaultUi.Note(L.T("Hasła: przy „Zastąp” nadpisują zapamiętane, w pozostałych przypadkach zapamiętane zostają.")));
        }
        (defaultPolicy switch { DuplicatePolicy.Replace => _replace, DuplicatePolicy.KeepBoth => _both, _ => _skip }).IsChecked = true;

        if (keyConflicts.Count > 0)
        {
            _overwrite.Content = L.T($"Nadpisz istniejące pliki kluczy ({keyConflicts.Count})");
            body.Children.Add(_overwrite);
            body.Children.Add(VaultUi.Note(L.T($"Te pliki mają inną treść niż klucze z importu:\n{string.Join("\n", keyConflicts)}\nBez zaznaczenia klucze z importu zapiszą się obok pod nową nazwą (…-import), a hosty dostaną nową ścieżkę. Po zaznaczeniu poprzednie klucze zostaną obok jako „.przed-importem”."), VaultUi.Warning));
        }
        body.Children.Add(VaultUi.Footer(L.T("Importuj"), () => DialogResult = true).Footer);
        SetBody(body);
    }
}

/// <summary>
/// Okno „Baza hostów”: stan bazy, hasło główne (ustaw / zmień / usuń / zablokuj), automatyczna blokada, eksport,
/// import i kopie zapasowe. Okno niemodalne, jedno na raz (<see cref="HostsVaultUi.Show"/>).
/// </summary>
public sealed class HostsVaultDialog : DialogBase
{
    readonly StackPanel _body = new() { Margin = new Thickness(20, 4, 20, 20) };
    readonly TextBlock _state = Steady.Line(Pieces.Text("", 15, bold: true));
    readonly TextBlock _hostCount = Steady.Line(Pieces.Text("", 12, muted: true));
    readonly TextBlock _secrets = Steady.Lines(Pieces.Text("", 12, muted: true), 2);
    readonly TextBlock _file = Steady.Line(Pieces.Text("", 12, muted: true));
    // Każdy stan bazy ma swój rząd przycisków, wszystkie w tym samym miejscu.
    readonly WrapPanel _plain = new(), _locked = new(), _unlocked = new();
    readonly Variants _pwButtons;
    readonly ComboBox _autoLock = Steady.Choice(new ComboBox { MinWidth = 140 });
    readonly CheckBox _exportAllKeys = new() { Content = L.T("Dołącz wszystkie klucze z folderu .ssh (nie tylko używane przez hosty)"), Margin = new Thickness(0, 6, 0, 0) };
    readonly CheckBox _bEnabled = new() { Content = L.T("Rób kopie automatycznie") };
    readonly CheckBox _bStartup = new() { Content = L.T("przy starcie programu"), Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bDaily = new() { Content = L.T("raz na dobę"), Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bAllKeys = new() { Content = L.T("także klucze z .ssh, których hosty nie używają") };
    readonly Wpf.Ui.Controls.TextBox _bFolder = new() { IsReadOnly = true, PlaceholderText = L.T("nie wybrano - kliknij „Wybierz…”") };
    // Bez HorizontalAlignment.Left (szablon WPF-UI kurczyłby obramowanie do tekstu); do lewej trzyma StackPanel.
    readonly TextBox _bKeep = new() { Width = 70, ToolTip = L.T("Liczba od 1 do 1000; starsze kopie program usuwa") };
    readonly TextBlock _bPwState = Steady.Line(Pieces.Text("", 12, muted: true));
    readonly TextBlock _bLast = Steady.Line(Pieces.Text("", 12, muted: true));
    readonly ListBox _bList = Pieces.Rows(120);
    readonly TextBlock _bEmpty = Steady.Lines(Pieces.Empty(""), 2);
    readonly Button _bSync, _bOpen, _bRestore;
    readonly Action _onChanged;
    bool _loading;

    static readonly int[] LockChoices = [0, 5, 10, 15, 30, 60, 120, 240];
    static HostsStore Hosts => App.Hosts;
    static HostsVaultSettings S => App.Config.HostsVault;

    public HostsVaultDialog() : base(L.T("Baza hostów"), 720)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.CanMinimize;
        ShowInTaskbar = true;
        Status.Clear(); // „Pracuję…” w czasie szyfrowania i zapisu

        // --- stan i hasło główne
        _body.Children.Add(_state);
        _body.Children.Add(new StackPanel { Margin = new Thickness(0, 4, 0, 0), Children = { _hostCount, _secrets, _file } });
        _plain.Children.Add(Small(L.T("Ustaw hasło główne…"), () => _ = SetMasterAsync(),
            L.T("Baza i hasła serwerów w pliku zaszyfrowanym AES-256 (klucz z hasła przez Argon2id)")));
        _locked.Children.Add(Small(L.T("Odblokuj…"), () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
        _locked.Children.Add(Small(L.T("Nie pamiętam hasła…"), () => HostsVaultUi.ForgotPassword(this)));
        _unlocked.Children.Add(Small(L.T("Zablokuj teraz"), () => HostsVaultUi.LockNow(L.T("ręcznie"))));
        _unlocked.Children.Add(Small(L.T("Zmień hasło główne…"), () => _ = ChangeMasterAsync()));
        _unlocked.Children.Add(Small(L.T("Usuń hasło główne…"), () => _ = RemoveMasterAsync()));
        _pwButtons = new Variants(_plain, _locked, _unlocked);
        _body.Children.Add(new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { Small(L.T("Pokaż plik"), () => ShowInExplorer(Hosts.CurrentPath)), _pwButtons } });
        var lockRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var lockLabel = Label(L.T("Blokuj po bezczynności:"), secondary: true, size: 13);
        lockLabel.VerticalAlignment = VerticalAlignment.Center;
        lockLabel.Margin = new Thickness(0, 0, 8, 0);
        lockRow.Children.Add(lockLabel);
        foreach (var m in LockChoices) _autoLock.Items.Add(m == 0 ? L.T("nigdy") : m < 60 ? $"{m} min" : $"{m / 60} h");
        _autoLock.SelectionChanged += (_, _) =>
        {
            if (_loading || _autoLock.SelectedIndex < 0) return;
            S.AutoLockMinutes = LockChoices[_autoLock.SelectedIndex];
            App.Ops.SaveConfig();
        };
        lockRow.Children.Add(_autoLock);
        _body.Children.Add(lockRow);
        _body.Children.Add(VaultUi.Note(L.T("Zaszyfrowana baza blokuje się też przy blokadzie ekranu (Win+L) i przed uśpieniem. Przy blokadzie program zapomina klucz i rozłącza połączenia z serwerami, które wzięły hasło z bazy (trwające kopiowanie kończy się normalnie).")));

        // --- zapisane hasła
        _body.Children.Add(Header(L.T("Zapisane hasła")));
        var saved = new WrapPanel();
        saved.Children.Add(Small(L.T("Zapisane hasła…"), () => new SavedPasswordsDialog { Owner = this }.ShowDialog(),
            L.T("Lista haseł zapamiętanych przez program (bez samych haseł): hosty z licznikiem, wpisy bez hosta, zapominanie")));
        _body.Children.Add(saved);
        _body.Children.Add(VaultUi.Note(L.T("Do którego hosta i sposobu połączenia należą zapamiętane hasła i gdzie leżą; tam też zapomnisz wiele naraz.")));

        // --- eksport i import
        _body.Children.Add(Header(L.T("Eksport i import")));
        var io = new WrapPanel();
        io.Children.Add(Small(L.T("Eksportuj listę hostów (JSON)…"), ExportJson, L.T("Adresy, użytkownicy i sposoby połączenia - bez haseł i kluczy")));
        io.Children.Add(Small(L.T("Eksportuj pełną kopię (.e3kbak)…"), () => _ = ExportFullAsync(), L.T("Hosty, zapamiętane hasła i klucze SSH, zaszyfrowane hasłem eksportu")));
        io.Children.Add(Small(L.T("Importuj…"), () => _ = ImportAsync(), L.T("Plik .json albo .e3kbak z Explorer3000")));
        _body.Children.Add(io);
        _body.Children.Add(_exportAllKeys);
        _body.Children.Add(VaultUi.Note(L.T("Pełna kopia jest zaszyfrowana osobnym hasłem (może być inne niż hasło główne) - bez niego nikt jej nie odczyta, łącznie z listą hostów. Przenosi bazę na inny komputer, także między Windows i Linuksem.")));

        _body.Children.Add(Header(L.T("Na kilku komputerach")));
        var share = new WrapPanel();
        share.Children.Add(Small(L.T("Wspólne ustawienia…"), () => new SharedSettingsDialog { Owner = this }.ShowDialog(),
            L.T("Hosty, ulubione, motywy, skróty i wyszukiwania przez zaszyfrowany plik w wybranym folderze")));
        _body.Children.Add(share);

        // --- kopie zapasowe
        _body.Children.Add(Header(L.T("Kopie zapasowe")));
        _bEnabled.Checked += (_, _) => SaveBackupSettings();
        _bEnabled.Unchecked += (_, _) => SaveBackupSettings();
        _body.Children.Add(_bEnabled);
        var when = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var c in new[] { _bStartup, _bDaily, _bAllKeys })
        {
            c.Checked += (_, _) => SaveBackupSettings();
            c.Unchecked += (_, _) => SaveBackupSettings();
            when.Children.Add(c);
        }
        _body.Children.Add(when);
        var grid = RemoteUi.Form(out var row);
        grid.Margin = new Thickness(0, 6, 0, 0);
        var pick = new Button { Content = L.T("Wybierz…") };
        pick.Click += (_, _) => PickFolder();
        row(L.T("Folder kopii"), _bFolder, pick);
        _bKeep.LostFocus += (_, _) => SaveBackupSettings();
        row(L.T("Zostaw najnowszych"), new StackPanel { Orientation = Orientation.Horizontal, Children = { _bKeep } }, null);
        _body.Children.Add(grid);
        var setPassword = Small(L.T("Ustaw hasło kopii…"), () => _ = SetBackupPasswordAsync());
        setPassword.Margin = new Thickness(10, 0, 0, 0);
        _bPwState.VerticalAlignment = VerticalAlignment.Center;
        var pwRow = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
        DockPanel.SetDock(setPassword, Dock.Right);
        pwRow.Children.Add(setPassword);
        pwRow.Children.Add(_bPwState);
        _body.Children.Add(pwRow);
        var bButtons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        bButtons.Children.Add(Small(L.T("Zrób kopię teraz"), () => _ = BackupNowAsync()));
        _bSync = Small(L.T("Synchronizuj folder kopii…"), SyncFolder, L.T("Otwiera konfigurator synchronizacji z folderem kopii jako źródłem (np. na NAS albo do chmury)"));
        _bOpen = Small(L.T("Otwórz folder"), OpenFolder);
        bButtons.Children.Add(_bSync);
        bButtons.Children.Add(_bOpen);
        _body.Children.Add(bButtons);
        _body.Children.Add(_bLast);
        _bList.MouseDoubleClick += (_, _) => _ = RestoreSelectedAsync();
        _bList.SelectionChanged += (_, _) => UpdateRestore();
        _bEmpty.IsHitTestVisible = false;
        var listCard = Card(new Grid { Children = { _bList, _bEmpty } });
        listCard.Margin = new Thickness(0, 6, 0, 0);
        _body.Children.Add(listCard);
        var restoreRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _bRestore = Small(L.T("Przywróć zaznaczoną…"), () => _ = RestoreSelectedAsync());
        restoreRow.Children.Add(_bRestore);
        _body.Children.Add(restoreRow);
        _body.Children.Add(VaultUi.Note(L.T($"Kopia (.e3kbak) zawiera hosty, hasła i klucze SSH, zaszyfrowane hasłem kopii. Hasło kopii program pamięta w {HostsVaultUi.SecretsPlace}. Zapisz je też w bezpiecznym miejscu: bez niego kopii nie da się odczytać.")));

        var close = new Button { Content = L.T("Zamknij"), IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        close.Click += (_, _) => Close();
        _body.Children.Add(close);

        SetBody(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _onChanged = () => Dispatcher.BeginInvoke(Refresh);
        Hosts.Changed += _onChanged;
        Closed += (_, _) => Hosts.Changed -= _onChanged;
        Loaded += (_, _) => Refresh();
    }

    static TextBlock Header(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return t;
    }

    static Button Small(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        if (tip != null) b.ToolTip = tip;
        b.Click += (_, _) => action();
        return b;
    }

    // ---------------------------------------------------------- stan

    void Refresh()
    {
        _loading = true;
        try
        {
            _state.Text = !Hosts.IsEncrypted ? L.T("Baza bez hasła głównego")
                : Hosts.IsLocked ? L.T("Baza zaszyfrowana hasłem głównym - zablokowana") : L.T("Baza zaszyfrowana hasłem głównym - odblokowana");
            _hostCount.Text = Hosts.IsLocked ? L.T("Hosty: niewidoczne do odblokowania") : L.T($"Hosty: {Hosts.Database.Hosts.Count}");
            _secrets.Text = Hosts.IsEncrypted
                ? (Hosts.IsLocked ? L.T("Hasła serwerów: w zaszyfrowanej bazie") : L.T($"Hasła serwerów w zaszyfrowanej bazie: {Hosts.SecretCount}"))
                : L.T("Hasła serwerów: w Menedżerze poświadczeń Windows (hasło główne przeniesie je do zaszyfrowanej bazy)");
            _file.Text = L.T($"Plik: {Hosts.CurrentPath}");
            _pwButtons.Show(!Hosts.IsEncrypted ? _plain : Hosts.IsLocked ? _locked : _unlocked);

            int li = Array.IndexOf(LockChoices, S.AutoLockMinutes);
            _autoLock.SelectedIndex = li >= 0 ? li : Array.IndexOf(LockChoices, 15);
            Pieces.Enable(_autoLock, Hosts.IsEncrypted, L.T("Działa dopiero przy haśle głównym: kliknij „Ustaw hasło główne…” wyżej."));

            _bEnabled.IsChecked = S.BackupEnabled;
            _bStartup.IsChecked = S.BackupAtStartup;
            _bDaily.IsChecked = S.BackupDaily;
            _bAllKeys.IsChecked = S.BackupAllKeys;
            string needOn = L.T("Najpierw zaznacz „Rób kopie automatycznie”.");
            Pieces.Enable(_bStartup, S.BackupEnabled, needOn);
            Pieces.Enable(_bDaily, S.BackupEnabled, needOn);
            _bFolder.Text = S.BackupFolder ?? "";
            bool chosen = !string.IsNullOrEmpty(S.BackupFolder);
            _bFolder.ToolTip = chosen ? S.BackupFolder : null;
            _bKeep.Text = S.BackupKeep.ToString();
            _bLast.Text = S.LastBackupUtc is { } last ? L.T($"Ostatnia automatyczna kopia: {last.ToLocalTime():g}") : L.T("Automatycznej kopii jeszcze nie było.");
            string noFolder = L.T("Najpierw wybierz folder kopii przyciskiem „Wybierz…”.");
            Pieces.Enable(_bSync, chosen, noFolder);
            Pieces.Enable(_bOpen, chosen && Directory.Exists(S.BackupFolder), chosen ? L.T("Tego folderu jeszcze nie ma: powstanie przy pierwszej kopii.") : noFolder);
            _bList.Items.Clear();
            if (chosen)
            {
                foreach (var f in HostsBundle.ListBackups(S.BackupFolder!))
                {
                    var fi = new FileInfo(f);
                    var row = Pieces.Line($"{fi.LastWriteTime:g}    {fi.Name}    {Math.Max(1, fi.Length / 1024)} KB", 13);
                    _bList.Items.Add(new ListBoxItem { Content = row, Tag = f });
                }
            }
            _bEmpty.Text = _bList.Items.Count > 0 ? "" : chosen ? L.T("Brak kopii w folderze. Pierwszą zrobi przycisk „Zrób kopię teraz”.") : L.T("Nie wybrano folderu kopii.");
            UpdateRestore();
        }
        finally
        {
            _loading = false;
        }
        _ = RefreshBackupPasswordAsync();
    }

    void UpdateRestore() => Pieces.Enable(_bRestore, (_bList.SelectedItem as ListBoxItem)?.Tag is string, L.T("Najpierw zaznacz kopię na liście."));

    async Task RefreshBackupPasswordAsync()
    {
        if (Hosts.IsLocked)
        {
            _bPwState.Text = L.T("Hasło kopii: w zaszyfrowanej bazie (zablokowana)");
            return;
        }
        var quiet = HostsVaultUi.Quiet;
        bool has = quiet != null && await Task.Run(() => quiet.Get(HostsVault.BackupSecretTarget) != null);
        _bPwState.Text = has ? L.T("Hasło kopii: ustawione") : L.T("Hasło kopii: nieustawione - automatyczne kopie się nie zrobią");
        _bPwState.Foreground = has ? Look.Muted : VaultUi.Warning;
    }

    void SaveBackupSettings()
    {
        if (_loading) return;
        S.BackupEnabled = _bEnabled.IsChecked == true;
        S.BackupAtStartup = _bStartup.IsChecked == true;
        S.BackupDaily = _bDaily.IsChecked == true;
        S.BackupAllKeys = _bAllKeys.IsChecked == true;
        if (int.TryParse(_bKeep.Text.Trim(), out var keep)) S.BackupKeep = Math.Clamp(keep, 1, 1000);
        _bKeep.Text = S.BackupKeep.ToString();
        App.Ops.SaveConfig();
        if (S.BackupEnabled && string.IsNullOrEmpty(S.BackupFolder)) PickFolder();
    }

    // ---------------------------------------------------------- pomocnicze

    /// <summary>Praca w tle z zablokowanym oknem (Argon2, zapis plików, magazyn haseł).</summary>
    async Task<T> Busy<T>(Func<T> work)
    {
        _body.IsEnabled = false;
        Cursor = Cursors.Wait;
        Status.Info(L.T("Pracuję, to potrwa chwilę…"));
        try { return await Task.Run(work); }
        finally
        {
            Status.Clear();
            Cursor = null;
            _body.IsEnabled = true;
        }
    }

    /// <summary>
    /// Co się nie udało i co zrobić; true = jeszcze raz. Baza, która zablokowała się w trakcie (ekran, bezczynność),
    /// to nie wina pliku ani dysku, dlatego ponowna próba zaczyna się od hasła głównego.
    /// </summary>
    async Task<bool> Failed(string what, Exception ex)
    {
        bool locked = Hosts.IsLocked;
        var again = ChoiceDialog.Retry(this, L.T("Baza hostów"), locked
            ? L.T("Baza hostów zablokowała się, zanim program skończył. Kliknij „Spróbuj ponownie” i podaj hasło główne.")
            : what + "\n\n" + SystemMessages.Explain(ex.Message));
        return again && (!locked || await HostsVaultUi.EnsureUnlockedAsync(this));
    }

    // Domyślnie „Nie” (jak na Linuksie): pytania dotyczą utraty haseł i zastąpienia ustawień, Enter nie może ich wykonać.
    bool Ask(string text, string yes, string? no = null) => Pieces.Confirm(this, L.T("Baza hostów"), text, yes, no);
    void Info(string text) => MessageBox.Show(this, text, L.T("Baza hostów"), MessageBoxButton.OK, MessageBoxImage.Information);

    static void ShowInExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"");
        }
        catch { }
    }

    // ---------------------------------------------------------- hasło główne

    async Task SetMasterAsync()
    {
        var dlg = new NewPasswordDialog(L.T("Hasło główne"),
            L.T("Baza hostów i zapamiętane hasła serwerów będą w pliku zaszyfrowanym tym hasłem (AES-256, klucz przez Argon2id). Hasła przejdą z Menedżera poświadczeń Windows do zaszyfrowanej bazy - inne programy nie wyciągną ich stamtąd.\n\nProgram zapyta o hasło główne przy pierwszym użyciu hostów po starcie. Tego hasła nie da się odzyskać ani zresetować: bez niego baza przepada. Włącz kopie zapasowe (mają osobne hasło) albo zapisz hasło w menedżerze haseł."),
            L.T("Ustaw hasło")) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var password = dlg.NewPassword;
        var targets = HostsVault.KnownTargets(Hosts.Database, Remote.Connections?.Invoke(), App.Config.SharedFolders);
        try
        {
            int moved = await Busy(() => HostsVaultUi.Vault!.EnablePassword(password, targets));
            App.Ops.Status(L.T("Baza hostów zaszyfrowana hasłem głównym"));
            Info(L.T("Hasło główne ustawione. Baza hostów jest teraz w pliku zaszyfrowanym (hosts.e3k).") +
                 (moved > 0 ? "\n\n" + L.T($"Przeniesiono z Menedżera poświadczeń do zaszyfrowanej bazy: {moved} {L.Pl(moved, "hasło", "hasła", "haseł")}.") : ""));
        }
        catch (Exception ex)
        {
            Refresh();
            if (await Failed(L.T("Nie udało się ustawić hasła głównego. Sprawdź, czy na dysku jest wolne miejsce, i spróbuj jeszcze raz."), ex)) await SetMasterAsync();
        }
        Refresh();
    }

    async Task ChangeMasterAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var dlg = new NewPasswordDialog(L.T("Zmiana hasła głównego"), L.T("Podaj obecne hasło główne i nowe hasło. Zapamiętane hasła serwerów zostaną przeszyfrowane nowym kluczem."),
            L.T("Zmień hasło"), async current => await Task.Run(() => Hosts.CheckPassword(current)) ? null : L.T("Złe obecne hasło.")) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var password = dlg.NewPassword;
        try
        {
            await Busy(() => { Hosts.SetPassword(password); return 0; });
            Info(L.T("Hasło główne zmienione.\n\nUwaga: starsze kopie zapasowe mają własne hasło (hasło kopii) - ta zmiana ich nie dotyczy."));
        }
        catch (Exception ex)
        {
            Refresh();
            if (await Failed(L.T("Nie udało się zmienić hasła głównego. Sprawdź, czy na dysku jest wolne miejsce, i spróbuj jeszcze raz."), ex)) await ChangeMasterAsync();
        }
        Refresh();
    }

    async Task RemoveMasterAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var confirm = new PasswordPromptDialog(L.T("Usuń hasło główne"),
            L.T("Baza hostów przestanie być zaszyfrowana (plik hosts.json), a zapamiętane hasła serwerów wrócą do Menedżera poświadczeń Windows. Podaj obecne hasło główne."), L.T("Usuń hasło"),
            async pw => await Task.Run(() => Hosts.CheckPassword(pw)) ? null : L.T("Złe hasło. Spróbuj jeszcze raz.")) { Owner = this };
        if (confirm.ShowDialog() != true) return;
        try
        {
            var result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: false));
            if (!result.Removed)
            {
                if (!Ask(L.T($"Nie udało się zapisać {result.Failed.Count} haseł w Menedżerze poświadczeń:\n{string.Join("\n", result.Failed.Take(10))}\n\nUsunąć hasło główne mimo to? Te hasła przepadną - program zapyta o nie przy następnym połączeniu."), L.T("Usuń mimo to"), L.T("Anuluj"))) return;
                result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: true));
            }
            App.Ops.Status(L.T("Baza hostów bez hasła głównego"));
            Info(L.T("Hasło główne usunięte. Baza hostów nie jest już zaszyfrowana (plik hosts.json), a haseł w niej nie ma.") +
                 (result.Moved > 0 ? "\n\n" + L.T($"Przeniesiono do Menedżera poświadczeń Windows: {result.Moved} {L.Pl(result.Moved, "hasło", "hasła", "haseł")}.") : ""));
        }
        catch (Exception ex)
        {
            Refresh();
            if (await Failed(L.T("Nie udało się usunąć hasła głównego. Sprawdź, czy Menedżer poświadczeń Windows działa, i spróbuj jeszcze raz."), ex)) await RemoveMasterAsync();
        }
        Refresh();
    }

    // ---------------------------------------------------------- eksport i import

    void ExportJson()
    {
        _ = ExportJsonAsync();
    }

    async Task ExportJsonAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var dlg = new SaveFileDialog { Title = L.T("Eksportuj listę hostów"), FileName = "explorer3000-hosty.json", Filter = L.T("Lista hostów (*.json)|*.json") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var db = Hosts.Snapshot(); // baza mogła się zablokować, gdy było otwarte okno wyboru pliku
            SafeFile.Write(dlg.FileName, HostsBundle.ExportHostsJson(db));
            App.Ops.Status(L.T($"Zapisano listę hostów ({db.Hosts.Count}) bez haseł: {dlg.FileName}"));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się zapisać listy hostów. Wybierz folder, w którym możesz zapisywać."), ex)) await ExportJsonAsync();
        }
    }

    async Task ExportFullAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var pw = new NewPasswordDialog(L.T("Hasło eksportu"),
            L.T("Plik będzie zaszyfrowany tym hasłem (może być inne niż hasło główne). To kopia całego programu: hosty, zapamiętane hasła, klucze SSH i ustawienia (obszary robocze, synchronizacja, udostępnione foldery). Bez tego hasła pliku nie da się odczytać - także Tobie."), L.T("Dalej")) { Owner = this };
        if (pw.ShowDialog() != true) return;
        var password = pw.NewPassword;
        var dlg = new SaveFileDialog
        {
            Title = L.T("Eksportuj pełną kopię"),
            FileName = "explorer3000-hosty-" + DateTime.Now.ToString("yyyy-MM-dd") + HostsBundle.EncryptedExtension,
            Filter = L.T("Kopia hostów Explorer3000 (*.e3kbak)|*.e3kbak"),
        };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        bool allKeys = _exportAllKeys.IsChecked == true;
        try
        {
            var content = await Busy(() =>
            {
                var c = HostsVault.CollectFull(Hosts, Remote.Secrets, allKeys);
                SafeFile.Write(path, HostsBundle.Encrypt(c, password));
                return c;
            });
            Info(L.T($"Zapisano: {path}\n\nHosty: {content.Hosts?.Hosts.Count ?? 0}\nHasła: {content.Secrets.Count}\nKlucze SSH: {content.Keys.Count}") + (content.Config != null ? "\n" + L.T("Ustawienia programu: tak") : "")
                + (content.Unreadable.Count > 0 ? "\n\n" + L.T($"Kopia jest niepełna - nie udało się odczytać: {string.Join(", ", content.Unreadable)}") : ""));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się zapisać kopii. Wybierz folder, w którym możesz zapisywać i w którym jest wolne miejsce."), ex)) await ExportFullAsync();
        }
    }

    async Task ImportAsync()
    {
        var dlg = new OpenFileDialog { Title = L.T("Importuj hosty"), Filter = L.T("Hosty Explorer3000 (*.e3kbak;*.json)|*.e3kbak;*.json|Wszystkie pliki|*.*") };
        if (dlg.ShowDialog(this) != true) return;
        await ImportFileAsync(dlg.FileName, restore: false);
    }

    async Task ImportFileAsync(string path, bool restore)
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        HostsImport? import = null;
        try
        {
            if (HostsImport.NeedsPassword(path))
            {
                if (restore && HostsVaultUi.Quiet is { } quiet)
                {
                    // Najpierw zapamiętane hasło kopii - bez pytania.
                    import = await Busy(() =>
                    {
                        var saved = quiet.Get(HostsVault.BackupSecretTarget);
                        if (saved == null) return null;
                        try { return HostsImport.Read(path, saved); }
                        catch (WrongPasswordException) { return null; }
                    });
                }
                if (import == null)
                {
                    var ask = new PasswordPromptDialog(L.T("Zaszyfrowany plik"),
                        L.T($"Plik {Path.GetFileName(path)} jest zaszyfrowany. Podaj hasło, którym go zapisano (hasło eksportu albo hasło kopii zapasowych)."), L.T("Otwórz plik"),
                        async pw =>
                        {
                            try
                            {
                                import = await Task.Run(() => HostsImport.Read(path, pw));
                                return null;
                            }
                            catch (WrongPasswordException) { return L.T("Złe hasło albo plik jest uszkodzony. Spróbuj jeszcze raz."); }
                            catch (InvalidDataException ex) { return ex.Message; }
                        }) { Owner = this };
                    if (ask.ShowDialog() != true || import == null) return;
                }
            }
            else
            {
                import = await Busy(() => HostsImport.Read(path, null));
            }
        }
        catch (Exception ex)
        {
            if (Ask(L.T($"Nie udało się odczytać pliku {Path.GetFileName(path)}. To musi być plik .json albo .e3kbak zapisany w Explorer3000.") + "\n\n" + SystemMessages.Explain(ex.Message),
                    L.T("Wybierz inny plik…"), L.T("Zamknij")))
                await ImportAsync();
            return;
        }

        var conflicts = HostsBundle.KeyConflicts(import.Content, SshKeys.Folder);
        var preview = new HostsImportDialog(import, import.Duplicates(Hosts.Database), conflicts,
            restore ? DuplicatePolicy.Replace : DuplicatePolicy.Skip, HostsVaultUi.SecretsPlace) { Owner = this };
        if (preview.ShowDialog() != true) return;
        var policy = preview.Policy;
        IReadOnlyCollection<string> overwrite = preview.OverwriteKeys ? conflicts : Array.Empty<string>();
        var imp = import;
        try
        {
            var summary = await Busy(() => HostsVault.Apply(Hosts, Remote.Secrets, imp, policy, SshKeys.Folder, overwrite));
            App.Ops.Status(L.T($"Import hostów: dodane {summary.Merge.Added}, zastąpione {summary.Merge.Replaced}, pominięte {summary.Merge.Skipped}"));
            Info(L.T("Import zakończony.") + "\n\n" + summary.Describe());
        }
        catch (Exception ex)
        {
            Refresh();
            if (await Failed(L.T("Import się nie udał. Sprawdź komunikat niżej i spróbuj jeszcze raz."), ex)) await ImportFileAsync(path, restore);
            return;
        }
        Refresh();
        await OfferProgramRestoreAsync(imp);
    }

    /// <summary>Kopia z ustawieniami programu: pytanie o przywrócenie config.json i haseł udostępnień, potem ponowne uruchomienie.</summary>
    async Task OfferProgramRestoreAsync(HostsImport imp)
    {
        if (imp.Content.Config == null) return;
        AppConfig cfg;
        try { cfg = HostsVault.ProgramIn(imp.Content)!; }
        catch (Exception ex)
        {
            Info(L.T("Nie udało się odczytać ustawień programu z tej kopii. Hosty są już zaimportowane, ustawienia programu zostają bez zmian.") + "\n\n" + SystemMessages.Explain(ex.Message));
            return;
        }
        var question = L.T($"Kopia zawiera też ustawienia programu: obszary robocze ({cfg.Workspaces.Count}), zadania synchronizacji ({cfg.SyncJobs.Count}), udostępnione foldery ({cfg.SharedFolders.Count}) i pozostałe ustawienia.\n\nPrzywrócić je? Obecne ustawienia zostaną zastąpione (kopia zostaje obok jako config.json.przed-przywroceniem), a program uruchomi się ponownie.");
        var commands = HostsVault.CommandPreview(cfg);
        // Z programami do uruchamiania: pełna lista przed zgodą, jak przy imporcie menu.
        if (commands.Length == 0 ? !Ask(question, L.T("Przywróć i uruchom ponownie"), L.T("Nie przywracaj"))
            : new CommandListDialog(L.T("Ustawienia programu"),
                question + "\n\n" + L.T("Przywrócone ustawienia będą uruchamiać poniższe programy. Przywracaj tylko kopie z zaufanego źródła."),
                commands, null, L.T("Przywróć i uruchom ponownie")) { Owner = this }.ShowDialog() != true) return;
        try
        {
            await Busy(() => HostsVault.RestoreProgram(imp.Content, Remote.Secrets));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się przywrócić ustawień programu. Sprawdź, czy na dysku jest wolne miejsce, i spróbuj jeszcze raz."), ex)) await OfferProgramRestoreAsync(imp);
            return;
        }
        App.RestartAfterRestore();
    }

    // ---------------------------------------------------------- kopie zapasowe

    void PickFolder()
    {
        if (FolderPickerDialog.Pick(this, L.T("Folder kopii zapasowych bazy hostów"), S.BackupFolder) is not { } folder) return;
        S.BackupFolder = folder;
        App.Ops.SaveConfig();
        Refresh();
    }

    async Task SetBackupPasswordAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var dlg = new NewPasswordDialog(L.T("Hasło kopii zapasowych"),
            L.T($"Kopie zapasowe będą zaszyfrowane tym hasłem. Program zapamięta je w {HostsVaultUi.SecretsPlace}, żeby robić kopie bez pytania. Zapisz je też w bezpiecznym miejscu poza tym komputerem: przy przywracaniu na nowym komputerze będzie potrzebne."), L.T("Zapisz")) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var password = dlg.NewPassword;
        try
        {
            await Busy(() => { Remote.Secrets!.Set(HostsVault.BackupSecretTarget, "", password); return 0; });
            App.Ops.Status(L.T("Hasło kopii zapasowych zapisane"));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się zapisać hasła kopii. Sprawdź, czy Menedżer poświadczeń Windows działa."), ex)) await SetBackupPasswordAsync();
        }
        Refresh();
    }

    async Task BackupNowAsync()
    {
        if (string.IsNullOrEmpty(S.BackupFolder))
        {
            PickFolder();
            if (string.IsNullOrEmpty(S.BackupFolder)) return;
        }
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        try
        {
            var path = await Busy(() => HostsVaultUi.Backups!.RunNow());
            if (path == null) Info(L.T("Baza hostów jest pusta - kopii nie zrobiono (pusta kopia wypchnęłaby starsze z folderu). Dodaj host w sekcji „Hosty” na pasku bocznym i zrób kopię jeszcze raz."));
            else App.Ops.Status(L.T($"Kopia zapasowa bazy hostów: {path}"));
        }
        catch (BackupPasswordMissingException)
        {
            if (Ask(L.T("Nie ustawiono hasła kopii zapasowych. Ustawić je teraz?"), L.T("Ustaw hasło kopii"))) await SetBackupPasswordAsync();
        }
        catch (Exception ex)
        {
            Refresh();
            if (await Failed(L.T("Nie udało się zrobić kopii. Sprawdź, czy folder kopii jest dostępny i ma wolne miejsce."), ex)) await BackupNowAsync();
        }
        Refresh();
    }

    async Task RestoreSelectedAsync()
    {
        if ((_bList.SelectedItem as ListBoxItem)?.Tag is not string path) return;
        await ImportFileAsync(path, restore: true);
    }

    void SyncFolder()
    {
        if (string.IsNullOrEmpty(S.BackupFolder)) return;
        try { Directory.CreateDirectory(S.BackupFolder); }
        catch (Exception ex)
        {
            Status.Error(ex.Message, (L.T("Wybierz inny folder…"), PickFolder));
            return;
        }
        App.Ops.AddToSync(S.BackupFolder);
    }

    void OpenFolder()
    {
        if (string.IsNullOrEmpty(S.BackupFolder) || !Directory.Exists(S.BackupFolder)) return;
        try { Process.Start("explorer.exe", $"\"{S.BackupFolder}\""); } catch { }
    }
}
