using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Klucze SSH: lista kluczy z %USERPROFILE%\.ssh, nowy klucz (ssh-keygen), import pliku, eksport klucza publicznego,
/// instalacja klucza na serwerze (authorized_keys przez SFTP) i przypisanie klucza do połączenia.
/// Hasła do kluczy program tylko przekazuje dalej - nie zapisuje ich na dysku.
/// </summary>
public sealed class SshKeysDialog : DialogBase
{
    readonly ListBox _list = new() { Height = 250 };
    readonly ComboBox _connections = new() { MinWidth = 220 };
    readonly TextBlock _empty;
    readonly List<Button> _needKey = new();
    readonly List<Button> _needConnection = new();
    readonly bool _pick;
    List<SshKeyInfo> _keys = new();

    /// <summary>Wybrany klucz (tryb wyboru z okna połączenia).</summary>
    public string? SelectedKeyPath { get; private set; }

    static List<RemoteConnection> Connections => App.Hosts.Connections.Where(c => c.Protocol == RemoteProtocol.Sftp).ToList();

    /// <param name="connection">Połączenie wybrane na starcie (instalacja klucza, „Użyj dla połączenia”).</param>
    /// <param name="pick">Otwarte z okna połączenia: przycisk „Użyj tego klucza” zwraca wybrany plik.</param>
    /// <param name="selectPath">Klucz zaznaczony na starcie (np. ten z okna połączenia).</param>
    public SshKeysDialog(RemoteConnection? connection, bool pick, string? selectPath = null) : base("Klucze SSH", 720)
    {
        _pick = pick;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label($"Klucze prywatne w {SshKeys.Folder}. Hasła do kluczy nie są zapisywane przez program; " +
                                "przy połączeniu możesz je zapamiętać w Menedżerze poświadczeń Windows.", secondary: true, size: 12));
        _list.Margin = new Thickness(0, 10, 0, 0);
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.MouseDoubleClick += (_, _) => { if (_pick && Selected != null) PickSelected(); };
        var listHost = new Grid();
        listHost.Children.Add(_list);
        _empty = Label("Brak kluczy. Utwórz nowy albo zaimportuj plik klucza.", secondary: true);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.IsHitTestVisible = false;
        listHost.Children.Add(_empty);
        body.Children.Add(listHost);

        var keyButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        keyButtons.Children.Add(Small("Nowy klucz…", Generate));
        keyButtons.Children.Add(Small("Importuj…", Import));
        keyButtons.Children.Add(Small("Kopiuj klucz publiczny", CopyPublic, needKey: true));
        keyButtons.Children.Add(Small("Zapisz klucz publiczny…", SavePublic, needKey: true));
        keyButtons.Children.Add(Small("Usuń…", DeleteKey, needKey: true));
        keyButtons.Children.Add(Small("Otwórz folder", OpenFolder));
        body.Children.Add(keyButtons);

        var serverTitle = Label("Serwer", size: 13);
        serverTitle.FontWeight = FontWeights.SemiBold;
        serverTitle.Margin = new Thickness(0, 14, 0, 4);
        body.Children.Add(serverTitle);
        var serverRow = new WrapPanel();
        var connLabel = Label("Połączenie:", secondary: true, size: 13);
        connLabel.VerticalAlignment = VerticalAlignment.Center;
        connLabel.Margin = new Thickness(0, 0, 8, 6);
        serverRow.Children.Add(connLabel);
        _connections.Margin = new Thickness(0, 0, 8, 6);
        foreach (var c in Connections) _connections.Items.Add(new ComboBoxItem { Content = c.DisplayName, Tag = c });
        _connections.SelectedIndex = Math.Max(0, Connections.FindIndex(c => c.Id == connection?.Id));
        _connections.SelectionChanged += (_, _) => UpdateButtons();
        serverRow.Children.Add(_connections);
        serverRow.Children.Add(Small("Zainstaluj na serwerze…", () => _ = InstallAsync(), needKey: true, needConnection: true));
        if (!pick) serverRow.Children.Add(Small("Użyj dla połączenia", UseForConnection, needKey: true, needConnection: true));
        if (!pick)
        {
            _toPassword = Small("Przełącz na hasło konta…", SwitchToPassword);
            _toPassword.ToolTip = "Np. gdy nie pamiętasz hasła do klucza: połączenie przestaje używać klucza i loguje się hasłem konta.";
            serverRow.Children.Add(_toPassword);
        }
        body.Children.Add(serverRow);
        body.Children.Add(Label("„Zainstaluj na serwerze” dopisuje klucz publiczny do ~/.ssh/authorized_keys (jak ssh-copy-id), logując się obecnym sposobem połączenia.",
            secondary: true, size: 12));

