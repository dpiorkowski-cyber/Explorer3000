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
    public static readonly IBrush Error = Look.Error;
    public static readonly IBrush Warning = Look.Warning;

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
    public static async Task<PromptResult> PasswordPrompt(Window? owner, string title, string text, string submit, Func<string, Task<string?>> check,
        string? hint = null, string? extra = null)
    {
        var w = new DialogWindow(title, 500);
        w.Body.Children.Add(Look.Text(text, 14));
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        var status = w.Status; // miejsce na błąd jest od początku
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
                status.Error(L.T("Wpisz hasło."));
                return;
            }
            busy = true;
            ok!.IsEnabled = box.IsEnabled = false;
            status.Info(L.T("Sprawdzam hasło…"));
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
            status.Error(err);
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
        ok = w.AddButton(submit, Submit, primary: true);
        w.AddButton(L.T("Anuluj"), () => { if (!busy) w.Close(false); });
        w.Closing += (_, e) => { if (busy) e.Cancel = true; };
        w.Opened += (_, _) => box.Focus();
        await ShowModal(w, owner);
        return result;
    }

    /// <summary>Nowe hasło dwa razy (opcjonalnie z obecnym i jego sprawdzeniem). Null = anulowano.</summary>
    public static async Task<string?> NewPassword(Window? owner, string title, string intro, string okText, Func<string, Task<string?>>? checkCurrent = null)
    {
        var w = new DialogWindow(title, 540) { StatusLines = 3 };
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
        var current = checkCurrent != null ? Row(L.T("Obecne hasło")) : null;
        var fresh = Row(L.T("Nowe hasło"));
        var repeat = Row(L.T("Powtórz"));
        w.Body.Children.Add(grid);
        var status = w.Status;
        string weak = "";
        void ShowWeak()
        {
            if (weak.Length > 0) status.Warn(weak);
            else status.Clear();
        }
        fresh.TextChanged += (_, _) =>
        {
            weak = HostsVault.PasswordWarning(fresh.Text ?? "") ?? "";
            ShowWeak();
        };
        repeat.TextChanged += (_, _) => ShowWeak();
        string? result = null;
        bool busy = false;
        Button? ok = null;
        void Fail(string text) => status.Error(text);
        async void Submit()
        {
            if (busy) return;
            if (current != null && string.IsNullOrEmpty(current.Text)) { Fail(L.T("Wpisz obecne hasło.")); return; }
            if (string.IsNullOrEmpty(fresh.Text)) { Fail(L.T("Wpisz nowe hasło.")); return; }
            if (fresh.Text != repeat.Text) { Fail(L.T("Hasła się różnią. Wpisz to samo hasło w obu polach.")); return; }
            if (current != null && checkCurrent != null)
            {
                busy = true;
                ok!.IsEnabled = false;
                status.Info(L.T("Sprawdzam obecne hasło…"));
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
        w.AddButton(L.T("Anuluj"), () => { if (!busy) w.Close(false); });
        w.Closing += (_, e) => { if (busy) e.Cancel = true; };
        w.Opened += (_, _) => (current ?? fresh).Focus();
        await ShowModal(w, owner);
        return result;
    }

    /// <summary>Podgląd importu: co jest w pliku, duplikaty i co z nimi zrobić, klucze o zajętych nazwach.</summary>
    public static async Task<(bool Ok, DuplicatePolicy Policy, bool OverwriteKeys)> ImportPreview(Window owner, HostsImport import,
        IReadOnlyList<HostEntry> duplicates, IReadOnlyList<string> keyConflicts, DuplicatePolicy defaultPolicy, string secretsGoTo)
    {
        var w = new DialogWindow(L.T("Import hostów"), 600);
        w.Body.Children.Add(Look.Text(import.Encrypted ? L.T($"{Path.GetFileName(import.SourcePath)} (zaszyfrowany)") : L.T($"{Path.GetFileName(import.SourcePath)} (lista hostów bez haseł)"), 14, bold: true));
        var created = import.Encrypted ? "\n" + L.T($"Zapisany: {import.Content.CreatedUtc.ToLocalTime():g}") : "";
        w.Body.Children.Add(Look.Text(L.T($"Hosty: {import.HostCount}\nZapamiętane hasła: {import.SecretCount}\nKlucze SSH: {import.KeyCount}{created}"), 13));
        if (import.SecretCount > 0) w.Body.Children.Add(Note(L.T($"Hasła trafią do: {secretsGoTo}.")));
        var skip = new RadioButton { Content = L.T("Pomiń (zostaw te w bazie)"), GroupName = "dup" };
        var replace = new RadioButton { Content = L.T("Zastąp importowanymi"), GroupName = "dup" };
        var both = new RadioButton { Content = L.T("Zachowaj oba (importowany z dopiskiem „(import)”)"), GroupName = "dup" };
        if (duplicates.Count > 0)
        {
            var names = string.Join(", ", duplicates.Take(8).Select(d => d.DisplayName)) + (duplicates.Count > 8 ? L.T($" i {duplicates.Count - 8} więcej") : "");
            w.Body.Children.Add(Look.Text(L.T($"Już w bazie ({duplicates.Count}): {names}"), 13, bold: true));
            w.Body.Children.Add(new StackPanel { Spacing = 2, Children = { skip, replace, both } });
            w.Body.Children.Add(Note(L.T("Hasła: przy „Zastąp” nadpisują zapamiętane, w pozostałych przypadkach zapamiętane zostają.")));
        }
        (defaultPolicy switch { DuplicatePolicy.Replace => replace, DuplicatePolicy.KeepBoth => both, _ => skip }).IsChecked = true;
        var overwrite = new CheckBox();
        if (keyConflicts.Count > 0)
        {
            overwrite.Content = L.T($"Nadpisz istniejące pliki kluczy ({keyConflicts.Count})");
            w.Body.Children.Add(overwrite);
            w.Body.Children.Add(Note(L.T($"Te pliki mają inną treść niż klucze z importu:\n{string.Join("\n", keyConflicts)}\nBez zaznaczenia klucze z importu zapiszą się obok pod nową nazwą (…-import), a hosty dostaną nową ścieżkę. Po zaznaczeniu poprzednie klucze zostaną obok jako „.przed-importem”."), Warning));
        }
        bool ok = false;
        w.AddButton(L.T("Importuj"), () => { ok = true; w.Close(true); }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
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
    readonly TextBlock _state = Steady.Line(Look.Text("", 15, bold: true));
    readonly TextBlock _hostCount = Steady.Line(Look.Text("", 12, muted: true));
    readonly TextBlock _secrets = Steady.Lines(Look.Text("", 12, muted: true), 2);
    readonly TextBlock _file = Steady.Line(Look.Text("", 12, muted: true));
    // Każdy stan bazy ma swój rząd przycisków, wszystkie w tym samym miejscu.
    readonly WrapPanel _plain = new(), _locked = new(), _unlocked = new();
    readonly Variants _pwButtons;
    readonly ComboBox _autoLock = Steady.Choice(new() { MinWidth = 140 });
    readonly CheckBox _exportAllKeys = new() { Content = L.T("Dołącz wszystkie klucze z folderu .ssh (nie tylko używane przez hosty)") };
    readonly CheckBox _bEnabled = new() { Content = L.T("Rób kopie automatycznie") };
    readonly CheckBox _bStartup = new() { Content = L.T("przy starcie programu"), Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bDaily = new() { Content = L.T("raz na dobę"), Margin = new Thickness(0, 0, 16, 0) };
    readonly CheckBox _bAllKeys = new() { Content = L.T("także klucze z .ssh, których hosty nie używają") };
    readonly TextBox _bFolder = new() { IsReadOnly = true, PlaceholderText = L.T("nie wybrano - kliknij „Wybierz…”") };
    readonly TextBox _bKeep = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _bPwState = Steady.Line(Look.Text("", 12, muted: true));
    readonly TextBlock _bLast = Steady.Line(Look.Text("", 12, muted: true));
    readonly ListBox _bList = Pieces.Rows(120);
    readonly TextBlock _bEmpty = Steady.Lines(Pieces.Empty(""), 2);
    readonly Button _bSync, _bOpen, _bRestore;
    readonly Action _onChanged;
    bool _loading;

    static readonly int[] LockChoices = [0, 5, 10, 15, 30, 60, 120, 240];
    static HostsStore Hosts => App.Hosts;
    static HostsVaultSettings S => App.Config.HostsVault;

    public HostsVaultWindow() : base(L.T("Baza hostów"), 720)
    {
        ShowInTaskbar = true;
        Status.Clear(); // „Pracuję…” w czasie szyfrowania i zapisu

        // --- stan i hasło główne
        Body.Children.Add(_state);
        Body.Children.Add(new StackPanel { Children = { _hostCount, _secrets, _file } });
        _plain.Children.Add(Small(L.T("Ustaw hasło główne…"), () => _ = SetMasterAsync(),
            L.T("Baza i hasła serwerów w pliku zaszyfrowanym AES-256 (klucz z hasła przez Argon2id)")));
        _locked.Children.Add(Small(L.T("Odblokuj…"), () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
        _locked.Children.Add(Small(L.T("Nie pamiętam hasła…"), () => _ = HostsVaultUi.ForgotPasswordAsync(this)));
        _unlocked.Children.Add(Small(L.T("Zablokuj teraz"), () => HostsVaultUi.LockNow(L.T("ręcznie"))));
        _unlocked.Children.Add(Small(L.T("Zmień hasło główne…"), () => _ = ChangeMasterAsync()));
        _unlocked.Children.Add(Small(L.T("Usuń hasło główne…"), () => _ = RemoveMasterAsync()));
        _pwButtons = new Variants(_plain, _locked, _unlocked);
        var folder = Small(L.T("Pokaż folder"), () => OpenPath(Path.GetDirectoryName(Hosts.CurrentPath)), L.T("Folder, w którym leży plik bazy hostów"));
        Body.Children.Add(new WrapPanel { Children = { folder, _pwButtons } });
        _autoLock.ItemsSource = LockChoices.Select(m => m == 0 ? L.T("nigdy") : m < 60 ? $"{m} min" : $"{m / 60} h").ToList();
        _autoLock.SelectionChanged += (_, _) =>
        {
            if (_loading || _autoLock.SelectedIndex < 0) return;
            S.AutoLockMinutes = LockChoices[_autoLock.SelectedIndex];
            App.Ops.Save();
        };
        var lockLabel = Look.Text(L.T("Blokuj po bezczynności:"), 13, muted: true);
        lockLabel.Margin = new Thickness(0, 0, 8, 0);
        Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { lockLabel, _autoLock } });
        Body.Children.Add(Look.Text(L.T("Zaszyfrowana baza blokuje się też przy blokadzie ekranu i przed uśpieniem. Przy blokadzie program zapomina klucz i rozłącza połączenia z serwerami, które wzięły hasło z bazy (trwające kopiowanie kończy się normalnie). Przy haśle głównym inne programy użytkownika nie mogą też czytać pamięci Explorer3000."), 12, muted: true));

        // --- zapisane hasła
        Body.Children.Add(Look.Text(L.T("Zapisane hasła"), 14, bold: true));
        Body.Children.Add(new WrapPanel
        {
            Children =
            {
                Small(L.T("Zapisane hasła…"), () => _ = new SavedPasswordsWindow().ShowDialog<bool>(this),
                    L.T("Lista haseł zapamiętanych przez program (bez samych haseł): hosty z licznikiem, wpisy bez hosta, zapominanie")),
            },
        });
        Body.Children.Add(Look.Text(L.T("Do którego hosta i sposobu połączenia należą zapamiętane hasła i gdzie leżą; tam też zapomnisz wiele naraz."), 12, muted: true));

        // --- eksport i import
        Body.Children.Add(Look.Text(L.T("Eksport i import"), 14, bold: true));
        var io = new WrapPanel();
        io.Children.Add(Small(L.T("Eksportuj listę hostów (JSON)…"), () => _ = ExportJsonAsync(), L.T("Adresy, użytkownicy i sposoby połączenia - bez haseł i kluczy")));
        io.Children.Add(Small(L.T("Eksportuj pełną kopię (.e3kbak)…"), () => _ = ExportFullAsync(), L.T("Hosty, zapamiętane hasła i klucze SSH, zaszyfrowane hasłem eksportu")));
        io.Children.Add(Small(L.T("Importuj…"), () => _ = ImportAsync(), L.T("Plik .json albo .e3kbak z Explorer3000")));
        Body.Children.Add(io);
        Body.Children.Add(_exportAllKeys);
        Body.Children.Add(Look.Text(L.T("Pełna kopia jest zaszyfrowana osobnym hasłem (może być inne niż hasło główne) - bez niego nikt jej nie odczyta, łącznie z listą hostów. Przenosi bazę na inny komputer, także między Linuksem i Windows."), 12, muted: true));

        // --- kopie zapasowe
        Body.Children.Add(Look.Text(L.T("Na kilku komputerach"), 14, bold: true));
        Body.Children.Add(new WrapPanel { Children = { Small(L.T("Wspólne ustawienia…"), () => _ = new SharedSettingsWindow().ShowDialog<bool>(this), L.T("Hosty, ulubione, motywy, skróty i wyszukiwania przez zaszyfrowany plik w wybranym folderze")) } });

        Body.Children.Add(Look.Text(L.T("Kopie zapasowe"), 14, bold: true));
        foreach (var c in new[] { _bEnabled, _bStartup, _bDaily, _bAllKeys })
            c.IsCheckedChanged += (_, _) => SaveBackupSettings();
        Body.Children.Add(_bEnabled);
        Body.Children.Add(new WrapPanel { Children = { _bStartup, _bDaily, _bAllKeys } });
        var pick = Look.Button(L.T("Wybierz…"), () => _ = PickFolderAsync());
        pick.Margin = new Thickness(6, 0, 0, 0);
        var folderRow = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        folderRow.Children.Add(pick);
        folderRow.Children.Add(_bFolder);
        var folderLabel = Look.Text(L.T("Folder kopii"), 13, muted: true);
        Body.Children.Add(folderLabel);
        Body.Children.Add(folderRow);
        _bKeep.LostFocus += (_, _) => SaveBackupSettings();
        ToolTip.SetTip(_bKeep, L.T("Liczba od 1 do 1000; starsze kopie program usuwa"));
        var keepLabel = Look.Text(L.T("Zostaw najnowszych:"), 13, muted: true);
        keepLabel.Margin = new Thickness(0, 0, 8, 0);
        Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { keepLabel, _bKeep } });
        var setPassword = Small(L.T("Ustaw hasło kopii…"), () => _ = SetBackupPasswordAsync());
        setPassword.Margin = new Thickness(10, 0, 0, 0);
        setPassword.VerticalAlignment = VerticalAlignment.Center;
        _bPwState.VerticalAlignment = VerticalAlignment.Center;
        var pwRow = new DockPanel();
        DockPanel.SetDock(setPassword, Dock.Right);
        pwRow.Children.Add(setPassword);
        pwRow.Children.Add(_bPwState);
        Body.Children.Add(pwRow);
        var bButtons = new WrapPanel();
        bButtons.Children.Add(Small(L.T("Zrób kopię teraz"), () => _ = BackupNowAsync()));
        _bSync = Small(L.T("Synchronizuj folder kopii…"), SyncFolder, L.T("Otwiera konfigurator synchronizacji z folderem kopii jako źródłem (np. na NAS albo do chmury)"));
        _bOpen = Small(L.T("Otwórz folder"), OpenFolder);
        bButtons.Children.Add(_bSync);
        bButtons.Children.Add(_bOpen);
        Body.Children.Add(bButtons);
        Body.Children.Add(_bLast);
        _bList.DoubleTapped += (_, _) => _ = RestoreSelectedAsync();
        _bList.SelectionChanged += (_, _) => UpdateRestore();
        _bEmpty.VerticalAlignment = VerticalAlignment.Center;
        _bEmpty.IsHitTestVisible = false;
        Body.Children.Add(new Grid { Children = { _bList, _bEmpty } });
        _bRestore = Small(L.T("Przywróć zaznaczoną…"), () => _ = RestoreSelectedAsync());
        Body.Children.Add(new WrapPanel { Children = { _bRestore } });
        Body.Children.Add(Look.Text(L.T("Kopia (.e3kbak) zawiera hosty, hasła i klucze SSH, zaszyfrowane hasłem kopii. Hasło kopii program pamięta w magazynie haseł (w pęku kluczy systemu albo, przy haśle głównym, w bazie hostów). Zapisz je też w bezpiecznym miejscu: bez niego kopii nie da się odczytać."), 12, muted: true));

        AddButton(L.T("Zamknij"), () => Close(true), primary: true);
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
            _state.Text = !Hosts.IsEncrypted ? L.T("Baza bez hasła głównego")
                : Hosts.IsLocked ? L.T("Baza zaszyfrowana hasłem głównym - zablokowana") : L.T("Baza zaszyfrowana hasłem głównym - odblokowana");
            _hostCount.Text = Hosts.IsLocked ? L.T("Hosty: niewidoczne do odblokowania") : L.T($"Hosty: {Hosts.Database.Hosts.Count}");
            _secrets.Text = Hosts.IsEncrypted
                ? (Hosts.IsLocked ? L.T("Hasła serwerów: w zaszyfrowanej bazie") : L.T($"Hasła serwerów w zaszyfrowanej bazie: {Hosts.SecretCount}"))
                : L.T("Hasła serwerów: w pęku kluczy systemu (hasło główne przeniesie je do zaszyfrowanej bazy)");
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
            ToolTip.SetTip(_bFolder, string.IsNullOrEmpty(S.BackupFolder) ? null : S.BackupFolder);
            _bKeep.Text = S.BackupKeep.ToString();
            _bLast.Text = S.LastBackupUtc is { } last ? L.T($"Ostatnia automatyczna kopia: {last.ToLocalTime():g}") : L.T("Automatycznej kopii jeszcze nie było.");
            bool chosen = !string.IsNullOrEmpty(S.BackupFolder);
            string noFolder = L.T("Najpierw wybierz folder kopii przyciskiem „Wybierz…”.");
            Pieces.Enable(_bSync, chosen, noFolder);
            Pieces.Enable(_bOpen, chosen && Directory.Exists(S.BackupFolder), chosen ? L.T("Tego folderu jeszcze nie ma: powstanie przy pierwszej kopii.") : noFolder);
            var items = new List<Control>();
            if (chosen)
            {
                foreach (var f in HostsBundle.ListBackups(S.BackupFolder!))
                {
                    var fi = new FileInfo(f);
                    var row = Look.Text($"{fi.LastWriteTime:g}    {fi.Name}    {Math.Max(1, fi.Length / 1024)} KB", 13);
                    row.TextWrapping = TextWrapping.NoWrap;
                    row.TextTrimming = TextTrimming.CharacterEllipsis;
                    items.Add(new ListBoxItem { Content = row, Tag = f });
                }
            }
            _bList.ItemsSource = items;
            _bEmpty.Text = items.Count > 0 ? "" : chosen ? L.T("Brak kopii w folderze. Pierwszą zrobi przycisk „Zrób kopię teraz”.") : L.T("Nie wybrano folderu kopii.");
            UpdateRestore();
        }
        finally
        {
            _loading = false;
        }
        _ = RefreshBackupPasswordAsync();
    }

    void UpdateRestore() => Pieces.Enable(_bRestore, (_bList.SelectedItem as Control)?.Tag is string,
        L.T("Najpierw zaznacz kopię na liście."));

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
    async Task<T> Busy<T>(Func<T> work, string? what = null)
    {
        Body.IsEnabled = false;
        Cursor = new Cursor(StandardCursorType.Wait);
        Status.Info(what ?? L.T("Pracuję, to potrwa chwilę…"));
        try { return await Task.Run(work); }
        finally
        {
            Status.Clear();
            Cursor = null;
            Body.IsEnabled = true;
        }
    }

    /// <summary>Coś się nie udało: co się stało, co zrobić i przycisk, który robi to jeszcze raz.</summary>
    /// <summary>
    /// Co się nie udało i co zrobić; true = jeszcze raz. Baza, która zablokowała się w trakcie (ekran, bezczynność),
    /// to nie wina pliku ani dysku, dlatego ponowna próba zaczyna się od hasła głównego.
    /// </summary>
    async Task<bool> Failed(string what, Exception ex)
    {
        bool locked = Hosts.IsLocked;
        var again = await Dialogs.Retry(this, L.T("Baza hostów"), locked
            ? L.T("Baza hostów zablokowała się, zanim program skończył. Kliknij „Spróbuj ponownie” i podaj hasło główne.")
            : what + "\n\n" + SystemMessages.Explain(ex.Message));
        return again && (!locked || await HostsVaultUi.EnsureUnlockedAsync(this));
    }

    /// <summary>Brak secret-tool: polecenie instalacji do skopiowania.</summary>
    async Task MissingSecretTool(string text)
    {
        var hint = SystemPackages.Hint(SystemPackages.SecretTool);
        if (await Dialogs.Confirm(this, L.T("Baza hostów"), text, L.T("Kopiuj polecenie"), L.T("Zamknij"), hint))
            await Pieces.CopyAsync(this, hint);
    }

    Task Info(string text) => Dialogs.Info(this, L.T("Baza hostów"), text);
    Task<bool> Ask(string text, string yes, string? no = null) =>
        Dialogs.Confirm(this, L.T("Baza hostów"), text, yes, no);

    static void OpenPath(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        try { Desktop.Open(dir); } catch { }
    }

    Task<IStorageFile?> SaveFile(FilePickerSaveOptions o) => StorageProvider.SaveAsync(o);

    async Task<string?> OpenFile(FilePickerOpenOptions o) =>
        (await StorageProvider.OpenAsync(o)).FirstOrDefault()?.TryGetLocalPath();

    // ---------------------------------------------------------- hasło główne

    async Task SetMasterAsync()
    {
        var password = await VaultDialogs.NewPassword(this, L.T("Hasło główne"),
            L.T("Baza hostów i zapamiętane hasła serwerów będą w pliku zaszyfrowanym tym hasłem (AES-256, klucz przez Argon2id). Hasła przejdą z pęku kluczy systemu do zaszyfrowanej bazy - inne programy nie wyciągną ich stamtąd.\n\nProgram zapyta o hasło główne przy pierwszym użyciu hostów po starcie. Tego hasła nie da się odzyskać ani zresetować: bez niego baza przepada. Włącz kopie zapasowe (mają osobne hasło) albo zapisz hasło w menedżerze haseł."),
            L.T("Ustaw hasło"));
        if (password == null) return;
        var targets = HostsVault.KnownTargets(Hosts.Database, Remote.Connections?.Invoke(), App.Config.SharedFolders);
        try
        {
            int moved = await Busy(() => HostsVaultUi.Vault!.EnablePassword(password, targets));
            App.Ops.Status(L.T("Baza hostów zaszyfrowana hasłem głównym"));
            await Info(L.T("Hasło główne ustawione. Baza hostów jest teraz w pliku zaszyfrowanym (hosts.e3k).") +
                       (moved > 0 ? "\n\n" + L.T($"Przeniesiono z pęku kluczy do zaszyfrowanej bazy: {moved} {L.Pl(moved, "hasło", "hasła", "haseł")}.") : ""));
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
        var password = await VaultDialogs.NewPassword(this, L.T("Zmiana hasła głównego"),
            L.T("Podaj obecne hasło główne i nowe hasło. Zapamiętane hasła serwerów zostaną przeszyfrowane nowym kluczem."), L.T("Zmień hasło"),
            async current => await Task.Run(() => Hosts.CheckPassword(current)) ? null : L.T("Złe obecne hasło."));
        if (password == null) return;
        try
        {
            await Busy(() => { Hosts.SetPassword(password); return 0; });
            await Info(L.T("Hasło główne zmienione.\n\nUwaga: starsze kopie zapasowe mają własne hasło (hasło kopii) - ta zmiana ich nie dotyczy."));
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
        var r = await VaultDialogs.PasswordPrompt(this, L.T("Usuń hasło główne"),
            L.T("Baza hostów przestanie być zaszyfrowana (plik hosts.json), a zapamiętane hasła serwerów wrócą do pęku kluczy systemu. Podaj obecne hasło główne."), L.T("Usuń hasło"),
            async pw => await Task.Run(() => Hosts.CheckPassword(pw)) ? null : L.T("Złe hasło. Spróbuj jeszcze raz."));
        if (r != PromptResult.Ok) return;
        try
        {
            var result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: false));
            if (!result.Removed)
            {
                var why = SecretToolStore.Available ? "" : "\n\n" + L.T($"Brak programu secret-tool ({SystemPackages.Hint(SystemPackages.SecretTool)}).");
                if (!await Ask(L.T($"Nie udało się zapisać {result.Failed.Count} haseł w pęku kluczy systemu:\n{string.Join("\n", result.Failed.Take(10))}{why}\n\nUsunąć hasło główne mimo to? Te hasła przepadną - program zapyta o nie przy następnym połączeniu."), L.T("Usuń mimo to"), L.T("Anuluj"))) return;
                result = await Busy(() => HostsVaultUi.Vault!.DisablePassword(dropUnmovable: true));
            }
            App.Ops.Status(L.T("Baza hostów bez hasła głównego"));
            await Info(L.T("Hasło główne usunięte. Baza hostów nie jest już zaszyfrowana (plik hosts.json), a haseł w niej nie ma.") +
                       (result.Moved > 0 ? "\n\n" + L.T($"Przeniesiono do pęku kluczy systemu: {result.Moved} {L.Pl(result.Moved, "hasło", "hasła", "haseł")}.") : ""));
        }
        catch (Exception ex)
        {
            Refresh();
            if (await Failed(L.T("Nie udało się usunąć hasła głównego. Sprawdź, czy pęk kluczy jest odblokowany, i spróbuj jeszcze raz."), ex)) await RemoveMasterAsync();
        }
        Refresh();
    }

    // ---------------------------------------------------------- eksport i import

    async Task ExportJsonAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var file = await SaveFile(new FilePickerSaveOptions { Title = L.T("Eksportuj listę hostów"), SuggestedFileName = "explorer3000-hosty.json", DefaultExtension = "json" });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            var db = Hosts.Snapshot(); // baza mogła się zablokować, gdy było otwarte okno wyboru pliku
            SafeFile.Write(path, HostsBundle.ExportHostsJson(db));
            App.Ops.Status(L.T($"Zapisano listę hostów ({db.Hosts.Count}) bez haseł: {path}"));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się zapisać listy hostów. Wybierz folder, w którym możesz zapisywać."), ex)) await ExportJsonAsync();
        }
    }

    async Task ExportFullAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var password = await VaultDialogs.NewPassword(this, L.T("Hasło eksportu"),
            L.T("Plik będzie zaszyfrowany tym hasłem (może być inne niż hasło główne). To kopia całego programu: hosty, zapamiętane hasła, klucze SSH i ustawienia (obszary robocze, synchronizacja, udostępnione foldery). Bez tego hasła pliku nie da się odczytać - także Tobie."), L.T("Dalej"));
        if (password == null) return;
        var file = await SaveFile(new FilePickerSaveOptions
        {
            Title = L.T("Eksportuj pełną kopię"),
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
                SafeFile.Write(path, HostsBundle.Encrypt(c, password));
                return c;
            });
            await Info(L.T($"Zapisano: {path}\n\nHosty: {content.Hosts?.Hosts.Count ?? 0}\nHasła: {content.Secrets.Count}\nKlucze SSH: {content.Keys.Count}") + (content.Config != null ? "\n" + L.T("Ustawienia programu: tak") : "")
                + (content.Unreadable.Count > 0 ? "\n\n" + L.T($"Kopia jest niepełna - nie udało się odczytać: {string.Join(", ", content.Unreadable)}") + "\n" + L.T("Odblokuj pęk kluczy systemu i zrób eksport jeszcze raz.") : ""));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się zapisać kopii. Wybierz folder, w którym możesz zapisywać i w którym jest wolne miejsce."), ex)) await ExportFullAsync();
        }
    }

    async Task ImportAsync()
    {
        var path = await OpenFile(new FilePickerOpenOptions
        {
            Title = L.T("Importuj hosty"),
            FileTypeFilter = [new FilePickerFileType(L.T("Hosty Explorer3000")) { Patterns = ["*.e3kbak", "*.json"] }, FilePickerFileTypes.All],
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
                    var r = await VaultDialogs.PasswordPrompt(this, L.T("Zaszyfrowany plik"),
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
            if (await Dialogs.Confirm(this, L.T("Baza hostów"),
                    L.T($"Nie udało się odczytać pliku {Path.GetFileName(path)}. To musi być plik .json albo .e3kbak zapisany w Explorer3000.") + "\n\n" + SystemMessages.Explain(ex.Message),
                    L.T("Wybierz inny plik…"), L.T("Zamknij")))
                await ImportAsync();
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
            App.Ops.Status(L.T($"Import hostów: dodane {summary.Merge.Added}, zastąpione {summary.Merge.Replaced}, pominięte {summary.Merge.Skipped}"));
            var done = L.T("Import zakończony.") + "\n\n" + summary.Describe();
            if (!Hosts.IsEncrypted && imp.SecretCount > summary.Secrets && !SecretToolStore.Available)
                await MissingSecretTool(done + "\n\n" + L.T("Hasła nie zostały zapamiętane, bo brakuje programu secret-tool. Zainstaluj go poleceniem niżej i zaimportuj plik jeszcze raz."));
            else await Info(done);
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
            await Info(L.T("Nie udało się odczytać ustawień programu z tej kopii. Hosty są już zaimportowane, ustawienia programu zostają bez zmian.") + "\n\n" + SystemMessages.Explain(ex.Message));
            return;
        }
        var commands = HostsVault.CommandPreview(cfg);
        if (!await Dialogs.Confirm(this, L.T("Ustawienia programu"),
                L.T($"Kopia zawiera też ustawienia programu: obszary robocze ({cfg.Workspaces.Count}), zadania synchronizacji ({cfg.SyncJobs.Count}), udostępnione foldery ({cfg.SharedFolders.Count}) i pozostałe ustawienia.\n\nPrzywrócić je? Obecne ustawienia zostaną zastąpione (kopia zostaje obok jako config.json.przed-przywroceniem), a program uruchomi się ponownie.")
                    + (commands.Length == 0 ? "" : "\n\n" + L.T("Przywrócone ustawienia będą uruchamiać poniższe programy. Przywracaj tylko kopie z zaufanego źródła.")),
                L.T("Przywróć i uruchom ponownie"), L.T("Nie przywracaj"), commands))
            return;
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

    async Task PickFolderAsync()
    {
        if (await FolderPickerWindow.PickAsync(this, L.T("Folder kopii zapasowych bazy hostów"), S.BackupFolder) is not { } path) return;
        S.BackupFolder = path;
        App.Ops.Save();
        Refresh();
    }

    async Task SetBackupPasswordAsync()
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var password = await VaultDialogs.NewPassword(this, L.T("Hasło kopii zapasowych"),
            L.T($"Kopie zapasowe będą zaszyfrowane tym hasłem. Program zapamięta je w {HostsVaultUi.SecretsPlace}, żeby robić kopie bez pytania. Zapisz je też w bezpiecznym miejscu poza tym komputerem: przy przywracaniu na nowym komputerze będzie potrzebne."), L.T("Zapisz"));
        if (password == null) return;
        try
        {
            await Busy(() => { Remote.Secrets!.Set(HostsVault.BackupSecretTarget, "", password); return 0; });
            App.Ops.Status(L.T("Hasło kopii zapasowych zapisane"));
        }
        catch (Exception ex)
        {
            if (await Failed(L.T("Nie udało się zapisać hasła kopii. Sprawdź, czy pęk kluczy systemu jest odblokowany."), ex)) await SetBackupPasswordAsync();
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
            if (path == null) await Info(L.T("Baza hostów jest pusta - kopii nie zrobiono (pusta kopia wypchnęłaby starsze z folderu). Dodaj host w sekcji „Hosty” na pasku bocznym i zrób kopię jeszcze raz."));
            else App.Ops.Status(L.T($"Kopia zapasowa bazy hostów: {path}"));
        }
        catch (BackupPasswordMissingException)
        {
            if (await Ask(L.T("Nie ustawiono hasła kopii zapasowych. Ustawić je teraz?"), L.T("Ustaw hasło kopii"))) await SetBackupPasswordAsync();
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
        if ((_bList.SelectedItem as Control)?.Tag is not string path) return;
        await ImportFileAsync(path, restore: true);
    }

    void SyncFolder()
    {
        if (string.IsNullOrEmpty(S.BackupFolder)) return;
        try { Directory.CreateDirectory(S.BackupFolder); }
        catch (Exception ex)
        {
            Status.Error(SystemMessages.Explain(ex.Message), (L.T("Wybierz inny folder…"), () => _ = PickFolderAsync()));
            return;
        }
        App.Ops.AddToSync(S.BackupFolder);
    }

    void OpenFolder() => OpenPath(S.BackupFolder);
}
