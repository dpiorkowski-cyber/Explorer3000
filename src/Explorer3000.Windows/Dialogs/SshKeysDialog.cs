using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Klucze SSH: lista kluczy z %USERPROFILE%\.ssh, nowy klucz (ssh-keygen), import pliku, eksport klucza publicznego,
/// instalacja klucza na wielu hostach (authorized_keys przez SFTP, okno <see cref="SshKeyInstallDialog"/>) i przełączenie
/// hostów na klucz. Hasła do kluczy program tylko przekazuje dalej - nie zapisuje ich na dysku.
/// </summary>
public sealed class SshKeysDialog : DialogBase
{
    readonly ListBox _list = Pieces.Rows(416); // osiem kluczy naraz
    readonly ListMessage _empty = new(); // brak kluczy albo nieczytelny folder: w miejscu listy
    readonly List<Button> _needKey = new();
    readonly bool _pick;
    readonly string? _hostId;
    List<SshKeyInfo> _keys = new();

    /// <summary>Wybrany klucz (tryb wyboru z okna połączenia).</summary>
    public string? SelectedKeyPath { get; private set; }

    static List<RemoteConnection> Connections => App.Hosts.Connections.Where(c => c.Protocol == RemoteProtocol.Sftp).ToList();

    /// <summary>Host, z którego otwarto okno (menu hosta, okno hosta); null = brak albo już go nie ma.</summary>
    HostEntry? ContextHost => _hostId == null || App.Hosts.IsLocked ? null : App.Hosts.Database.Hosts.FirstOrDefault(h => h.Id == _hostId);

    /// <param name="hostId">Host zaznaczony na starcie w oknie instalacji (menu hosta, okno hosta).</param>
    /// <param name="pick">Otwarte z okna hosta / połączenia: przycisk „Użyj tego klucza” zwraca wybrany plik.</param>
    /// <param name="selectPath">Klucz zaznaczony na starcie (np. ten z okna połączenia).</param>
    public SshKeysDialog(string? hostId, bool pick, string? selectPath = null) : base(L.T("Klucze SSH"), 720)
    {
        _pick = pick;
        _hostId = hostId;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        Status.Clear(); // wynik i błąd czynności na kluczu

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Klucze z folderu {SshKeys.Folder}. Klucz na serwerze zastępuje hasło: program loguje się sam."), secondary: true, size: 12));
        _list.Margin = new Thickness(0, 10, 0, 0);
        _list.ItemContainerStyle = new Style(typeof(ListBoxItem), TryFindResource(typeof(ListBoxItem)) as Style) { Setters = { new Setter(PaddingProperty, new Thickness(12, 5, 12, 5)) } };
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.MouseDoubleClick += (_, _) => { if (_pick && Selected != null) PickSelected(); };
        var listHost = new Grid();
        listHost.Children.Add(_list);
        listHost.Children.Add(_empty);
        body.Children.Add(listHost);

        var keyButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var generate = Small(L.T("Nowy klucz…"), Generate);
        keyButtons.Children.Add(generate);
        keyButtons.Children.Add(Small(L.T("Importuj…"), Import));
        keyButtons.Children.Add(Small(L.T("Kopiuj klucz publiczny"), CopyPublic, needKey: true));
        keyButtons.Children.Add(Small(L.T("Usuń…"), DeleteKey, needKey: true));
        Button more = null!;
        more = Small(L.T("Więcej ▾"), () => OpenMore(more));
        keyButtons.Children.Add(more);
        body.Children.Add(keyButtons);
        void CheckKeygen()
        {
            bool found = SshKeys.FindSshKeygen() != null;
            Pieces.Enable(generate, found, L.T("Brakuje programu ssh-keygen. Jak go włączyć, pisze na dole okna."));
            if (!found)
                Status.Warn(L.T("Nowego klucza nie da się utworzyć, bo brakuje programu ssh-keygen. Włącz w Windows funkcję „Klient OpenSSH”: Ustawienia → System → Funkcje opcjonalne."),
                    (L.T("Spróbuj ponownie"), () =>
                    {
                        Status.Clear();
                        CheckKeygen();
                    }));
        }
        CheckKeygen();

        var install = Button(L.T("Wgraj klucz na serwery…"), () => _ = InstallAsync(), primary: !pick);
        install.ToolTip = L.T("Wybierzesz serwery, na które program ma logować się tym kluczem zamiast hasłem.");
        _needKey.Add(install);
        body.Children.Add(pick ? Buttons(install, Primary(L.T("Użyj tego klucza"), PickSelected), Cancel()) : Buttons(install, Cancel(L.T("Zamknij"))));
        SetBody(body);
        Reload(selectPath ?? ContextHost?.KeyPath);
    }