        if (pick) body.Children.Add(RemoteUi.Footer("Użyj tego klucza", PickSelected));
        else
        {
            var close = new Button { Content = "Zamknij", IsCancel = true, IsDefault = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            body.Children.Add(close);
        }
        SetBody(body);
        Reload(selectPath ?? connection?.KeyPath);
    }

    Button Small(string text, Action action, bool needKey = false, bool needConnection = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        b.Click += (_, _) => action();
        if (needKey) _needKey.Add(b);
        if (needConnection) _needConnection.Add(b);
        return b;
    }

    SshKeyInfo? Selected => (_list.SelectedItem as FrameworkElement)?.Tag as SshKeyInfo;
    RemoteConnection? SelectedConnection => (_connections.SelectedItem as ComboBoxItem)?.Tag as RemoteConnection;

    void UpdateButtons()
    {
        foreach (var b in _needKey) b.IsEnabled = Selected != null;
        foreach (var b in _needConnection) b.IsEnabled = Selected != null && SelectedConnection != null;
        if (_toPassword != null) _toPassword.IsEnabled = SelectedConnection?.Auth == RemoteAuth.Key;
    }

    Button? _toPassword;

    /// <summary>Połączenie loguje się dalej hasłem konta zamiast kluczem (np. zapomniane hasło do klucza).</summary>
    void SwitchToPassword()
    {
        if (SelectedConnection is not { Auth: RemoteAuth.Key } c) return;
        if (!Ask($"Połączenie „{c.DisplayName}” przestanie używać klucza {Path.GetFileName(c.KeyPath)} i będzie logować się hasłem konta {c.User}@{c.Host}.\n\n" +
                 "Zapamiętane hasło do klucza zostanie usunięte z Menedżera poświadczeń. Sam plik klucza zostaje.\n" +
                 "O hasło konta program zapyta przy następnym połączeniu (serwer musi pozwalać na logowanie hasłem).")) return;
        Remote.Disconnect(c);
        try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
        c.Auth = RemoteAuth.Password;
        HostActions.Save();
        App.Ops.Status($"Połączenie {c.DisplayName} loguje się teraz hasłem konta");
        Reload(Selected?.Path);
    }

