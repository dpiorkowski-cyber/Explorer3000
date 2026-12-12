using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    public static readonly Brush Error = new SolidColorBrush(Color.FromRgb(0xE0, 0x4F, 0x4F));
    public static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x2E));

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
        var cancel = new Button { Content = "Anuluj", IsCancel = true, MinWidth = 90 };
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
    readonly TextBlock _error = VaultUi.Note("", VaultUi.Error, 13);
    readonly Func<string, Task<string?>> _check;
    readonly Wpf.Ui.Controls.Button _ok;
    bool _busy;

    /// <summary>Zamknięte przyciskiem dodatkowym (np. „Nie pamiętam hasła…”).</summary>
    public bool ExtraChosen { get; private set; }

    /// <param name="check">Sprawdza hasło: null = dobre (okno się zamyka), inaczej komunikat błędu.</param>
    /// <param name="extra">Dodatkowy przycisk w lewym dolnym rogu; zamyka okno z <see cref="ExtraChosen"/>.</param>
    public PasswordPromptDialog(string title, string text, Func<string, Task<string?>> check, string? hint = null, string? extra = null)
        : base(title, 500)
    {
        _check = check;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(text));
        body.Children.Add(_box);
        _error.Visibility = Visibility.Collapsed;
        body.Children.Add(_error);
        if (hint != null) body.Children.Add(VaultUi.Note(hint));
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
        var (footer, ok) = VaultUi.Footer("OK", () => _ = SubmitAsync(), left);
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
            ShowError("Wpisz hasło.");
            return;
        }
        _busy = true;
        _ok.IsEnabled = _box.IsEnabled = false;
        _error.Visibility = Visibility.Collapsed;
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

    void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }
}

/// <summary>Nowe hasło wpisywane dwa razy (opcjonalnie z obecnym), z ostrzeżeniem o krótkim haśle (nie blokuje).</summary>
public sealed class NewPasswordDialog : DialogBase
{
    readonly PasswordBox? _current;
    readonly PasswordBox _new = new();
    readonly PasswordBox _repeat = new();
    readonly TextBlock _warning = VaultUi.Note("", VaultUi.Warning);
    readonly TextBlock _error = VaultUi.Note("", VaultUi.Error, 13);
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
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(intro, size: 13));
        var grid = RemoteUi.Form(out var row);
        grid.Margin = new Thickness(0, 10, 0, 0);
        if (checkCurrent != null)
        {
            _current = new PasswordBox();
            row("Obecne hasło", _current, null);
        }
        row("Nowe hasło", _new, null);
        row("Powtórz", _repeat, null);
        body.Children.Add(grid);
        _warning.Visibility = _error.Visibility = Visibility.Collapsed;
        body.Children.Add(_warning);
        body.Children.Add(_error);
        _new.PasswordChanged += (_, _) =>
        {
            var w = HostsVault.PasswordWarning(_new.Password);
            _warning.Text = w ?? "";
            _warning.Visibility = w == null ? Visibility.Collapsed : Visibility.Visible;
        };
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
        if (_current != null && _current.Password.Length == 0) { ShowError("Wpisz obecne hasło."); return; }
        if (_new.Password.Length == 0) { ShowError("Wpisz nowe hasło."); return; }
        if (_new.Password != _repeat.Password) { ShowError("Hasła się różnią. Wpisz to samo hasło w obu polach."); return; }
        if (_current != null && _checkCurrent != null)
        {
            _busy = true;
            _ok.IsEnabled = false;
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

    void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }
}

/// <summary>Podgląd importu: co jest w pliku, duplikaty, co z nimi zrobić, klucze o zajętych nazwach.</summary>
public sealed class HostsImportDialog : DialogBase
{
    readonly RadioButton _skip = new() { Content = "Pomiń (zostaw te w bazie)", GroupName = "dup" };
    readonly RadioButton _replace = new() { Content = "Zastąp importowanymi", GroupName = "dup" };
    readonly RadioButton _both = new() { Content = "Zachowaj oba (importowany z dopiskiem „(import)”)", GroupName = "dup" };
    readonly CheckBox _overwrite = new() { Margin = new Thickness(0, 6, 0, 0) };

    public DuplicatePolicy Policy => _replace.IsChecked == true ? DuplicatePolicy.Replace : _both.IsChecked == true ? DuplicatePolicy.KeepBoth : DuplicatePolicy.Skip;
    public bool OverwriteKeys => _overwrite.IsChecked == true;

