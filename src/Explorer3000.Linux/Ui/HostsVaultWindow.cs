using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

public enum PromptResult { Cancel, Ok, Extra }

/// <summary>Okna haseł sejfu: jedno hasło ze sprawdzeniem w tle, nowe hasło dwa razy, podgląd importu.</summary>
public static class VaultDialogs
{
    public static readonly IBrush Error = Brushes.IndianRed;
    public static readonly IBrush Warning = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x2E));

    static TextBlock Note(string text, IBrush? brush = null)
    {
        var t = Look.Text(text, 12, muted: brush == null);
        if (brush != null) t.Foreground = brush;
        return t;
    }

    /// <summary>Modalnie, gdy jest widoczny właściciel; inaczej zwykłe okno (np. program pracuje w tle).</summary>
    public static async Task ShowModal(Window w, Window? owner)
    {
        if (owner != null && owner.IsVisible)
        {
            await w.ShowDialog<bool>(owner);
            return;
        }
        var tcs = new TaskCompletionSource();
        w.Closed += (_, _) => tcs.TrySetResult();
        w.Show();
        await tcs.Task;
    }

    /// <summary>
    /// Jedno hasło ze sprawdzeniem (null = dobre, inaczej komunikat). Sprawdzanie w tle (Argon2), przy złym haśle
    /// okno zostaje z komunikatem. <paramref name="extra"/>: przycisk, który zamyka okno z <see cref="PromptResult.Extra"/>.
    /// </summary>
    public static async Task<PromptResult> PasswordPrompt(Window? owner, string title, string text, Func<string, Task<string?>> check,
        string? hint = null, string? extra = null)
    {
        var w = new DialogWindow(title, 500);
        w.Body.Children.Add(Look.Text(text, 14));
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        var error = Note("", Error);
        error.IsVisible = false;
        w.Body.Children.Add(error);
        if (hint != null) w.Body.Children.Add(Note(hint));
        var result = PromptResult.Cancel;
        bool busy = false;
        Button? ok = null;
        async void Submit()
        {
            if (busy) return;
            var pw = box.Text ?? "";
            if (pw.Length == 0)
            {
                error.Text = "Wpisz hasło.";
                error.IsVisible = true;
                return;
            }
            busy = true;
            ok!.IsEnabled = box.IsEnabled = false;
            error.IsVisible = false;
            w.Cursor = new Cursor(StandardCursorType.Wait);
            string? err;
            try { err = await check(pw); }
            catch (Exception ex) { err = ex.Message; }
            finally
            {
                busy = false;
                w.Cursor = null;
                ok.IsEnabled = box.IsEnabled = true;
            }
            if (err == null)
            {
                result = PromptResult.Ok;
                w.Close(true);
                return;
            }
            error.Text = err;
            error.IsVisible = true;
            box.Text = "";
            box.Focus();
        }
        if (extra != null)
            w.AddButton(extra, () =>
            {
                if (busy) return;
                result = PromptResult.Extra;
                w.Close(false);
            });
        ok = w.AddButton("OK", Submit, primary: true);
        w.AddButton("Anuluj", () => { if (!busy) w.Close(false); });
        w.Closing += (_, e) => { if (busy) e.Cancel = true; };
        w.Opened += (_, _) => box.Focus();
        await ShowModal(w, owner);
        return result;
    }

    /// <summary>Nowe hasło dwa razy (opcjonalnie z obecnym i jego sprawdzeniem). Null = anulowano.</summary>
    public static async Task<string?> NewPassword(Window? owner, string title, string intro, string okText, Func<string, Task<string?>>? checkCurrent = null)
    {
        var w = new DialogWindow(title, 540);
        w.Body.Children.Add(Look.Text(intro, 13));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
        TextBox Row(string label)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4), Opacity = 0.75 };
            var b = new TextBox { PasswordChar = '•', Margin = new Thickness(0, 3) };
            Grid.SetRow(l, r);
            Grid.SetRow(b, r);
            Grid.SetColumn(b, 1);
            grid.Children.Add(l);
            grid.Children.Add(b);
            return b;
        }
        var current = checkCurrent != null ? Row("Obecne hasło") : null;
        var fresh = Row("Nowe hasło");
        var repeat = Row("Powtórz");
        w.Body.Children.Add(grid);
        var warning = Note("", Warning);
        var error = Note("", Error);
        warning.IsVisible = error.IsVisible = false;
        w.Body.Children.Add(warning);
        w.Body.Children.Add(error);
        fresh.TextChanged += (_, _) =>
        {
            var msg = HostsVault.PasswordWarning(fresh.Text ?? "");
            warning.Text = msg ?? "";
            warning.IsVisible = msg != null;
        };
        string? result = null;
        bool busy = false;
        Button? ok = null;
        void Fail(string text)
        {
            error.Text = text;
            error.IsVisible = true;
        }
        async void Submit()
        {
            if (busy) return;
            if (current != null && string.IsNullOrEmpty(current.Text)) { Fail("Wpisz obecne hasło."); return; }
            if (string.IsNullOrEmpty(fresh.Text)) { Fail("Wpisz nowe hasło."); return; }
            if (fresh.Text != repeat.Text) { Fail("Hasła się różnią. Wpisz to samo hasło w obu polach."); return; }
            if (current != null && checkCurrent != null)
            {
                busy = true;
                ok!.IsEnabled = false;
                w.Cursor = new Cursor(StandardCursorType.Wait);
                string? err;
                try { err = await checkCurrent(current.Text!); }
                catch (Exception ex) { err = ex.Message; }
                finally
                {
                    busy = false;
                    w.Cursor = null;
                    ok.IsEnabled = true;
                }
                if (err != null)
                {
                    Fail(err);
                    current.Text = "";
                    current.Focus();
                    return;
                }
            }
            result = fresh.Text;
            w.Close(true);
        }
        ok = w.AddButton(okText, Submit, primary: true);
        w.AddButton("Anuluj", () => { if (!busy) w.Close(false); });
        w.Closing += (_, e) => { if (busy) e.Cancel = true; };
        w.Opened += (_, _) => (current ?? fresh).Focus();
        await ShowModal(w, owner);
        return result;
    }

    /// <summary>Podgląd importu: co jest w pliku, duplikaty i co z nimi zrobić, klucze o zajętych nazwach.</summary>
    public static async Task<(bool Ok, DuplicatePolicy Policy, bool OverwriteKeys)> ImportPreview(Window owner, HostsImport import,
        IReadOnlyList<HostEntry> duplicates, IReadOnlyList<string> keyConflicts, DuplicatePolicy defaultPolicy, string secretsGoTo)
    {
        var w = new DialogWindow("Import hostów", 600);
        w.Body.Children.Add(Look.Text(Path.GetFileName(import.SourcePath) + (import.Encrypted ? " (zaszyfrowany)" : " (lista hostów bez haseł)"), 14, bold: true));
        var created = import.Encrypted ? $"\nZapisany: {import.Content.CreatedUtc.ToLocalTime():g}" : "";
        w.Body.Children.Add(Look.Text($"Hosty: {import.HostCount}\nZapamiętane hasła: {import.SecretCount}\nKlucze SSH: {import.KeyCount}{created}", 13));
        if (import.SecretCount > 0) w.Body.Children.Add(Note("Hasła trafią do: " + secretsGoTo + "."));
        var skip = new RadioButton { Content = "Pomiń (zostaw te w bazie)", GroupName = "dup" };
        var replace = new RadioButton { Content = "Zastąp importowanymi", GroupName = "dup" };
        var both = new RadioButton { Content = "Zachowaj oba (importowany z dopiskiem „(import)”)", GroupName = "dup" };
        if (duplicates.Count > 0)
        {
            var names = string.Join(", ", duplicates.Take(8).Select(d => d.DisplayName)) + (duplicates.Count > 8 ? $" i {duplicates.Count - 8} więcej" : "");
            w.Body.Children.Add(Look.Text($"Już w bazie ({duplicates.Count}): {names}", 13, bold: true));
            w.Body.Children.Add(new StackPanel { Spacing = 2, Children = { skip, replace, both } });
            w.Body.Children.Add(Note("Hasła: przy „Zastąp” nadpisują zapamiętane, w pozostałych przypadkach zapamiętane zostają."));
        }
        (defaultPolicy switch { DuplicatePolicy.Replace => replace, DuplicatePolicy.KeepBoth => both, _ => skip }).IsChecked = true;
        var overwrite = new CheckBox();
        if (keyConflicts.Count > 0)
        {
            overwrite.Content = $"Nadpisz istniejące pliki kluczy ({keyConflicts.Count})";
            w.Body.Children.Add(overwrite);
            w.Body.Children.Add(Note("Te pliki mają inną treść niż klucze z importu:\n" + string.Join("\n", keyConflicts) +
                                     "\nBez zaznaczenia klucze z importu zapiszą się obok pod nową nazwą (…-import), a hosty dostaną nową ścieżkę.", Warning));
        }
        bool ok = false;
        w.AddButton("Importuj", () => { ok = true; w.Close(true); }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        var policy = replace.IsChecked == true ? DuplicatePolicy.Replace : both.IsChecked == true ? DuplicatePolicy.KeepBoth : DuplicatePolicy.Skip;
        return (ok, policy, overwrite.IsChecked == true);
    }
}