    Button Small(string text, Action action, bool needKey = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        b.Click += (_, _) => action();
        if (needKey) _needKey.Add(b);
        return b;
    }

    SshKeyInfo? Selected => (_list.SelectedItem as FrameworkElement)?.Tag as SshKeyInfo;

    /// <summary>Pliki SFTP hosta z okna, które logują się kluczem (dla „Przełącz na hasło konta”).</summary>
    List<RemoteConnection> ContextKeyConnections() => ContextHost is { } h
        ? HostEdit.FileMethods(h).Select(x => x.Connection).Where(c => c.Protocol == RemoteProtocol.Sftp && c.Auth == RemoteAuth.Key).ToList()
        : new();

    void UpdateButtons()
    {
        foreach (var b in _needKey) Pieces.Enable(b, Selected != null, L.T("Najpierw zaznacz klucz na liście."));
    }

    void OpenMore(Button anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Add(string text, Action run)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            cm.Items.Add(item);
            return item;
        }
        Pieces.Enable(Add(L.T("Zapisz klucz publiczny…"), SavePublic), Selected != null, L.T("Najpierw zaznacz klucz na liście."));
        Add(L.T("Otwórz folder"), OpenFolder);
        if (!_pick && ContextHost is { } host)
        {
            cm.Items.Add(new Separator());
            var name = host.DisplayName.Length > 30 ? host.DisplayName[..29] + "…" : host.DisplayName;
            Pieces.Enable(Add(L.T($"Przełącz „{name}” na hasło konta…"), SwitchToPassword), ContextKeyConnections().Count > 0,
                L.T("Pliki tego hosta nie logują się kluczem, więc nie ma czego przełączać."));
        }
        cm.IsOpen = true;
    }

    /// <summary>Pliki SFTP hosta logują się dalej hasłem konta zamiast kluczem (np. zapomniane hasło do klucza).</summary>
    async void SwitchToPassword()
    {
        if (ContextHost is not { } h || ContextKeyConnections() is not { Count: > 0 } conns) return;
        var c = conns[0];
        if (!Ask(L.T($"Host „{h.DisplayName}” (pliki SFTP) przestanie używać klucza {Path.GetFileName(c.KeyPath)} i będzie logować się hasłem konta {c.User}@{c.Host}.\n\n") +
                 L.T("Zapamiętane hasło do klucza zostanie usunięte z Menedżera poświadczeń. Sam plik klucza zostaje (terminal SSH dalej go używa).\n") +
                 L.T("O hasło konta program zapyta przy następnym połączeniu (serwer musi pozwalać na logowanie hasłem)."), L.T("Loguj hasłem"))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        SshKeySwitchResult? r = null;
        if (!HostActions.Save(db => r = SshKeyBatch.SwitchToPassword(db, h.Id)) || r == null) return;
        foreach (var x in r.Changed) Remote.Disconnect(x);
        foreach (var t in r.SecretTargets)
        {
            try { Remote.Secrets?.Delete(t); } catch { }
        }
        App.Ops.Status(L.T($"Host {h.DisplayName} loguje się teraz hasłem konta"));
        Status.Ok(L.T($"Host {h.DisplayName} loguje się teraz hasłem konta."));
        Reload(Selected?.Path);
    }

    void Reload(string? select = null)
    {
        string? problem = null;
        try { _keys = SshKeys.List(); }
        catch (Exception ex)
        {
            _keys = new();
            problem = SystemMessages.Explain(ex.Message);
        }
        _list.Items.Clear();
        foreach (var k in _keys)
        {
            // Odcisk stoi obok nazwy, nie pod nią: dwie linie na klucz zamiast trzech.
            var name = Pieces.Line(k.Name, 14, bold: true);
            var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
            var info = Pieces.Line($"{k.Type} · {(k.Encrypted ? L.T("z hasłem") : L.T("bez hasła"))}" + (k.Comment.Length > 0 ? $" · {k.Comment}" : "") +
                                   (used.Count > 0 ? L.T($" · używa: {string.Join(", ", used)}") : ""), 12, muted: true);
            var fp = Pieces.Line(k.Fingerprint, 11, muted: true);
            fp.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            fp.VerticalAlignment = VerticalAlignment.Center;
            fp.Margin = new Thickness(12, 0, 0, 0);
            var item = new Grid { Tag = k, Margin = new Thickness(2, 2, 2, 2) };
            item.ColumnDefinitions.Add(new ColumnDefinition());
            item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(350) }); // odcisk ma zawsze 50 znaków
            item.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            item.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(fp, 1);
            Grid.SetRow(info, 1);
            Grid.SetColumnSpan(info, 2);
            item.Children.Add(name);
            item.Children.Add(fp);
            item.Children.Add(info);
            _list.Items.Add(item);
            if (select != null && SamePath(select, k.Path)) _list.SelectedItem = item;
        }
        if (_list.SelectedItem == null && _list.Items.Count > 0) _list.SelectedIndex = 0;
        if (problem != null)
        {
            var again = new Button { Content = L.T("Spróbuj ponownie") };
            again.Click += (_, _) => Reload(select);
            var open = new Button { Content = L.T("Otwórz folder") };
            open.Click += (_, _) => OpenFolder();
            _empty.Show(L.T("Nie udało się odczytać folderu .ssh"), L.T("Sprawdź, czy masz prawo do tego folderu.") + "\n" + problem, again, open);
        }
        else if (_keys.Count == 0)
            _empty.Show(L.T("Brak kluczy"), L.T("Utwórz nowy („Nowy klucz…”) albo zaimportuj plik klucza („Importuj…”)."));
        else _empty.Hide();
        UpdateButtons();
    }

    static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    bool Ask(string text, string yes, string? no = null) => Pieces.Confirm(this, Title, text, yes, no);

    void PickSelected()
    {
        if (Selected is not { } k) return;
        SelectedKeyPath = k.Path;
        DialogResult = true;
    }

    // ---------------------------------------------------------- nowy, import, usuwanie

    void Generate()
    {
        var dlg = new SshKeyGenerateDialog { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _ = GenerateAsync(dlg.KeyName, dlg.Comment, dlg.Passphrase);
    }

    async Task GenerateAsync(string name, string comment, string? passphrase)
    {
        IsEnabled = false;
        Status.Info(L.T($"Tworzę klucz {name}…"));
        try
        {
            var path = await SshKeys.GenerateAsync(name, comment, passphrase);
            Reload(path);
            Status.Ok(L.T($"Utworzono klucz {name}. Żeby logować się nim na serwery, kliknij „Wgraj klucz na serwery…”."));
        }
        catch (Exception ex)
        {
            Status.Error(ex.Message, (L.T("Spróbuj ponownie"), () => _ = GenerateAsync(name, comment, passphrase)));
        }
        finally
        {
            IsEnabled = true;
        }
    }

    void Import()
    {
        var dlg = new OpenFileDialog { Title = L.T("Importuj klucz prywatny"), Filter = L.T("Wszystkie pliki|*.*") };
        if (dlg.ShowDialog(this) != true) return;
        var source = dlg.FileName;
        if (SshKeys.CheckPrivateKeyFile(source) is { } problem)
        {
            Status.Error(problem, (L.T("Wybierz inny plik…"), Import));
            return;
        }
        var name = SshKeys.ImportName(source);
        bool overwrite = false;
        while (SshKeys.Conflict(source, name) is { } taken)
        {
            var choice = ChoiceDialog.Ask(this, Title,
                L.T($"W folderze .ssh jest już klucz „{name}”.\nZastąpienie zmieni plik {taken}. Poprzedni klucz zostanie obok jako kopia „.przed-importem”."),
                L.T("Inna nazwa…"), L.T("Zastąp"), L.T("Anuluj"));
            if (choice is not (0 or 1)) return;
            if (choice == 1)
            {
                overwrite = true;
                break;
            }
            var input = new InputDialog(L.T("Importuj klucz"), L.T("Nazwa pliku klucza w folderze .ssh:"), SshKeys.FreeName(name), ok: L.T("Dalej"),
                check: text => NameRules.Any(text) ?? (SshKeys.IsValidName(text) ? null : L.T("Nazwa bez ukośników i bez końcówek .pub i .przed-importem."))) { Owner = this };
            if (input.ShowDialog() != true) return;
            name = input.Value.Trim();
        }
        try
        {
            var path = SshKeys.Import(source, name, overwrite, out var previous);
            Reload(path);
            MessageBox.Show(this, L.T($"Zaimportowano klucz do {path}.\nDostęp do pliku ma tylko Twoje konto Windows (tego wymaga OpenSSH).")
                + (previous == null ? "" : "\n\n" + L.T($"Poprzedni klucz został jako {previous}.")), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się zaimportować klucza. Sprawdź, czy w folderze .ssh można zapisywać. {SystemMessages.Explain(ex.Message)}"),
                (L.T("Spróbuj ponownie"), Import));
        }
    }

    void DeleteKey()
    {
        if (Selected is not { } k) return;
        var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
        var text = L.T($"Usunąć klucz prywatny „{k.Name}”?\n{k.Path}") + (k.HasPublicFile ? L.T($"\n(razem z {k.Name}.pub)") : "") +
                   L.T("\n\nPliki trafią do Kosza. Bez tego klucza nie zalogujesz się na serwery, które go używają.") +
                   (used.Count > 0 ? L.T($"\n\nUżywają go połączenia: {string.Join(", ", used)}.") : "");
        if (!Ask(text, L.T("Usuń"), L.T("Anuluj"))) return;
        var files = new List<string> { k.Path };
        if (File.Exists(k.Path + ".pub")) files.Add(k.Path + ".pub");
        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = NativeMethods.FO_DELETE,
            pFrom = string.Join("\0", files) + "\0\0",
            fFlags = (ushort)(NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT | NativeMethods.FOF_WANTNUKEWARNING),
        };
        int rc = NativeMethods.SHFileOperation(ref op);
        if (rc != 0 || File.Exists(k.Path))
            Status.Error(L.T($"Nie udało się usunąć klucza (kod {rc}). Możesz go usunąć ręcznie w folderze .ssh."), (L.T("Otwórz folder"), OpenFolder));
        Reload();
    }

    void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(SshKeys.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { SshKeys.Folder }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się otworzyć folderu. Otwórz go ręcznie: {SshKeys.Folder}. {SystemMessages.Explain(ex.Message)}"));
        }
    }

    // ---------------------------------------------------------- klucz publiczny

    SshKeys.PublicKey? PublicKeyOf(SshKeyInfo k) => ReadPublicKey(this, k);

    /// <summary>Klucz publiczny klucza; pyta o hasło, gdy bez niego nie da się go odczytać. Null = anulowano / błąd.</summary>
    public static SshKeys.PublicKey? ReadPublicKey(Window owner, SshKeyInfo k)
    {
        if (!SshKeys.PublicKeyNeedsPassphrase(k.Path))
        {
            while (true)
            {
                try { return SshKeys.ReadPublicKey(k.Path); }
                catch (Exception ex)
                {
                    if (!ChoiceDialog.Retry(owner, L.T("Klucze SSH"), L.T($"Nie udało się odczytać klucza publicznego {k.Name}. Sprawdź, czy plik klucza nie jest uszkodzony i czy możesz go czytać.") + "\n\n" + SystemMessages.Explain(ex.Message)))
                        return null;
                }
            }
        }
        // Złe hasło zostawia okno otwarte z komunikatem.
        var dlg = new KeyPassphraseDialog(k.Name, pass => SshKeys.ReadPublicKey(k.Path, pass)) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Key : null;
    }

    void CopyPublic()
    {
        if (Selected is not { } k || PublicKeyOf(k) is not { } pk) return;
        if (App.Ops.SetClipboardText(pk.Line))
        {
            App.Ops.Status(L.T($"Skopiowano klucz publiczny {k.Name} do schowka"));
            Status.Ok(L.T($"Skopiowano klucz publiczny {k.Name} do schowka."));
        }
        else Status.Warn(L.T("Schowek jest zajęty przez inny program. Spróbuj jeszcze raz."), (L.T("Spróbuj ponownie"), CopyPublic));
    }

    void SavePublic()
    {
        if (Selected is not { } k || PublicKeyOf(k) is not { } pk) return;
        var dlg = new SaveFileDialog { Title = L.T("Zapisz klucz publiczny"), FileName = k.Name + ".pub", Filter = L.T("Klucz publiczny (*.pub)|*.pub|Wszystkie pliki|*.*") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, pk.Line + "\n");
            App.Ops.Status(L.T($"Zapisano {dlg.FileName}"));
            Status.Ok(L.T($"Zapisano {dlg.FileName}"));
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się zapisać pliku. Wybierz folder, w którym możesz zapisywać. {SystemMessages.Explain(ex.Message)}"),
                (L.T("Spróbuj ponownie"), SavePublic));
        }
    }

    // ---------------------------------------------------------- serwer

    /// <summary>Okno wyboru hostów i instalacji; z okna hosta wraca wybór klucza, gdy edytowany host przełączono na klucz.</summary>
    async Task InstallAsync()
    {
        if (Selected is not { } k) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var editedHost = _pick ? _hostId : null;
        var dlg = new SshKeyInstallDialog(k, _hostId, editedHost) { Owner = this };
        dlg.ShowDialog();
        if (_pick && dlg.EditedHostSwitched)
        {
            PickSelected();
            return;
        }
        Reload(k.Path);
    }
}