    void Reload(string? select = null)
    {
        try { _keys = SshKeys.List(); }
        catch (Exception ex)
        {
            _keys = new();
            Warn("Nie udało się odczytać folderu .ssh:\n" + ex.Message);
        }
        _list.Items.Clear();
        foreach (var k in _keys)
        {
            var name = new TextBlock { Text = k.Name, FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var used = Connections.Where(c => c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
            var info = new TextBlock
            {
                Text = $"{k.Type} · {(k.Encrypted ? "z hasłem" : "bez hasła")}" + (k.Comment.Length > 0 ? $" · {k.Comment}" : "") +
                       (used.Count > 0 ? $" · używa: {string.Join(", ", used)}" : ""),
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
        var dlg = new OpenFileDialog { Title = "Importuj klucz prywatny", Filter = "Wszystkie pliki|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        var source = dlg.FileName;
        if (SshKeys.CheckPrivateKeyFile(source) is { } problem)
        {
            Warn(problem);
            return;
        }
        var name = Path.GetFileName(source);
        bool overwrite = false;
        while (File.Exists(Path.Combine(SshKeys.Folder, name)) && !SamePath(source, Path.Combine(SshKeys.Folder, name)))
        {
            var answer = MessageBox.Show(this,
                $"W folderze .ssh jest już klucz „{name}”.\n\nTak - zastąp go (obecny plik {Path.Combine(SshKeys.Folder, name)} zostanie nadpisany)\n" +
                "Nie - zapisz pod inną nazwą\nAnuluj - nic nie rób", Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes)
            {
                overwrite = true;
                break;
            }
            var input = new InputDialog("Importuj klucz", "Nazwa pliku klucza w folderze .ssh:", SshKeys.FreeName(name)) { Owner = this };
            if (input.ShowDialog() != true) return;
            name = input.Value.Trim();
            if (!SshKeys.IsValidName(name))
            {
                Warn("Nieprawidłowa nazwa pliku (bez ukośników i końcówki .pub).");
                name = Path.GetFileName(source);
            }
        }
        try
        {
            var path = SshKeys.Import(source, name, overwrite);
            Reload(path);
            Info($"Zaimportowano klucz do {path}.\nDostęp do pliku ma tylko Twoje konto Windows (tego wymaga OpenSSH).");
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zaimportować klucza:\n" + ex.Message);
        }
    }

    void DeleteKey()
    {
        if (Selected is not { } k) return;
        var used = Connections.Where(c => c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
        var text = $"Usunąć klucz prywatny „{k.Name}”?\n{k.Path}" + (k.HasPublicFile ? $"\n(razem z {k.Name}.pub)" : "") +
                   "\n\nPliki trafią do Kosza. Bez tego klucza nie zalogujesz się na serwery, które go używają." +
                   (used.Count > 0 ? $"\n\nUżywają go połączenia: {string.Join(", ", used)}." : "");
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
        if (rc != 0 || File.Exists(k.Path)) Warn($"Nie udało się usunąć klucza (kod {rc}).");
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

    /// <summary>Klucz publiczny wybranego klucza; pyta o hasło, gdy bez niego nie da się go odczytać. Null = anulowano / błąd.</summary>
    SshKeys.PublicKey? PublicKeyOf(SshKeyInfo k)
    {
        string? pass = null;
        if (SshKeys.PublicKeyNeedsPassphrase(k.Path))
        {
            var dlg = new KeyPassphraseDialog(k.Name) { Owner = this };
            if (dlg.ShowDialog() != true) return null;
            pass = dlg.Passphrase;
        }
        try
        {
            return SshKeys.ReadPublicKey(k.Path, pass);
        }
        catch (Exception ex)
        {
            Warn("Nie udało się odczytać klucza publicznego:\n" + ex.Message);
            return null;
        }
    }

    void CopyPublic()
    {
        if (Selected is not { } k || PublicKeyOf(k) is not { } pk) return;
        if (App.Ops.SetClipboardText(pk.Line)) App.Ops.Status($"Skopiowano klucz publiczny {k.Name} do schowka");
        else Warn("Schowek jest zajęty przez inny program. Spróbuj jeszcze raz.");
    }

    void SavePublic()
    {
        if (Selected is not { } k || PublicKeyOf(k) is not { } pk) return;
        var dlg = new SaveFileDialog { Title = "Zapisz klucz publiczny", FileName = k.Name + ".pub", Filter = "Klucz publiczny (*.pub)|*.pub|Wszystkie pliki|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, pk.Line + "\n");
            App.Ops.Status("Zapisano " + dlg.FileName);
        }
        catch (Exception ex)
        {
            Warn("Nie udało się zapisać pliku:\n" + ex.Message);
        }
    }

    // ---------------------------------------------------------- serwer

    async Task InstallAsync()
    {
        if (Selected is not { } k || SelectedConnection is not { } c || PublicKeyOf(k) is not { } pk) return;
        if (!Ask($"Dopisać klucz publiczny „{k.Name}” ({k.Fingerprint}) do ~/.ssh/authorized_keys na {c.User}@{c.Host}?\n\n" +
                 "Połączenie zaloguje się obecnym sposobem (" + (c.Auth == RemoteAuth.Key ? $"klucz {Path.GetFileName(c.KeyPath)}" : "hasło") + ").")) return;
        IsEnabled = false;
        SshKeyInstallResult result;
        try
        {
            App.Ops.Status($"Instalowanie klucza na {c.Host}…");
            result = await SshKeys.InstallAsync(c, pk);
            App.Ops.Status("");
        }
        catch (OperationCanceledException)
        {
            App.Ops.Status("");
            return;
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            Warn($"Nie udało się zainstalować klucza na {c.DisplayName}:\n{ex.Message}");
            return;
        }
        finally
        {
            IsEnabled = true;
        }
        var text = result == SshKeyInstallResult.Added
            ? $"Klucz „{k.Name}” dopisany do ~/.ssh/authorized_keys na {c.Host}."
            : $"Ten klucz już jest w ~/.ssh/authorized_keys na {c.Host} - nic nie dopisano.";
        if (c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path))
        {
            Info(text);
            return;
        }
        // Otwarte z okna połączenia: wybór wraca do tego okna (zapisze go „Zapisz”).
        if (_pick)
        {
            if (Ask(text + "\n\nUżyć tego klucza w edytowanym połączeniu?")) PickSelected();
            return;
        }
        if (Ask(text + $"\n\nPrzełączyć połączenie „{c.DisplayName}” na logowanie tym kluczem?" + SwitchNote(c, k))) Use(c, k);
    }

    static string SwitchNote(RemoteConnection c, SshKeyInfo k) =>
        (k.Encrypted ? "\nO hasło do klucza program zapyta przy połączeniu." : "") +
        (c.Auth == RemoteAuth.Password ? "\nZapamiętane hasło do konta zostanie usunięte z Menedżera poświadczeń." : "");

    void UseForConnection()
    {
        if (Selected is not { } k || SelectedConnection is not { } c) return;
        if (c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path))
        {
            Info($"Połączenie „{c.DisplayName}” już używa tego klucza.");
            return;
        }
        if (!Ask($"Połączenie „{c.DisplayName}” będzie logować się kluczem „{k.Name}”." + SwitchNote(c, k) +
                 "\n\nKlucz publiczny musi być na serwerze (przycisk „Zainstaluj na serwerze…”).")) return;
        Use(c, k);
    }

    void Use(RemoteConnection c, SshKeyInfo k)
    {
        bool hadPassword = c.Auth == RemoteAuth.Password;
        bool otherKey = c.Auth == RemoteAuth.Key && !SamePath(c.KeyPath, k.Path);
        Remote.Disconnect(c);
        c.Auth = RemoteAuth.Key;
        c.KeyPath = k.Path;
        // Hasło konta (albo hasło do poprzedniego klucza) w tym samym wpisie nie pasuje do nowego klucza.
        if (hadPassword || otherKey)
        {
            try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
        }
        HostActions.Save(db => HostEdit.KeyChanged(db, c));
        App.Ops.Status($"Połączenie {c.DisplayName} loguje się teraz kluczem {k.Name}");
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

    public SshKeyGenerateDialog() : base("Nowy klucz SSH", 520)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        _name.Text = SshKeys.FreeName();
        _comment.Text = SshKeys.DefaultComment;
        var grid = RemoteUi.Form(out var row);
        row("Nazwa pliku", _name, null);
        row("Komentarz", _comment, null);
        row("Hasło (opcjonalne)", _pass, null);
        row("Powtórz hasło", _pass2, null);
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label($"Klucz ed25519 w {SshKeys.Folder}, tworzony systemowym ssh-keygen.", secondary: true, size: 12));
        body.Children.Add(grid);
        body.Children.Add(Label("Hasło chroni klucz, gdyby ktoś skopiował plik. Program go nie zapisuje; przy połączeniu możesz je zapamiętać w Menedżerze poświadczeń.",
            secondary: true, size: 12));
        _error = Label("", size: 12);
        _error.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x4F, 0x4F));
        _error.Visibility = Visibility.Collapsed;
        _error.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(_error);
        body.Children.Add(RemoteUi.Footer("Utwórz", Ok));
        SetBody(body);
        Loaded += (_, _) => _name.Focus();
    }

    void Ok()
    {
        string? problem = !SshKeys.IsValidName(KeyName) ? "Nieprawidłowa nazwa pliku (bez ukośników i końcówki .pub)."
            : File.Exists(Path.Combine(SshKeys.Folder, KeyName)) || File.Exists(Path.Combine(SshKeys.Folder, KeyName + ".pub")) ? "Taki plik już jest w folderze .ssh."
            : _pass.Password != _pass2.Password ? "Hasła się różnią."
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

    public KeyPassphraseDialog(string keyName) : base("Hasło do klucza", 460)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label($"Klucz {keyName} jest chroniony hasłem i nie ma pliku .pub. Podaj hasło, żeby odczytać klucz publiczny."));
        body.Children.Add(_box);
        body.Children.Add(RemoteUi.Footer("OK", () => DialogResult = true));
        SetBody(body);
        Loaded += (_, _) => _box.Focus();
    }
}