/// <summary>
/// Okno „Baza hostów”: stan bazy, hasło główne (ustaw / zmień / usuń / zablokuj), automatyczna blokada, eksport,
/// import i kopie zapasowe. Okno niemodalne, jedno na raz (<see cref="HostsVaultUi.ShowAsync"/>).
/// </summary>
public sealed class HostsVaultWindow : DialogWindow
{
    readonly TextBlock _state = Look.Text("", 15, bold: true);
    readonly TextBlock _details = Look.Text("", 12, muted: true);
    readonly WrapPanel _pwButtons = new();
    readonly ComboBox _autoLock = new() { MinWidth = 140 };
    readonly CheckBox _exportAllKeys = new() { Content = "Dołącz wszystkie klucze z folderu .ssh (nie tylko używane przez hosty)" };
    readonly CheckBox _bEnabled = new() { Content = "Rób kopie automatycznie" };
    readonly CheckBox _bStartup = new() { Content = "przy starcie programu", Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bDaily = new() { Content = "raz na dobę", Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bAllKeys = new() { Content = "z wszystkimi kluczami z .ssh" };
    readonly TextBox _bFolder = new() { IsReadOnly = true };
    readonly TextBox _bKeep = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _bPwState = Look.Text("", 12, muted: true);
    readonly TextBlock _bLast = Look.Text("", 12, muted: true);
    readonly ListBox _bList = new() { Height = 120 };
    readonly Border _pwFrame = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6), BorderBrush = Look.Stroke };
    readonly StackPanel _pwList = new() { Spacing = 2 };
    readonly TextBlock _pwNote = Look.Text("", 12, muted: true);
    readonly WrapPanel _pwActions = new();
    readonly List<(CheckBox Box, SavedPassword Item)> _pwRows = new();
    Button? _pwForget;
    int _pwGeneration;
    readonly Action _onChanged;
    bool _loading;