    public HostsImportDialog(HostsImport import, IReadOnlyList<HostEntry> duplicates, IReadOnlyList<string> keyConflicts, DuplicatePolicy defaultPolicy, string secretsGoTo)
        : base("Import hostów", 600)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(Path.GetFileName(import.SourcePath) + (import.Encrypted ? " (zaszyfrowany)" : " (lista hostów bez haseł)")));
        var created = import.Encrypted ? $"\nZapisany: {import.Content.CreatedUtc.ToLocalTime():g}" : "";
        body.Children.Add(VaultUi.Note($"Hosty: {import.HostCount}\nZapamiętane hasła: {import.SecretCount}\nKlucze SSH: {import.KeyCount}{created}", size: 13));
        if (import.SecretCount > 0) body.Children.Add(VaultUi.Note("Hasła trafią do: " + secretsGoTo + "."));

        if (duplicates.Count > 0)
        {
            var names = string.Join(", ", duplicates.Take(8).Select(d => d.DisplayName)) + (duplicates.Count > 8 ? $" i {duplicates.Count - 8} więcej" : "");
            var head = Label($"Już w bazie ({duplicates.Count}): {names}", size: 13);
            head.Margin = new Thickness(0, 14, 0, 4);
            body.Children.Add(head);
            foreach (var rb in new[] { _skip, _replace, _both })
            {
                rb.Margin = new Thickness(0, 3, 0, 0);
                body.Children.Add(rb);
            }
            body.Children.Add(VaultUi.Note("Hasła: przy „Zastąp” nadpisują zapamiętane, w pozostałych przypadkach zapamiętane zostają."));
        }
        (defaultPolicy switch { DuplicatePolicy.Replace => _replace, DuplicatePolicy.KeepBoth => _both, _ => _skip }).IsChecked = true;

        if (keyConflicts.Count > 0)
        {
            _overwrite.Content = $"Nadpisz istniejące pliki kluczy ({keyConflicts.Count})";
            body.Children.Add(_overwrite);
            body.Children.Add(VaultUi.Note("Te pliki mają inną treść niż klucze z importu:\n" + string.Join("\n", keyConflicts) +
                                           "\nBez zaznaczenia klucze z importu zapiszą się obok pod nową nazwą (…-import), a hosty dostaną nową ścieżkę.", VaultUi.Warning));
        }
        body.Children.Add(VaultUi.Footer("Importuj", () => DialogResult = true).Footer);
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
    readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
    readonly WrapPanel _pwButtons = new() { Margin = new Thickness(0, 8, 0, 0) };
    readonly ComboBox _autoLock = new() { MinWidth = 160 };
    readonly CheckBox _exportAllKeys = new() { Content = "Dołącz wszystkie klucze z folderu .ssh (nie tylko używane przez hosty)", Margin = new Thickness(0, 6, 0, 0) };
    readonly CheckBox _bEnabled = new() { Content = "Rób kopie automatycznie" };
    readonly CheckBox _bStartup = new() { Content = "przy starcie programu", Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bDaily = new() { Content = "raz na dobę", Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bAllKeys = new() { Content = "z wszystkimi kluczami z .ssh" };
    readonly TextBox _bFolder = new() { IsReadOnly = true };
    // Bez HorizontalAlignment.Left (szablon WPF-UI kurczyłby obramowanie do tekstu); do lewej trzyma StackPanel.
    readonly TextBox _bKeep = new() { Width = 70 };
    readonly TextBlock _bPwState = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    readonly TextBlock _bLast = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
    readonly ListBox _bList = new() { Height = 120, Margin = new Thickness(0, 6, 0, 0) };
    readonly Border _pwFrame;
    readonly StackPanel _pwList = new();
    readonly TextBlock _pwNote = VaultUi.Note("");
    readonly WrapPanel _pwActions = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly List<(CheckBox Box, SavedPassword Item)> _pwRows = new();
    Button? _pwForget;
    int _pwGeneration;
    readonly Action _onChanged;
    bool _loading;

    const string SystemPlace = "Menedżer poświadczeń Windows";

    static readonly int[] LockChoices = [0, 5, 10, 15, 30, 60, 120, 240];
    static HostsStore Hosts => App.Hosts;
    static HostsVaultSettings S => App.Config.HostsVault;

    public HostsVaultDialog() : base("Baza hostów", 720)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.CanMinimize;
        ShowInTaskbar = true;
        foreach (var t in new[] { _details, _bPwState, _bLast }) t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        // --- stan i hasło główne
        _body.Children.Add(_state);
        _body.Children.Add(_details);
        _body.Children.Add(_pwButtons);
        var lockRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var lockLabel = Label("Blokuj po bezczynności:", secondary: true, size: 13);
        lockLabel.VerticalAlignment = VerticalAlignment.Center;
        lockLabel.Margin = new Thickness(0, 0, 8, 0);
        lockRow.Children.Add(lockLabel);
        foreach (var m in LockChoices) _autoLock.Items.Add(m == 0 ? "nigdy" : m < 60 ? $"{m} min" : $"{m / 60} h");
        _autoLock.SelectionChanged += (_, _) =>
        {
            if (_loading || _autoLock.SelectedIndex < 0) return;
            S.AutoLockMinutes = LockChoices[_autoLock.SelectedIndex];
            App.Ops.SaveConfig();
        };
        lockRow.Children.Add(_autoLock);
        _body.Children.Add(lockRow);
        _body.Children.Add(VaultUi.Note("Zaszyfrowana baza blokuje się też przy blokadzie ekranu (Win+L) i przed uśpieniem. Przy blokadzie program zapomina klucz " +
                                        "i rozłącza połączenia z serwerami, które wzięły hasło z bazy (trwające kopiowanie kończy się normalnie)."));

        // --- zapisane hasła
        _body.Children.Add(Header("Zapisane hasła"));
        _body.Children.Add(VaultUi.Note("Hasła zapamiętane przez program: do którego hosta i sposobu połączenia należą i gdzie leżą. " +
                                        "Samych haseł lista nie pokazuje ani nie kopiuje."));
        _pwFrame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 8, 0, 0),
            Child = new ScrollViewer { Content = _pwList, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        _pwFrame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _body.Children.Add(_pwFrame);
        _body.Children.Add(_pwNote);
        _body.Children.Add(_pwActions);

        // --- eksport i import
        _body.Children.Add(Header("Eksport i import"));
        var io = new WrapPanel();
        io.Children.Add(Small("Eksportuj listę hostów (JSON)…", ExportJson, "Adresy, użytkownicy i sposoby połączenia - bez haseł i kluczy"));
        io.Children.Add(Small("Eksportuj pełną kopię (.e3kbak)…", () => _ = ExportFullAsync(), "Hosty, zapamiętane hasła i klucze SSH, zaszyfrowane hasłem eksportu"));
        io.Children.Add(Small("Importuj…", () => _ = ImportAsync(), "Plik .json albo .e3kbak z Explorer3000"));
        _body.Children.Add(io);
        _body.Children.Add(_exportAllKeys);
        _body.Children.Add(VaultUi.Note("Pełna kopia jest zaszyfrowana osobnym hasłem (może być inne niż hasło główne) - bez niego nikt jej nie odczyta, łącznie z listą hostów. " +
                                        "Przenosi bazę na inny komputer, także między Windows i Linuksem."));

        // --- kopie zapasowe
        _body.Children.Add(Header("Kopie zapasowe"));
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
        var pick = new Button { Content = "Wybierz…" };
        pick.Click += (_, _) => PickFolder();
        row("Folder kopii", _bFolder, pick);
        _bKeep.LostFocus += (_, _) => SaveBackupSettings();
        row("Zostaw najnowszych", new StackPanel { Orientation = Orientation.Horizontal, Children = { _bKeep } }, null);
        _body.Children.Add(grid);
        var pwRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        pwRow.Children.Add(_bPwState);
        pwRow.Children.Add(Small("Ustaw hasło kopii…", () => _ = SetBackupPasswordAsync()));
        _body.Children.Add(pwRow);
        var bButtons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        bButtons.Children.Add(Small("Zrób kopię teraz", () => _ = BackupNowAsync()));
        bButtons.Children.Add(Small("Synchronizuj folder kopii…", SyncFolder, "Otwiera konfigurator synchronizacji z folderem kopii jako źródłem (np. na NAS albo do chmury)"));
        bButtons.Children.Add(Small("Otwórz folder", OpenFolder));
        _body.Children.Add(bButtons);
        _body.Children.Add(_bLast);
        _bList.MouseDoubleClick += (_, _) => _ = RestoreSelectedAsync();
        _body.Children.Add(_bList);
        var restoreRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        restoreRow.Children.Add(Small("Przywróć zaznaczoną…", () => _ = RestoreSelectedAsync()));
        _body.Children.Add(restoreRow);
        _body.Children.Add(VaultUi.Note("Kopia (.e3kbak) zawiera hosty, hasła i klucze SSH, zaszyfrowane hasłem kopii. Hasło kopii program pamięta w " +
                                        HostsVaultUi.SecretsPlace + ". Zapisz je też w bezpiecznym miejscu: bez niego kopii nie da się odczytać."));

        var close = new Button { Content = "Zamknij", IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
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
            if (!Hosts.IsEncrypted)
                _state.Text = "Baza bez hasła głównego";
            else
                _state.Text = Hosts.IsLocked ? "Baza zaszyfrowana hasłem głównym - zablokowana" : "Baza zaszyfrowana hasłem głównym - odblokowana";
            var lines = new List<string>();
            if (Hosts.IsLocked) lines.Add("Hosty: niewidoczne do odblokowania");
            else lines.Add($"Hosty: {Hosts.Database.Hosts.Count}");
            lines.Add(Hosts.IsEncrypted
                ? (Hosts.IsLocked ? "Hasła serwerów: w zaszyfrowanej bazie" : $"Hasła serwerów w zaszyfrowanej bazie: {Hosts.SecretCount}")
                : "Hasła serwerów: w Menedżerze poświadczeń Windows (hasło główne przeniesie je do zaszyfrowanej bazy)");
            lines.Add("Plik: " + Hosts.CurrentPath);
            _details.Text = string.Join("\n", lines);

            _pwButtons.Children.Clear();
            if (!Hosts.IsEncrypted)
            {
                _pwButtons.Children.Add(Small("Ustaw hasło główne…", () => _ = SetMasterAsync(),
                    "Baza i hasła serwerów w pliku zaszyfrowanym AES-256 (klucz z hasła przez Argon2id)"));
            }
            else if (Hosts.IsLocked)
            {
                _pwButtons.Children.Add(Small("Odblokuj…", () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
                _pwButtons.Children.Add(Small("Nie pamiętam hasła…", () => HostsVaultUi.ForgotPassword(this)));
            }
            else
            {
                _pwButtons.Children.Add(Small("Zablokuj teraz", () => HostsVaultUi.LockNow("ręcznie")));
                _pwButtons.Children.Add(Small("Zmień hasło główne…", () => _ = ChangeMasterAsync()));
                _pwButtons.Children.Add(Small("Usuń hasło główne…", () => _ = RemoveMasterAsync()));
            }
            _pwButtons.Children.Add(Small("Pokaż plik", () => ShowInExplorer(Hosts.CurrentPath)));

            _autoLock.SelectedIndex = Math.Max(0, Array.IndexOf(LockChoices, S.AutoLockMinutes) is var i && i >= 0 ? i : Array.IndexOf(LockChoices, 15));
            _autoLock.IsEnabled = Hosts.IsEncrypted;

            _bEnabled.IsChecked = S.BackupEnabled;
            _bStartup.IsChecked = S.BackupAtStartup;
            _bDaily.IsChecked = S.BackupDaily;
            _bAllKeys.IsChecked = S.BackupAllKeys;
            _bFolder.Text = S.BackupFolder ?? "";
            _bKeep.Text = S.BackupKeep.ToString();
            _bLast.Text = S.LastBackupUtc is { } last ? $"Ostatnia automatyczna kopia: {last.ToLocalTime():g}" : "Automatycznej kopii jeszcze nie było.";
            _bList.Items.Clear();
            if (!string.IsNullOrEmpty(S.BackupFolder))
            {
                foreach (var f in HostsBundle.ListBackups(S.BackupFolder))
                {
                    var fi = new FileInfo(f);
                    _bList.Items.Add(new ListBoxItem { Content = $"{fi.LastWriteTime:g}    {fi.Name}    {Math.Max(1, fi.Length / 1024)} KB", Tag = f });
                }
            }
            if (_bList.Items.Count == 0) _bList.Items.Add(new ListBoxItem { Content = "Brak kopii w folderze.", IsEnabled = false });
        }
        finally
        {
            _loading = false;
        }
        _ = RefreshBackupPasswordAsync();
        _ = RefreshPasswordsAsync();
    }

    // ---------------------------------------------------------- zapisane hasła

    /// <summary>Lista zapisanych haseł (sprawdzanie magazynów w tle). Starsze odświeżenie, które skończy się później, jest pomijane.</summary>
    async Task RefreshPasswordsAsync()
    {
        int generation = ++_pwGeneration;
        _pwList.Children.Clear();
        _pwRows.Clear();
        _pwActions.Children.Clear();
        _pwForget = null;
        if (Hosts.IsLocked)
        {
            _pwFrame.Visibility = Visibility.Collapsed;
            _pwNote.Text = "Baza hostów jest zablokowana. Lista zapisanych haseł pokaże się po odblokowaniu.";
            _pwActions.Children.Add(Small("Odblokuj…", () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
            return;
        }
        _pwFrame.Visibility = Visibility.Visible;
        _pwNote.Text = "Sprawdzanie zapisanych haseł…";
        var candidates = SavedPasswords.Candidates(Hosts.Database, App.Config.RemoteConnections.ToList());
        var system = HostsVaultUi.Vault?.System;
        SavedPasswordScan scan;
        try
        {
            scan = await Task.Run(() => SavedPasswords.Scan(candidates, Hosts, system, SystemPlace));
        }
        catch (Exception ex)
        {
            if (generation == _pwGeneration) _pwNote.Text = "Nie udało się sprawdzić zapisanych haseł: " + ex.Message;
            return;
        }
        if (generation != _pwGeneration) return;
        if (Hosts.IsLocked)
        {
            _ = RefreshPasswordsAsync(); // zablokowana w międzyczasie
            return;
        }
        RenderPasswords(scan);
    }

    void RenderPasswords(SavedPasswordScan scan)
    {
        _pwList.Children.Clear();
        _pwRows.Clear();
        if (scan.Items.Count == 0)
            _pwList.Children.Add(VaultUi.Note("Brak zapisanych haseł.", size: 13));
        foreach (var section in scan.Items.GroupBy(i => i.Section))
        {
            var head = new TextBlock
            {
                Text = section.Key switch
                {
                    SavedPasswordSection.Hosts => "Hosty",
                    SavedPasswordSection.Backup => "Baza hostów",
                    _ => "Bez hosta",
                },
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, _pwList.Children.Count == 0 ? 2 : 10, 0, 2),
            };
            head.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _pwList.Children.Add(head);
            if (section.Key == SavedPasswordSection.Orphan)
            {
                var note = VaultUi.Note("Wpisy programu, których nie używa żaden host (host usunięty albo zmieniony adres, użytkownik lub port). Można je zapomnieć.");
                note.Margin = new Thickness(0, 0, 0, 4);
                _pwList.Children.Add(note);
            }
            foreach (var item in section)
            {
                var box = PasswordRow(item);
                _pwRows.Add((box, item));
                _pwList.Children.Add(box);
            }
        }

        var lines = new List<string> { scan.Items.Count == 0 ? "" : $"Zapisanych haseł: {scan.Items.Count}." };
        if (scan.SystemError != null) lines.Add("Menedżer poświadczeń: nie wszystko udało się sprawdzić (" + scan.SystemError + ").");
        else if (scan.SystemChecked && !scan.SystemListed) lines.Add("Menedżer poświadczeń nie podał listy wpisów - wpisy bez hosta mogą się nie pokazać.");
        _pwNote.Text = string.Join(" ", lines.Where(l => l.Length > 0));

        _pwActions.Children.Clear();
        _pwForget = Small("Zapomnij zaznaczone…", () => _ = ForgetSelectedAsync(), "Usuwa zaznaczone hasła z magazynu i rozłącza połączenia, które ich używają");
        _pwForget.IsEnabled = false;
        _pwActions.Children.Add(_pwForget);
        if (_pwRows.Count > 1)
            _pwActions.Children.Add(Small("Zaznacz wszystkie", () =>
            {
                bool all = _pwRows.All(r => r.Box.IsChecked == true);
                foreach (var (b, _) in _pwRows) b.IsChecked = !all;
            }, "Drugie kliknięcie odznacza wszystkie"));
        _pwActions.Children.Add(Small("Odśwież", () => _ = RefreshPasswordsAsync()));
    }

    CheckBox PasswordRow(SavedPassword item)
    {
        var title = new TextBlock
        {
            Text = item.HostName + (item.Group.Length > 0 ? $"   (grupa {item.Group})" : ""),
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        var parts = new List<string> { item.KindName };
        if (item.User.Length > 0) parts.Add("użytkownik " + item.User);
        parts.Add(item.LocationName);
        var sub = new TextBlock { Text = string.Join("   ·   ", parts), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var box = new CheckBox
        {
            Content = new StackPanel { Children = { title, sub } },
            Margin = new Thickness(0, 2, 0, 4),
            ToolTip = "Wpis: " + item.Target,
        };
        box.Checked += (_, _) => UpdateForgetButton();
        box.Unchecked += (_, _) => UpdateForgetButton();
        return box;
    }

    void UpdateForgetButton()
    {
        if (_pwForget == null) return;
        int n = _pwRows.Count(r => r.Box.IsChecked == true);
        _pwForget.IsEnabled = n > 0;
        _pwForget.Content = n > 1 ? $"Zapomnij zaznaczone ({n})…" : "Zapomnij zaznaczone…";
    }

    async Task ForgetSelectedAsync()
    {
        var items = _pwRows.Where(r => r.Box.IsChecked == true).Select(r => r.Item).ToList();
        if (items.Count == 0) return;
        if (MessageBox.Show(this, SavedPasswords.ConfirmText(items), "Zapisane hasła", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (Hosts.IsLocked && items.Any(i => i.Location == SecretLocation.Vault) && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;

        // RDP przez HostLaunch.ForgetRdpPassword: usuwa też poświadczenie TERMSRV/host, z którego korzysta mstsc.
        var rdp = new Dictionary<string, (HostEntry Host, HostMethod Method)>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in items.Where(i => i.Kind == SavedPasswordKind.Rdp && i.HostId != null))
        {
            var h = Hosts.Database.Hosts.FirstOrDefault(x => x.Id == i.HostId);
            var m = h?.Methods.FirstOrDefault(x => x.Id == i.MethodId);
            if (h != null && m != null) rdp[i.Target] = (h, m);
        }
        var system = HostsVaultUi.Vault?.System;
        SavedPasswordForget result;
        try
        {
            result = await Busy(() => SavedPasswords.Forget(Hosts, system, items, i =>
            {
                if (rdp.TryGetValue(i.Target, out var hm)) HostLaunch.ForgetRdpPassword(hm.Host, hm.Method);
            }));
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zapomnieć haseł:\n" + ex.Message);
            return;
        }

        var busyNote = DisconnectUsing(result.RemovedTargets);
        if (result.Removed.Count > 0)
            App.Ops.Status(result.Removed.Count == 1 ? "Zapomniano zapisane hasło" : $"Zapomniano zapisane hasła: {result.Removed.Count}");
        if (result.Failed.Count > 0)
            Warn($"Nie udało się zapomnieć {result.Failed.Count} haseł:\n" +
                 string.Join("\n", result.Failed.Take(10).Select(f => "• " + f.Item.Describe() + ": " + f.Error)) + busyNote);
        else if (busyNote.Length > 0)
            Info(busyNote.Trim());
        await RefreshPasswordsAsync();
    }

    /// <summary>
    /// Rozłącza połączenia, które biorą hasło spod zapomnianych celów (SSH.NET i pula FTP trzymają je w pamięci, dopóki
    /// sesja żyje). Połączenia z trwającym kopiowaniem zostają do jego końca - zwraca o nich uwagę albo pusty tekst.
    /// </summary>
    static string DisconnectUsing(HashSet<string> targets)
    {
        if (targets.Count == 0) return "";
        var all = (Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()).Concat(Hosts.Connections);
        var inUse = SavedPasswords.ConnectionsUsing(all, targets);
        var busy = inUse.Where(Remote.IsBusy).ToList();
        var close = inUse.Where(c => !busy.Contains(c)).ToList();
        if (close.Count > 0)
            _ = Task.Run(() =>
            {
                foreach (var c in close)
                {
                    try { Remote.Disconnect(c); } catch { }
                }
            });
        return busy.Count == 0 ? ""
            : "\n\nPołączenia z trwającym kopiowaniem zostają do jego końca (" + string.Join(", ", busy.Select(c => c.DisplayName)) +
              ") - potem rozłącz je w menu hosta, żeby program zapomniał hasło także w pamięci.";
    }

    async Task RefreshBackupPasswordAsync()
    {
        if (Hosts.IsLocked)
        {
            _bPwState.Text = "Hasło kopii: w zaszyfrowanej bazie (zablokowana)";
            return;
        }
        var quiet = HostsVaultUi.Quiet;
        bool has = quiet != null && await Task.Run(() => quiet.Get(HostsVault.BackupSecretTarget) != null);
        _bPwState.Text = has ? "Hasło kopii: ustawione" : "Hasło kopii: nieustawione - automatyczne kopie się nie zrobią";
        _bPwState.Foreground = has ? (Brush)FindResource("TextFillColorSecondaryBrush") : VaultUi.Warning;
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
        try { return await Task.Run(work); }
        finally
        {
            Cursor = null;
            _body.IsEnabled = true;
        }
    }

    bool Ask(string text) => MessageBox.Show(this, text, "Baza hostów", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    void Info(string text) => MessageBox.Show(this, text, "Baza hostów", MessageBoxButton.OK, MessageBoxImage.Information);
    void Warn(string text) => MessageBox.Show(this, text, "Baza hostów", MessageBoxButton.OK, MessageBoxImage.Warning);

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
        var dlg = new NewPasswordDialog("Hasło główne",
            "Baza hostów i zapamiętane hasła serwerów będą w pliku zaszyfrowanym tym hasłem (AES-256, klucz przez Argon2id). " +
            "Hasła przejdą z Menedżera poświadczeń Windows do zaszyfrowanej bazy - inne programy nie wyciągną ich stamtąd.\n\n" +
            "Program zapyta o hasło główne przy pierwszym użyciu hostów po starcie. Tego hasła nie da się odzyskać ani zresetować: " +
            "bez niego baza przepada. Włącz kopie zapasowe (mają osobne hasło) albo zapisz hasło w menedżerze haseł.",
            "Ustaw hasło") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var password = dlg.NewPassword;
        var targets = HostsVault.KnownTargets(Hosts.Database, Remote.Connections?.Invoke());
        try
        {
            int moved = await Busy(() => HostsVaultUi.Vault!.EnablePassword(password, targets));
            App.Ops.Status("Baza hostów zaszyfrowana hasłem głównym");
            Info("Hasło główne ustawione. Baza hostów jest teraz w pliku zaszyfrowanym (hosts.e3k)." +
                 (moved > 0 ? $"\n\nPrzeniesiono {moved} zapamiętanych haseł z Menedżera poświadczeń do zaszyfrowanej bazy." : ""));
        }
        catch (Exception ex)
        {
            Warn("Nie udało się ustawić hasła głównego:\n" + ex.Message);
        }
        Refresh();
    }

    async Task ChangeMasterAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var dlg = new NewPasswordDialog("Zmiana hasła głównego", "Podaj obecne hasło główne i nowe hasło. Zapamiętane hasła serwerów zostaną przeszyfrowane nowym kluczem.",
            "Zmień hasło", async current => await Task.Run(() => Hosts.CheckPassword(current)) ? null : "Złe obecne hasło.") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var password = dlg.NewPassword;
        try
        {
            await Busy(() => { Hosts.SetPassword(password); return 0; });
            Info("Hasło główne zmienione.\n\nUwaga: starsze kopie zapasowe mają własne hasło (hasło kopii) - ta zmiana ich nie dotyczy.");
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zmienić hasła:\n" + ex.Message);
        }
        Refresh();
    }

    async Task RemoveMasterAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var confirm = new PasswordPromptDialog("Usuń hasło główne",
            "Baza hostów wróci do jawnego pliku hosts.json, a zapamiętane hasła serwerów do Menedżera poświadczeń Windows. Podaj obecne hasło główne.",
            async pw => await Task.Run(() => Hosts.CheckPassword(pw)) ? null : "Złe hasło. Spróbuj jeszcze raz.") { Owner = this };
        if (confirm.ShowDialog() != true) return;
        try
        {
            var result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: false));
            if (!result.Removed)
            {
                if (!Ask($"Nie udało się zapisać {result.Failed.Count} haseł w Menedżerze poświadczeń:\n{string.Join("\n", result.Failed.Take(10))}\n\n" +
                         "Usunąć hasło główne mimo to? Te hasła przepadną - program zapyta o nie przy następnym połączeniu.")) return;
                result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: true));
            }
            App.Ops.Status("Baza hostów bez hasła głównego");
            Info("Hasło główne usunięte. Baza jest w jawnym pliku hosts.json (bez haseł)." +
                 (result.Moved > 0 ? $"\n\nPrzeniesiono {result.Moved} haseł do Menedżera poświadczeń Windows." : ""));
        }
        catch (Exception ex)
        {
            Warn("Nie udało się usunąć hasła głównego:\n" + ex.Message);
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
        var dlg = new SaveFileDialog { Title = "Eksportuj listę hostów", FileName = "explorer3000-hosty.json", Filter = "Lista hostów (*.json)|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dlg.FileName, HostsBundle.ExportHostsJson(Hosts.Database));
            App.Ops.Status($"Zapisano listę hostów ({Hosts.Database.Hosts.Count}) bez haseł: {dlg.FileName}");
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zapisać pliku:\n" + ex.Message);
        }
    }

    async Task ExportFullAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var pw = new NewPasswordDialog("Hasło eksportu",
            "Plik będzie zaszyfrowany tym hasłem (może być inne niż hasło główne). Zawiera hosty, zapamiętane hasła i klucze SSH. " +
            "Bez tego hasła pliku nie da się odczytać - także Tobie.", "Dalej") { Owner = this };
        if (pw.ShowDialog() != true) return;
        var password = pw.NewPassword;
        var dlg = new SaveFileDialog
        {
            Title = "Eksportuj pełną kopię",
            FileName = "explorer3000-hosty-" + DateTime.Now.ToString("yyyy-MM-dd") + HostsBundle.EncryptedExtension,
            Filter = "Kopia hostów Explorer3000 (*.e3kbak)|*.e3kbak",
        };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        bool allKeys = _exportAllKeys.IsChecked == true;
        try
        {
            var content = await Busy(() =>
            {
                var c = HostsVault.CollectFull(Hosts, Remote.Secrets, allKeys);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, HostsBundle.Encrypt(c, password));
                File.Move(tmp, path, overwrite: true);
                return c;
            });
            Info($"Zapisano: {path}\n\nHosty: {content.Hosts?.Hosts.Count ?? 0}\nHasła: {content.Secrets.Count}\nKlucze SSH: {content.Keys.Count}");
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zapisać kopii:\n" + ex.Message);
        }
    }

    async Task ImportAsync()
    {
        var dlg = new OpenFileDialog { Title = "Importuj hosty", Filter = "Hosty Explorer3000 (*.e3kbak;*.json)|*.e3kbak;*.json|Wszystkie pliki|*.*" };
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
                    var ask = new PasswordPromptDialog("Zaszyfrowany plik",
                        $"Plik {Path.GetFileName(path)} jest zaszyfrowany. Podaj hasło, którym go zapisano (hasło eksportu albo hasło kopii zapasowych).",
                        async pw =>
                        {
                            try
                            {
                                import = await Task.Run(() => HostsImport.Read(path, pw));
                                return null;
                            }
                            catch (WrongPasswordException) { return "Złe hasło albo plik jest uszkodzony. Spróbuj jeszcze raz."; }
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
            Warn("Nie udało się odczytać pliku:\n" + ex.Message);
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
            App.Ops.Status($"Import hostów: dodane {summary.Merge.Added}, zastąpione {summary.Merge.Replaced}, pominięte {summary.Merge.Skipped}");
            Info("Import zakończony.\n\n" + summary.Describe());
        }
        catch (Exception ex)
        {
            Warn("Import się nie udał:\n" + ex.Message);
        }
        Refresh();
    }

    // ---------------------------------------------------------- kopie zapasowe

    void PickFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Folder kopii zapasowych bazy hostów" };
        if (!string.IsNullOrEmpty(S.BackupFolder) && Directory.Exists(S.BackupFolder)) dlg.InitialDirectory = S.BackupFolder;
        if (dlg.ShowDialog(this) != true) return;
        S.BackupFolder = dlg.FolderName;
        App.Ops.SaveConfig();
        Refresh();
    }

    async Task SetBackupPasswordAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var dlg = new NewPasswordDialog("Hasło kopii zapasowych",
            "Kopie zapasowe będą zaszyfrowane tym hasłem. Program zapamięta je w " + HostsVaultUi.SecretsPlace + ", żeby robić kopie bez pytania. " +
            "Zapisz je też w bezpiecznym miejscu poza tym komputerem: przy przywracaniu na nowym komputerze będzie potrzebne.", "Zapisz") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var password = dlg.NewPassword;
        try
        {
            await Busy(() => { Remote.Secrets!.Set(HostsVault.BackupSecretTarget, "", password); return 0; });
            App.Ops.Status("Hasło kopii zapasowych zapisane");
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zapisać hasła kopii:\n" + ex.Message);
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
            if (path == null) Info("Baza hostów jest pusta - kopii nie zrobiono (pusta kopia wypchnęłaby starsze z folderu).");
            else App.Ops.Status("Kopia zapasowa bazy hostów: " + path);
        }
        catch (BackupPasswordMissingException)
        {
            if (Ask("Nie ustawiono hasła kopii zapasowych. Ustawić je teraz?")) await SetBackupPasswordAsync();
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zrobić kopii:\n" + ex.Message);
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
        if (string.IsNullOrEmpty(S.BackupFolder))
        {
            Info("Najpierw wybierz folder kopii.");
            return;
        }
        Directory.CreateDirectory(S.BackupFolder);
        App.Ops.AddToSync(S.BackupFolder);
    }

    void OpenFolder()
    {
        if (string.IsNullOrEmpty(S.BackupFolder) || !Directory.Exists(S.BackupFolder)) return;
        try { Process.Start("explorer.exe", $"\"{S.BackupFolder}\""); } catch { }
    }
}