/// <summary>Nowy klucz ed25519: nazwa pliku, komentarz i opcjonalne hasło (dwa razy).</summary>
public sealed class SshKeyGenerateDialog : DialogBase
{
    readonly TextBox _name = new();
    readonly TextBox _comment = new();
    readonly PasswordBox _pass = new();
    readonly PasswordBox _pass2 = new();
    readonly Button _create;

    public string KeyName => _name.Text.Trim();
    public string Comment => _comment.Text.Trim();
    public string? Passphrase => _pass.Password.Length == 0 ? null : _pass.Password;

    public SshKeyGenerateDialog() : base(L.T("Nowy klucz SSH"), 520)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Status.Clear();
        _name.Text = SshKeys.FreeName();
        _comment.Text = SshKeys.DefaultComment;
        var grid = RemoteUi.Form(out var row);
        row(L.T("Nazwa pliku"), _name, null);
        row(L.T("Komentarz"), _comment, null);
        row(L.T("Hasło (opcjonalne)"), _pass, null);
        row(L.T("Powtórz hasło"), _pass2, null);
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Klucz ed25519 w {SshKeys.Folder}, tworzony systemowym ssh-keygen."), secondary: true, size: 12));
        body.Children.Add(grid);
        body.Children.Add(Label(L.T("Hasło chroni klucz, gdyby ktoś skopiował plik. Program go nie zapisuje; przy połączeniu możesz je zapamiętać w Menedżerze poświadczeń."),
            secondary: true, size: 12));
        _create = Primary(L.T("Utwórz"), () => DialogResult = true);
        body.Children.Add(Buttons(_create, Cancel()));
        SetBody(body);
        // Powód stoi w oknie już w trakcie pisania, a przycisk jest szary.
        _name.TextChanged += (_, _) => Check();
        _pass.PasswordChanged += (_, _) => Check();
        _pass2.PasswordChanged += (_, _) => Check();
        Check();
        Loaded += (_, _) => _name.Focus();
    }

    void Check()
    {
        string? problem = !SshKeys.IsValidName(KeyName) ? L.T("Wpisz nazwę pliku bez ukośników i bez końcówek .pub i .przed-importem.")
            : File.Exists(Path.Combine(SshKeys.Folder, KeyName)) || File.Exists(Path.Combine(SshKeys.Folder, KeyName + ".pub")) ? L.T("Taki plik już jest w folderze .ssh. Wpisz inną nazwę.")
            : _pass.Password != _pass2.Password ? L.T("Hasła się różnią. Wpisz to samo hasło w obu polach.")
            : null;
        if (problem == null) Status.Clear();
        else Status.Warn(problem);
        Pieces.Enable(_create, problem == null, problem ?? "");
    }
}

/// <summary>Hasło do klucza potrzebne do odczytu klucza publicznego (nie jest zapamiętywane).</summary>
public sealed class KeyPassphraseDialog : DialogBase
{
    readonly PasswordBox _box = new() { Margin = new Thickness(0, 10, 0, 0) };

    /// <summary>Odczytany klucz publiczny, gdy okno zamknięto dobrym hasłem.</summary>
    public SshKeys.PublicKey? Key { get; private set; }

    public KeyPassphraseDialog(string keyName, Func<string, SshKeys.PublicKey> read) : base(L.T("Hasło do klucza"), 460)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        Status.Clear();
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Klucz {keyName} jest chroniony hasłem i nie ma pliku .pub. Podaj hasło, żeby odczytać klucz publiczny.")));
        body.Children.Add(_box);
        body.Children.Add(RemoteUi.Footer(L.T("Odczytaj klucz"), () =>
        {
            try
            {
                Key = read(_box.Password);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                Status.Error(SystemMessages.Explain(ex.Message) + " " + L.T("Wpisz hasło jeszcze raz."));
                _box.Password = "";
                _box.Focus();
            }
        }));
        SetBody(body);
        Loaded += (_, _) => _box.Focus();
    }
}