    const string SystemPlace = "pęk kluczy (Secret Service)";

    static readonly int[] LockChoices = [0, 5, 10, 15, 30, 60, 120, 240];
    static HostsStore Hosts => App.Hosts;
    static HostsVaultSettings S => App.Config.HostsVault;

    public HostsVaultWindow() : base("Baza hostów", 720)
    {
        ShowInTaskbar = true;

        // --- stan i hasło główne
        Body.Children.Add(_state);
        Body.Children.Add(_details);
        Body.Children.Add(_pwButtons);
        _autoLock.ItemsSource = LockChoices.Select(m => m == 0 ? "nigdy" : m < 60 ? $"{m} min" : $"{m / 60} h").ToList();
        _autoLock.SelectionChanged += (_, _) =>
        {
            if (_loading || _autoLock.SelectedIndex < 0) return;
            S.AutoLockMinutes = LockChoices[_autoLock.SelectedIndex];
            App.Ops.Save();
        };
        var lockLabel = Look.Text("Blokuj po bezczynności:", 13, muted: true);
        lockLabel.Margin = new Thickness(0, 0, 8, 0);
        Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { lockLabel, _autoLock } });
        Body.Children.Add(Look.Text("Zaszyfrowana baza blokuje się też przy blokadzie ekranu i przed uśpieniem. Przy blokadzie program zapomina klucz " +
                                    "i rozłącza połączenia z serwerami, które wzięły hasło z bazy (trwające kopiowanie kończy się normalnie). " +
                                    "Przy haśle głównym inne programy użytkownika nie mogą też czytać pamięci Explorer3000.", 12, muted: true));

        // --- zapisane hasła
        Body.Children.Add(Look.Text("Zapisane hasła", 14, bold: true));
        Body.Children.Add(Look.Text("Hasła zapamiętane przez program: do którego hosta i sposobu połączenia należą i gdzie leżą. " +
                                    "Samych haseł lista nie pokazuje ani nie kopiuje.", 12, muted: true));
        _pwFrame.Child = new ScrollViewer { Content = _pwList, MaxHeight = 260 };
        Body.Children.Add(_pwFrame);
        Body.Children.Add(_pwNote);
        Body.Children.Add(_pwActions);

        // --- eksport i import
        Body.Children.Add(Look.Text("Eksport i import", 14, bold: true));
        var io = new WrapPanel();
        io.Children.Add(Small("Eksportuj listę hostów (JSON)…", () => _ = ExportJsonAsync(), "Adresy, użytkownicy i sposoby połączenia - bez haseł i kluczy"));
        io.Children.Add(Small("Eksportuj pełną kopię (.e3kbak)…", () => _ = ExportFullAsync(), "Hosty, zapamiętane hasła i klucze SSH, zaszyfrowane hasłem eksportu"));
        io.Children.Add(Small("Importuj…", () => _ = ImportAsync(), "Plik .json albo .e3kbak z Explorer3000"));
        Body.Children.Add(io);
        Body.Children.Add(_exportAllKeys);
        Body.Children.Add(Look.Text("Pełna kopia jest zaszyfrowana osobnym hasłem (może być inne niż hasło główne) - bez niego nikt jej nie odczyta, łącznie z listą hostów. " +
                                    "Przenosi bazę na inny komputer, także między Linuksem i Windows.", 12, muted: true));

        // --- kopie zapasowe
        Body.Children.Add(Look.Text("Kopie zapasowe", 14, bold: true));
        foreach (var c in new[] { _bEnabled, _bStartup, _bDaily, _bAllKeys })
            c.IsCheckedChanged += (_, _) => SaveBackupSettings();
        Body.Children.Add(_bEnabled);
        Body.Children.Add(new WrapPanel { Children = { _bStartup, _bDaily, _bAllKeys } });
        var pick = Look.Button("Wybierz…", () => _ = PickFolderAsync());
        pick.Margin = new Thickness(6, 0, 0, 0);
        var folderRow = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        folderRow.Children.Add(pick);
        folderRow.Children.Add(_bFolder);
        var folderLabel = Look.Text("Folder kopii", 13, muted: true);
        Body.Children.Add(folderLabel);
        Body.Children.Add(folderRow);
        _bKeep.LostFocus += (_, _) => SaveBackupSettings();
        var keepLabel = Look.Text("Zostaw najnowszych:", 13, muted: true);
        keepLabel.Margin = new Thickness(0, 0, 8, 0);
        Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { keepLabel, _bKeep } });
        _bPwState.Margin = new Thickness(0, 0, 10, 0);
        Body.Children.Add(new WrapPanel { Children = { _bPwState, Small("Ustaw hasło kopii…", () => _ = SetBackupPasswordAsync()) } });
        var bButtons = new WrapPanel();
        bButtons.Children.Add(Small("Zrób kopię teraz", () => _ = BackupNowAsync()));
        bButtons.Children.Add(Small("Synchronizuj folder kopii…", SyncFolder, "Otwiera konfigurator synchronizacji z folderem kopii jako źródłem (np. na NAS albo do chmury)"));
        bButtons.Children.Add(Small("Otwórz folder", OpenFolder));
        Body.Children.Add(bButtons);
        Body.Children.Add(_bLast);
        _bList.DoubleTapped += (_, _) => _ = RestoreSelectedAsync();
        Body.Children.Add(_bList);
        Body.Children.Add(new WrapPanel { Children = { Small("Przywróć zaznaczoną…", () => _ = RestoreSelectedAsync()) } });
        Body.Children.Add(Look.Text("Kopia (.e3kbak) zawiera hosty, hasła i klucze SSH, zaszyfrowane hasłem kopii. Hasło kopii program pamięta w " +
                                    HostsVaultUi.SecretsPlace + ". Zapisz je też w bezpiecznym miejscu: bez niego kopii nie da się odczytać.", 12, muted: true));

        AddButton("Zamknij", () => Close(true), primary: true);
        _onChanged = () => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Hosts.Changed += _onChanged;
        Closed += (_, _) => Hosts.Changed -= _onChanged;
        Opened += (_, _) => Refresh();
    }

    static Button Small(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4) };
        b.Click += (_, _) => action();
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    // ---------------------------------------------------------- stan

    void Refresh()
    {
        _loading = true;
        try
        {
            _state.Text = !Hosts.IsEncrypted ? "Baza bez hasła głównego"
                : Hosts.IsLocked ? "Baza zaszyfrowana hasłem głównym - zablokowana" : "Baza zaszyfrowana hasłem głównym - odblokowana";
            var lines = new List<string>
            {
                Hosts.IsLocked ? "Hosty: niewidoczne do odblokowania" : $"Hosty: {Hosts.Database.Hosts.Count}",
                Hosts.IsEncrypted
                    ? (Hosts.IsLocked ? "Hasła serwerów: w zaszyfrowanej bazie" : $"Hasła serwerów w zaszyfrowanej bazie: {Hosts.SecretCount}")
                    : "Hasła serwerów: w pęku kluczy systemu (hasło główne przeniesie je do zaszyfrowanej bazy)",
                "Plik: " + Hosts.CurrentPath,
            };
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
                _pwButtons.Children.Add(Small("Nie pamiętam hasła…", () => _ = HostsVaultUi.ForgotPasswordAsync(this)));
            }
            else
            {
                _pwButtons.Children.Add(Small("Zablokuj teraz", () => HostsVaultUi.LockNow("ręcznie")));
                _pwButtons.Children.Add(Small("Zmień hasło główne…", () => _ = ChangeMasterAsync()));
                _pwButtons.Children.Add(Small("Usuń hasło główne…", () => _ = RemoveMasterAsync()));
            }
            _pwButtons.Children.Add(Small("Pokaż folder", () => OpenPath(Path.GetDirectoryName(Hosts.CurrentPath))));

            int li = Array.IndexOf(LockChoices, S.AutoLockMinutes);
            _autoLock.SelectedIndex = li >= 0 ? li : Array.IndexOf(LockChoices, 15);
            _autoLock.IsEnabled = Hosts.IsEncrypted;

            _bEnabled.IsChecked = S.BackupEnabled;
            _bStartup.IsChecked = S.BackupAtStartup;
            _bDaily.IsChecked = S.BackupDaily;
            _bAllKeys.IsChecked = S.BackupAllKeys;
            _bFolder.Text = S.BackupFolder ?? "";
            _bKeep.Text = S.BackupKeep.ToString();
            _bLast.Text = S.LastBackupUtc is { } last ? $"Ostatnia automatyczna kopia: {last.ToLocalTime():g}" : "Automatycznej kopii jeszcze nie było.";
            var items = new List<Control>();
            if (!string.IsNullOrEmpty(S.BackupFolder))
            {
                foreach (var f in HostsBundle.ListBackups(S.BackupFolder))
                {
                    var fi = new FileInfo(f);
                    items.Add(new ListBoxItem { Content = $"{fi.LastWriteTime:g}    {fi.Name}    {Math.Max(1, fi.Length / 1024)} KB", Tag = f });
                }
            }
            if (items.Count == 0) items.Add(new ListBoxItem { Content = "Brak kopii w folderze.", IsEnabled = false });
            _bList.ItemsSource = items;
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
            _pwFrame.IsVisible = false;
            _pwNote.Text = "Baza hostów jest zablokowana. Lista zapisanych haseł pokaże się po odblokowaniu.";
            _pwActions.Children.Add(Small("Odblokuj…", () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
            return;
        }
        // Bez secret-tool program nie zapisuje haseł w pęku kluczy i nie umie ich z niego usunąć.
        bool tool = SecretToolStore.Available;
        if (!tool && !Hosts.IsEncrypted)
        {
            _pwFrame.IsVisible = false;
            _pwNote.Text = "Brak programu secret-tool (pakiet libsecret-tools), więc program nie zapamiętuje haseł w pęku kluczy i nie pokaże ich listy. " +
                           "Instalacja: sudo apt install libsecret-tools";
            _pwActions.Children.Add(Small("Odśwież", () => _ = RefreshPasswordsAsync()));
            return;
        }
        _pwFrame.IsVisible = true;
        _pwNote.Text = "Sprawdzanie zapisanych haseł…";
        var candidates = SavedPasswords.Candidates(Hosts.Database, App.Config.RemoteConnections.ToList());
        var system = tool ? HostsVaultUi.Vault?.System : null;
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
        RenderPasswords(scan, tool);
    }

    void RenderPasswords(SavedPasswordScan scan, bool tool)
    {
        _pwList.Children.Clear();
        _pwRows.Clear();
        if (scan.Items.Count == 0) _pwList.Children.Add(Look.Text("Brak zapisanych haseł.", 13, muted: true));
        foreach (var section in scan.Items.GroupBy(i => i.Section))
        {
            var head = Look.Text(section.Key switch
            {
                SavedPasswordSection.Hosts => "Hosty",
                SavedPasswordSection.Backup => "Baza hostów",
                _ => "Bez hosta",
            }, 13, bold: true);
            head.Margin = new Thickness(0, _pwList.Children.Count == 0 ? 2 : 10, 0, 2);
            _pwList.Children.Add(head);
            if (section.Key == SavedPasswordSection.Orphan)
                _pwList.Children.Add(Look.Text("Wpisy programu, których nie używa żaden host (host usunięty albo zmieniony adres, użytkownik lub port). Można je zapomnieć.", 12, muted: true));
            foreach (var item in section)
            {
                var box = PasswordRow(item);
                _pwRows.Add((box, item));
                _pwList.Children.Add(box);
            }
        }

        var lines = new List<string>();
        if (scan.Items.Count > 0) lines.Add($"Zapisanych haseł: {scan.Items.Count}.");
        if (!tool) lines.Add("Pęk kluczy nie został sprawdzony: brak programu secret-tool (sudo apt install libsecret-tools).");
        else if (scan.SystemError != null) lines.Add("Pęk kluczy: nie wszystko udało się sprawdzić (" + scan.SystemError + ").");
        else if (scan.SystemChecked && !scan.SystemListed)
            lines.Add("Pęk kluczy nie podał listy wpisów (usługa Secret Service przez D-Bus niedostępna) - wpisy bez hosta mogą się nie pokazać.");
        _pwNote.Text = string.Join(" ", lines);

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
        var title = Look.Text(item.HostName + (item.Group.Length > 0 ? $"   (grupa {item.Group})" : ""), 13, bold: true);
        var parts = new List<string> { item.KindName };
        if (item.User.Length > 0) parts.Add("użytkownik " + item.User);
        parts.Add(item.LocationName);
        var sub = Look.Text(string.Join("   ·   ", parts), 12, muted: true);
        var box = new CheckBox { Content = new StackPanel { Children = { title, sub } } };
        ToolTip.SetTip(box, "Wpis: " + item.Target);
        box.IsCheckedChanged += (_, _) => UpdateForgetButton();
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
        if (!await Ask(SavedPasswords.ConfirmText(items), "Zapomnij", "Anuluj")) return;
        if (Hosts.IsLocked && items.Any(i => i.Location == SecretLocation.Vault) && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var system = SecretToolStore.Available ? HostsVaultUi.Vault?.System : null;
        SavedPasswordForget result;
        try
        {
            result = await Busy(() => SavedPasswords.Forget(Hosts, system, items));
        }
        catch (Exception ex)
        {
            await Info("Nie udało się zapomnieć haseł:\n" + ex.Message);
            return;
        }

        var busyNote = DisconnectUsing(result.RemovedTargets);
        if (result.Removed.Count > 0)
            App.Ops.Status(result.Removed.Count == 1 ? "Zapomniano zapisane hasło" : $"Zapomniano zapisane hasła: {result.Removed.Count}");
        if (result.Failed.Count > 0)
            await Info($"Nie udało się zapomnieć {result.Failed.Count} haseł:\n" +
                       string.Join("\n", result.Failed.Take(10).Select(f => "• " + f.Item.Describe() + ": " + f.Error)) + busyNote);
        else if (busyNote.Length > 0)
            await Info(busyNote.Trim());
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
        _bPwState.Foreground = has ? Look.Muted : VaultDialogs.Warning;
    }

    void SaveBackupSettings()
    {
        if (_loading) return;
        S.BackupEnabled = _bEnabled.IsChecked == true;
        S.BackupAtStartup = _bStartup.IsChecked == true;
        S.BackupDaily = _bDaily.IsChecked == true;
        S.BackupAllKeys = _bAllKeys.IsChecked == true;
        if (int.TryParse((_bKeep.Text ?? "").Trim(), out var keep)) S.BackupKeep = Math.Clamp(keep, 1, 1000);
        _bKeep.Text = S.BackupKeep.ToString();
        App.Ops.Save();
        if (S.BackupEnabled && string.IsNullOrEmpty(S.BackupFolder)) _ = PickFolderAsync();
    }

    // ---------------------------------------------------------- pomocnicze

    /// <summary>Praca w tle z zablokowanym oknem (Argon2, zapis plików, secret-tool).</summary>
    async Task<T> Busy<T>(Func<T> work)
    {
        Body.IsEnabled = false;
        Cursor = new Cursor(StandardCursorType.Wait);
        try { return await Task.Run(work); }
        finally
        {
            Cursor = null;
            Body.IsEnabled = true;
        }
    }

    Task Info(string text) => Dialogs.Info(this, "Baza hostów", text);
    Task<bool> Ask(string text, string yes = "Tak", string no = "Nie") => Dialogs.Confirm(this, "Baza hostów", text, yes, no);

    static void OpenPath(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        try { Desktop.Open(dir); } catch { }
    }

    Task<IStorageFile?> SaveFile(FilePickerSaveOptions o) => ProcessHardening.AllowPortalAsync(() => StorageProvider.SaveFilePickerAsync(o));

    async Task<string?> OpenFile(FilePickerOpenOptions o) =>
        (await ProcessHardening.AllowPortalAsync(() => StorageProvider.OpenFilePickerAsync(o))).FirstOrDefault()?.TryGetLocalPath();

    // ---------------------------------------------------------- hasło główne

    async Task SetMasterAsync()
    {
        var password = await VaultDialogs.NewPassword(this, "Hasło główne",
            "Baza hostów i zapamiętane hasła serwerów będą w pliku zaszyfrowanym tym hasłem (AES-256, klucz przez Argon2id). " +
            "Hasła przejdą z pęku kluczy systemu do zaszyfrowanej bazy - inne programy nie wyciągną ich stamtąd.\n\n" +
            "Program zapyta o hasło główne przy pierwszym użyciu hostów po starcie. Tego hasła nie da się odzyskać ani zresetować: " +
            "bez niego baza przepada. Włącz kopie zapasowe (mają osobne hasło) albo zapisz hasło w menedżerze haseł.",
            "Ustaw hasło");
        if (password == null) return;
        var targets = HostsVault.KnownTargets(Hosts.Database, Remote.Connections?.Invoke());
        try
        {
            int moved = await Busy(() => HostsVaultUi.Vault!.EnablePassword(password, targets));
            App.Ops.Status("Baza hostów zaszyfrowana hasłem głównym");
            await Info("Hasło główne ustawione. Baza hostów jest teraz w pliku zaszyfrowanym (hosts.e3k)." +
                       (moved > 0 ? $"\n\nPrzeniesiono {moved} zapamiętanych haseł z pęku kluczy do zaszyfrowanej bazy." : ""));
        }
        catch (Exception ex)
        {
            await Info("Nie udało się ustawić hasła głównego:\n" + ex.Message);
        }
        Refresh();
    }

    async Task ChangeMasterAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var password = await VaultDialogs.NewPassword(this, "Zmiana hasła głównego",
            "Podaj obecne hasło główne i nowe hasło. Zapamiętane hasła serwerów zostaną przeszyfrowane nowym kluczem.", "Zmień hasło",
            async current => await Task.Run(() => Hosts.CheckPassword(current)) ? null : "Złe obecne hasło.");
        if (password == null) return;
        try
        {
            await Busy(() => { Hosts.SetPassword(password); return 0; });
            await Info("Hasło główne zmienione.\n\nUwaga: starsze kopie zapasowe mają własne hasło (hasło kopii) - ta zmiana ich nie dotyczy.");
        }
        catch (Exception ex)
        {
            await Info("Nie udało się zmienić hasła:\n" + ex.Message);
        }
        Refresh();
    }

    async Task RemoveMasterAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var r = await VaultDialogs.PasswordPrompt(this, "Usuń hasło główne",
            "Baza hostów wróci do jawnego pliku hosts.json, a zapamiętane hasła serwerów do pęku kluczy systemu. Podaj obecne hasło główne.",
            async pw => await Task.Run(() => Hosts.CheckPassword(pw)) ? null : "Złe hasło. Spróbuj jeszcze raz.");
        if (r != PromptResult.Ok) return;
        try
        {
            var result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: false));
            if (!result.Removed)
            {
                var why = SecretToolStore.Available ? "" : "\n\nBrak programu secret-tool (sudo apt install libsecret-tools).";
                if (!await Ask($"Nie udało się zapisać {result.Failed.Count} haseł w pęku kluczy systemu:\n{string.Join("\n", result.Failed.Take(10))}{why}\n\n" +
                               "Usunąć hasło główne mimo to? Te hasła przepadną - program zapyta o nie przy następnym połączeniu.", "Usuń mimo to", "Anuluj")) return;
                result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: true));
            }
            App.Ops.Status("Baza hostów bez hasła głównego");
            await Info("Hasło główne usunięte. Baza jest w jawnym pliku hosts.json (bez haseł)." +
                       (result.Moved > 0 ? $"\n\nPrzeniesiono {result.Moved} haseł do pęku kluczy systemu." : ""));
        }
        catch (Exception ex)
        {
            await Info("Nie udało się usunąć hasła głównego:\n" + ex.Message);
        }
        Refresh();
    }

    // ---------------------------------------------------------- eksport i import

    async Task ExportJsonAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var file = await SaveFile(new FilePickerSaveOptions { Title = "Eksportuj listę hostów", SuggestedFileName = "explorer3000-hosty.json", DefaultExtension = "json" });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            File.WriteAllBytes(path, HostsBundle.ExportHostsJson(Hosts.Database));
            App.Ops.Status($"Zapisano listę hostów ({Hosts.Database.Hosts.Count}) bez haseł: {path}");
        }
        catch (Exception ex)
        {
            await Info("Nie udało się zapisać pliku:\n" + ex.Message);
        }
    }

    async Task ExportFullAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var password = await VaultDialogs.NewPassword(this, "Hasło eksportu",
            "Plik będzie zaszyfrowany tym hasłem (może być inne niż hasło główne). Zawiera hosty, zapamiętane hasła i klucze SSH. " +
            "Bez tego hasła pliku nie da się odczytać - także Tobie.", "Dalej");
        if (password == null) return;
        var file = await SaveFile(new FilePickerSaveOptions
        {
            Title = "Eksportuj pełną kopię",
            SuggestedFileName = "explorer3000-hosty-" + DateTime.Now.ToString("yyyy-MM-dd") + HostsBundle.EncryptedExtension,
            DefaultExtension = "e3kbak",
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        bool allKeys = _exportAllKeys.IsChecked == true;
        try
        {
            var content = await Busy(() =>
            {
                var c = HostsVault.CollectFull(Hosts, Remote.Secrets, allKeys);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, HostsBundle.Encrypt(c, password));
                if (!OperatingSystem.IsWindows())
                {
                    try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
                }
                File.Move(tmp, path, overwrite: true);
                return c;
            });
            await Info($"Zapisano: {path}\n\nHosty: {content.Hosts?.Hosts.Count ?? 0}\nHasła: {content.Secrets.Count}\nKlucze SSH: {content.Keys.Count}");
        }
        catch (Exception ex)
        {
            await Info("Nie udało się zapisać kopii:\n" + ex.Message);
        }
    }

    async Task ImportAsync()
    {
        var path = await OpenFile(new FilePickerOpenOptions
        {
            Title = "Importuj hosty",
            FileTypeFilter = [new FilePickerFileType("Hosty Explorer3000") { Patterns = ["*.e3kbak", "*.json"] }, FilePickerFileTypes.All],
        });
        if (path == null) return;
        await ImportFileAsync(path, restore: false);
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
                    var r = await VaultDialogs.PasswordPrompt(this, "Zaszyfrowany plik",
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
                        });
                    if (r != PromptResult.Ok || import == null) return;
                }
            }
            else
            {
                import = await Busy(() => HostsImport.Read(path, null));
            }
        }
        catch (Exception ex)
        {
            await Info("Nie udało się odczytać pliku:\n" + ex.Message);
            return;
        }

        var conflicts = HostsBundle.KeyConflicts(import.Content, SshKeys.Folder);
        var (ok, policy, overwriteKeys) = await VaultDialogs.ImportPreview(this, import, import.Duplicates(Hosts.Database), conflicts,
            restore ? DuplicatePolicy.Replace : DuplicatePolicy.Skip, HostsVaultUi.SecretsPlace);
        if (!ok) return;
        IReadOnlyCollection<string> overwrite = overwriteKeys ? conflicts : Array.Empty<string>();
        var imp = import;
        try
        {
            var summary = await Busy(() => HostsVault.Apply(Hosts, Remote.Secrets, imp, policy, SshKeys.Folder, overwrite));
            App.Ops.Status($"Import hostów: dodane {summary.Merge.Added}, zastąpione {summary.Merge.Replaced}, pominięte {summary.Merge.Skipped}");
            var note = !Hosts.IsEncrypted && imp.SecretCount > summary.Secrets && !SecretToolStore.Available
                ? "\n\nBrak programu secret-tool - hasła nie zostały zapamiętane (sudo apt install libsecret-tools)." : "";
            await Info("Import zakończony.\n\n" + summary.Describe() + note);
        }
        catch (Exception ex)
        {
            await Info("Import się nie udał:\n" + ex.Message);
        }
        Refresh();
    }

    // ---------------------------------------------------------- kopie zapasowe

    async Task PickFolderAsync()
    {
        var picked = await ProcessHardening.AllowPortalAsync(() => StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder kopii zapasowych bazy hostów" }));
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        S.BackupFolder = path;
        App.Ops.Save();
        Refresh();
    }

    async Task SetBackupPasswordAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var password = await VaultDialogs.NewPassword(this, "Hasło kopii zapasowych",
            "Kopie zapasowe będą zaszyfrowane tym hasłem. Program zapamięta je w " + HostsVaultUi.SecretsPlace + ", żeby robić kopie bez pytania. " +
            "Zapisz je też w bezpiecznym miejscu poza tym komputerem: przy przywracaniu na nowym komputerze będzie potrzebne.", "Zapisz");
        if (password == null) return;
        try
        {
            await Busy(() => { Remote.Secrets!.Set(HostsVault.BackupSecretTarget, "", password); return 0; });
            App.Ops.Status("Hasło kopii zapasowych zapisane");
        }
        catch (Exception ex)
        {
            await Info("Nie udało się zapisać hasła kopii:\n" + ex.Message);
        }
        Refresh();
    }

    async Task BackupNowAsync()
    {
        if (string.IsNullOrEmpty(S.BackupFolder))
        {
            await PickFolderAsync();
            if (string.IsNullOrEmpty(S.BackupFolder)) return;
        }
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        try
        {
            var path = await Busy(() => HostsVaultUi.Backups!.RunNow());
            if (path == null) await Info("Baza hostów jest pusta - kopii nie zrobiono (pusta kopia wypchnęłaby starsze z folderu).");
            else App.Ops.Status("Kopia zapasowa bazy hostów: " + path);
        }
        catch (BackupPasswordMissingException)
        {
            if (await Ask("Nie ustawiono hasła kopii zapasowych. Ustawić je teraz?")) await SetBackupPasswordAsync();
        }
        catch (Exception ex)
        {
            await Info("Nie udało się zrobić kopii:\n" + ex.Message);
        }
        Refresh();
    }

    async Task RestoreSelectedAsync()
    {
        if ((_bList.SelectedItem as Control)?.Tag is not string path) return;
        await ImportFileAsync(path, restore: true);
    }

    void SyncFolder()
    {
        if (string.IsNullOrEmpty(S.BackupFolder))
        {
            _ = Info("Najpierw wybierz folder kopii.");
            return;
        }
        Directory.CreateDirectory(S.BackupFolder);
        App.Ops.AddToSync(S.BackupFolder);
    }

    void OpenFolder() => OpenPath(S.BackupFolder);
}
