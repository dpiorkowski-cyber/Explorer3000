using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    readonly ListBox _list = new() { Height = 250 };
    readonly TextBlock _empty;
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

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Klucze prywatne w {SshKeys.Folder}. Hasła do kluczy nie są zapisywane przez program; przy połączeniu możesz je zapamiętać w Menedżerze poświadczeń Windows."), secondary: true, size: 12));
        _list.Margin = new Thickness(0, 10, 0, 0);
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.MouseDoubleClick += (_, _) => { if (_pick && Selected != null) PickSelected(); };
        var listHost = new Grid();
        listHost.Children.Add(_list);
        _empty = Label(L.T("Brak kluczy. Utwórz nowy albo zaimportuj plik klucza."), secondary: true);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.IsHitTestVisible = false;
        listHost.Children.Add(_empty);
        body.Children.Add(listHost);

        var keyButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        keyButtons.Children.Add(Small(L.T("Nowy klucz…"), Generate));
        keyButtons.Children.Add(Small(L.T("Importuj…"), Import));
        keyButtons.Children.Add(Small(L.T("Kopiuj klucz publiczny"), CopyPublic, needKey: true));
        keyButtons.Children.Add(Small(L.T("Zapisz klucz publiczny…"), SavePublic, needKey: true));
        keyButtons.Children.Add(Small(L.T("Usuń…"), DeleteKey, needKey: true));
        keyButtons.Children.Add(Small(L.T("Otwórz folder"), OpenFolder));
        body.Children.Add(keyButtons);

        var serverTitle = Label(L.T("Serwer"), size: 13);
        serverTitle.FontWeight = FontWeights.SemiBold;
        serverTitle.Margin = new Thickness(0, 14, 0, 4);
        body.Children.Add(serverTitle);
        var serverRow = new WrapPanel();
        var install = Small(L.T("Zainstaluj na serwerach…"), () => _ = InstallAsync(), needKey: true);
        install.ToolTip = L.T("Wybór hostów (z szukaniem i grupami), instalacja po kolei, potem przełączenie udanych na logowanie tym kluczem");
        serverRow.Children.Add(install);
        if (!pick && ContextHost is { } host)
        {
            _toPassword = Small(L.T($"Przełącz „{host.DisplayName}” na hasło konta…"), SwitchToPassword);
            _toPassword.ToolTip = L.T("Np. gdy nie pamiętasz hasła do klucza: pliki SFTP hosta przestają używać klucza i logują się hasłem konta.");
            serverRow.Children.Add(_toPassword);
        }
        body.Children.Add(serverRow);
        body.Children.Add(Label(L.T("„Zainstaluj na serwerach” dopisuje klucz publiczny do ~/.ssh/authorized_keys (jak ssh-copy-id) na wybranych hostach, logując się obecnym sposobem. Tam też jest „Tylko przełącz zaznaczone na ten klucz” (bez instalacji)."),
            secondary: true, size: 12));

        if (pick) body.Children.Add(RemoteUi.Footer(L.T("Użyj tego klucza"), PickSelected));
        else
        {
            var close = new Button { Content = L.T("Zamknij"), IsCancel = true, IsDefault = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            body.Children.Add(close);
        }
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
        foreach (var b in _needKey) b.IsEnabled = Selected != null;
        if (_toPassword != null) _toPassword.IsEnabled = ContextKeyConnections().Count > 0;
    }

    Button? _toPassword;

    /// <summary>Pliki SFTP hosta logują się dalej hasłem konta zamiast kluczem (np. zapomniane hasło do klucza).</summary>
    async void SwitchToPassword()
    {
        if (ContextHost is not { } h || ContextKeyConnections() is not { Count: > 0 } conns) return;
        var c = conns[0];
        if (!Ask(L.T($"Host „{h.DisplayName}” (pliki SFTP) przestanie używać klucza {Path.GetFileName(c.KeyPath)} i będzie logować się hasłem konta {c.User}@{c.Host}.\n\n") +
                 L.T("Zapamiętane hasło do klucza zostanie usunięte z Menedżera poświadczeń. Sam plik klucza zostaje (terminal SSH dalej go używa).\n") +
                 L.T("O hasło konta program zapyta przy następnym połączeniu (serwer musi pozwalać na logowanie hasłem)."))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        SshKeySwitchResult? r = null;
        if (!HostActions.Save(db => r = SshKeyBatch.SwitchToPassword(db, h.Id)) || r == null) return;
        foreach (var x in r.Changed) Remote.Disconnect(x);
        foreach (var t in r.SecretTargets)
        {
            try { Remote.Secrets?.Delete(t); } catch { }
        }
        App.Ops.Status(L.T($"Host {h.DisplayName} loguje się teraz hasłem konta"));
        Reload(Selected?.Path);
    }

    void Reload(string? select = null)
    {
        try { _keys = SshKeys.List(); }
        catch (Exception ex)
        {
            _keys = new();
            Warn(L.T($"Nie udało się odczytać folderu .ssh:\n{ex.Message}"));
        }
        _list.Items.Clear();
        foreach (var k in _keys)
        {
            var name = new TextBlock { Text = k.Name, FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
            var info = new TextBlock
            {
                Text = $"{k.Type} · {(k.Encrypted ? L.T("z hasłem") : L.T("bez hasła"))}" + (k.Comment.Length > 0 ? $" · {k.Comment}" : "") +
                       (used.Count > 0 ? L.T($" · używa: {string.Join(", ", used)}") : ""),
                FontSize = 12,
            };
            info.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var fp = new TextBlock { Text = k.Fingerprint, FontSize = 11, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
            fp.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var item = new StackPanel { Tag = k, Margin = new Thickness(2, 3, 2, 3) };
            item.Children.Add(name);
            item.Children.Add(info);
            item.Children.Add(fp);
            _list.Items.Add(item);
            if (select != null && SamePath(select, k.Path)) _list.SelectedItem = item;
        }
        if (_list.SelectedItem == null && _list.Items.Count > 0) _list.SelectedIndex = 0;
        _empty.Visibility = _keys.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    void Warn(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    void Info(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Information);
    bool Ask(string text, MessageBoxImage icon = MessageBoxImage.Question) =>
        MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, icon, MessageBoxResult.No) == MessageBoxResult.Yes;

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
        try
        {
            var path = await SshKeys.GenerateAsync(name, comment, passphrase);
            Reload(path);
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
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
            Warn(problem);
            return;
        }
        var name = SshKeys.ImportName(source);
        bool overwrite = false;
        while (SshKeys.Conflict(source, name) is { } taken)
        {
            var answer = MessageBox.Show(this,
                L.T($"W folderze .ssh jest już klucz „{name}”.\n\nTak - zastąp go (zmieni plik {taken}, poprzedni klucz zostanie obok jako kopia „.przed-importem”)\n") +
                L.T("Nie - zapisz pod inną nazwą\nAnuluj - nic nie rób"), Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes)
            {
                overwrite = true;
                break;
            }
            var input = new InputDialog(L.T("Importuj klucz"), L.T("Nazwa pliku klucza w folderze .ssh:"), SshKeys.FreeName(name)) { Owner = this };
            if (input.ShowDialog() != true) return;
            name = input.Value.Trim();
            if (!SshKeys.IsValidName(name))
            {
                Warn(L.T("Nieprawidłowa nazwa pliku (bez ukośników i końcówek .pub, .przed-importem)."));
                name = SshKeys.ImportName(source);
            }
        }
        try
        {
            var path = SshKeys.Import(source, name, overwrite, out var previous);
            Reload(path);
            Info(L.T($"Zaimportowano klucz do {path}.\nDostęp do pliku ma tylko Twoje konto Windows (tego wymaga OpenSSH).")
                + (previous == null ? "" : "\n\n" + L.T($"Poprzedni klucz został jako {previous}.")));
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się zaimportować klucza:\n{ex.Message}"));
        }
    }

    void DeleteKey()
    {
        if (Selected is not { } k) return;
        var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
        var text = L.T($"Usunąć klucz prywatny „{k.Name}”?\n{k.Path}") + (k.HasPublicFile ? L.T($"\n(razem z {k.Name}.pub)") : "") +
                   L.T("\n\nPliki trafią do Kosza. Bez tego klucza nie zalogujesz się na serwery, które go używają.") +
                   (used.Count > 0 ? L.T($"\n\nUżywają go połączenia: {string.Join(", ", used)}.") : "");
        if (!Ask(text, MessageBoxImage.Warning)) return;
        var files = new List<string> { k.Path };
        if (File.Exists(k.Path + ".pub")) files.Add(k.Path + ".pub");
        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = NativeMethods.FO_DELETE,
            pFrom = string.Join("\0", files) + "\0\0",
            fFlags = (ushort)(NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT | NativeMethods.FOF_WANTNUKEWARNING),
        };
        int rc = NativeMethods.SHFileOperation(ref op);
        if (rc != 0 || File.Exists(k.Path)) Warn(L.T($"Nie udało się usunąć klucza (kod {rc})."));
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
            Warn(ex.Message);
        }
    }

    // ---------------------------------------------------------- klucz publiczny

    SshKeys.PublicKey? PublicKeyOf(SshKeyInfo k) => ReadPublicKey(this, k);

    /// <summary>Klucz publiczny klucza; pyta o hasło, gdy bez niego nie da się go odczytać. Null = anulowano / błąd.</summary>
    public static SshKeys.PublicKey? ReadPublicKey(Window owner, SshKeyInfo k)
    {
        string? pass = null;
        if (SshKeys.PublicKeyNeedsPassphrase(k.Path))
        {
            var dlg = new KeyPassphraseDialog(k.Name) { Owner = owner };
            if (dlg.ShowDialog() != true) return null;
            pass = dlg.Passphrase;
        }
        try
        {
            return SshKeys.ReadPublicKey(k.Path, pass);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, L.T($"Nie udało się odczytać klucza publicznego:\n{ex.Message}"), L.T("Klucze SSH"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    void CopyPublic()
    {
        if (Selected is not { } k || PublicKeyOf(k) is not { } pk) return;
        if (App.Ops.SetClipboardText(pk.Line)) App.Ops.Status(L.T($"Skopiowano klucz publiczny {k.Name} do schowka"));
        else Warn(L.T("Schowek jest zajęty przez inny program. Spróbuj jeszcze raz."));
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
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się zapisać pliku:\n{ex.Message}"));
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
    readonly TextBlock _error;

    public string KeyName => _name.Text.Trim();
    public string Comment => _comment.Text.Trim();
    public string? Passphrase => _pass.Password.Length == 0 ? null : _pass.Password;

    public SshKeyGenerateDialog() : base(L.T("Nowy klucz SSH"), 520)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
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
        _error = Label("", size: 12);
        _error.Foreground = Look.Error;
        _error.Visibility = Visibility.Collapsed;
        _error.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(_error);
        body.Children.Add(RemoteUi.Footer(L.T("Utwórz"), Ok));
        SetBody(body);
        Loaded += (_, _) => _name.Focus();
    }

    void Ok()
    {
        string? problem = !SshKeys.IsValidName(KeyName) ? L.T("Nieprawidłowa nazwa pliku (bez ukośników i końcówek .pub, .przed-importem).")
            : File.Exists(Path.Combine(SshKeys.Folder, KeyName)) || File.Exists(Path.Combine(SshKeys.Folder, KeyName + ".pub")) ? L.T("Taki plik już jest w folderze .ssh.")
            : _pass.Password != _pass2.Password ? L.T("Hasła się różnią.")
            : null;
        if (problem != null)
        {
            _error.Text = problem;
            _error.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }
}

/// <summary>Hasło do klucza potrzebne do odczytu klucza publicznego (nie jest zapamiętywane).</summary>
public sealed class KeyPassphraseDialog : DialogBase
{
    readonly PasswordBox _box = new() { Margin = new Thickness(0, 10, 0, 0) };

    public string Passphrase => _box.Password;

    public KeyPassphraseDialog(string keyName) : base(L.T("Hasło do klucza"), 460)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Klucz {keyName} jest chroniony hasłem i nie ma pliku .pub. Podaj hasło, żeby odczytać klucz publiczny.")));
        body.Children.Add(_box);
        body.Children.Add(RemoteUi.Footer("OK", () => DialogResult = true));
        SetBody(body);
        Loaded += (_, _) => _box.Focus();
    }
}
