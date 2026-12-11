using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Wspólne kawałki okien połączeń: siatka „etykieta: pole” i stopka z przyciskami.</summary>
static class RemoteUi
{
    public static Grid Form(out Action<string, FrameworkElement, FrameworkElement?> row)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row = (label, control, extra) =>
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 5, 10, 5) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            control.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(l, r);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            if (extra != null)
            {
                extra.Margin = new Thickness(6, 4, 0, 4);
                Grid.SetRow(extra, r);
                Grid.SetColumn(extra, 2);
                grid.Children.Add(extra);
            }
        };
        return grid;
    }

    public static FrameworkElement Footer(string okText, Action ok, string cancelText = "Anuluj", FrameworkElement? left = null)
    {
        var okButton = new Wpf.Ui.Controls.Button { Content = okText, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        okButton.Click += (_, _) => ok();
        var cancel = new Button { Content = cancelText, IsCancel = true, MinWidth = 90 };
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(okButton);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        if (left != null) footer.Children.Add(left);
        else footer.Children.Add(new Border());
        return footer;
    }
}

/// <summary>Nowe albo edytowane połączenie SFTP. Hasła tu nie ma: pyta o nie pierwsze połączenie.</summary>
public sealed class RemoteConnectionDialog : DialogBase
{
    readonly RemoteConnection _c;
    readonly TextBox _name = new();
    readonly TextBox _host = new();
    readonly TextBox _port = new() { Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBox _user = new();
    readonly ComboBox _auth = new();
    readonly TextBox _key = new();
    readonly Button _browse = new() { Content = "Przeglądaj…" };
    readonly TextBox _start = new();

    public RemoteConnection Result => _c;

    public RemoteConnectionDialog(RemoteConnection connection, bool isNew) : base(isNew ? "Nowe połączenie SFTP" : "Połączenie SFTP", 560)
    {
        _c = connection.Clone();
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        _auth.Items.Add("Hasło");
        _auth.Items.Add("Klucz prywatny (plik)");
        _name.Text = _c.Name;
        _host.Text = _c.Host;
        _port.Text = _c.Port.ToString();
        _user.Text = _c.User;
        _auth.SelectedIndex = _c.Auth == RemoteAuth.Key ? 1 : 0;
        _key.Text = _c.KeyPath ?? "";
        _start.Text = _c.StartPath;

        var grid = RemoteUi.Form(out var row);
        row("Nazwa", _name, null);
        row("Serwer", _host, null);
        row("Port", _port, null);
        row("Użytkownik", _user, null);
        row("Logowanie", _auth, null);
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal };
        keyButtons.Children.Add(_browse);
        var keysButton = new Button { Content = "Klucze…", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Klucze SSH: nowy, import, eksport, instalacja na serwerze" };
        keyButtons.Children.Add(keysButton);
        row("Plik klucza", _key, keyButtons);
        row("Folder startowy", _start, null);

        // Wybór klucza z listy (albo nowy / zaimportowany): ustawia logowanie kluczem i plik.
        keysButton.Click += (_, _) =>
        {
            var dlg = new SshKeysDialog(_c, pick: true, selectPath: _key.Text.Trim().Length > 0 ? _key.Text.Trim() : null) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.SelectedKeyPath == null) return;
            _auth.SelectedIndex = 1;
            _key.Text = dlg.SelectedKeyPath;
        };

        _browse.Click += (_, _) =>
        {
            var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
            var dlg = new OpenFileDialog { Title = "Wybierz klucz prywatny", Filter = "Wszystkie pliki|*.*", InitialDirectory = Directory.Exists(sshDir) ? sshDir : "" };
            if (dlg.ShowDialog(this) == true) _key.Text = dlg.FileName;
        };
        void UpdateKey()
        {
            bool key = _auth.SelectedIndex == 1;
            _key.IsEnabled = key;
            _browse.IsEnabled = key;
        }
        _auth.SelectionChanged += (_, _) => UpdateKey();
        UpdateKey();

        var help = new TextBlock
        {
            Text = "Hasło (albo hasło do klucza) podasz przy pierwszym połączeniu; możesz je zapamiętać w Menedżerze poświadczeń Windows. " +
                   "Plik konfiguracji nie zawiera haseł. Folder startowy pusty = katalog domowy.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(grid);
        body.Children.Add(help);
        if (_c.HostKeySha256 != null)
        {
            var hk = new TextBlock { Text = $"Zaufany klucz serwera: {_c.HostKeyAlgorithm} {_c.HostKeySha256}", TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
            hk.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            body.Children.Add(hk);
        }
        body.Children.Add(RemoteUi.Footer("Zapisz", Save));
        SetBody(body);
        Loaded += (_, _) => (string.IsNullOrEmpty(_host.Text) ? _host : _name).Focus();
    }

    void Save()
    {
        string host = _host.Text.Trim();
        string user = _user.Text.Trim();
        if (host.Length == 0 || user.Length == 0)
        {
            System.Windows.MessageBox.Show(this, "Podaj serwer i użytkownika.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!int.TryParse(_port.Text.Trim(), out int port) || port is < 1 or > 65535)
        {
            System.Windows.MessageBox.Show(this, "Port musi być liczbą od 1 do 65535.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        bool key = _auth.SelectedIndex == 1;
        if (key && !File.Exists(_key.Text.Trim()))
        {
            System.Windows.MessageBox.Show(this, "Wskaż istniejący plik klucza prywatnego.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // Inny serwer albo port: zaufany klucz hosta dotyczył starego adresu.
        if (!string.Equals(host, _c.Host, StringComparison.OrdinalIgnoreCase) || port != _c.Port)
        {
            _c.HostKeyAlgorithm = null;
            _c.HostKeySha256 = null;
        }
        _c.Name = _name.Text.Trim();
        _c.Host = host;
        _c.Port = port;
        _c.User = user;
        _c.Auth = key ? RemoteAuth.Key : RemoteAuth.Password;
        _c.KeyPath = key ? _key.Text.Trim() : null;
        var start = _start.Text.Trim();
        _c.StartPath = start.Length == 0 ? "" : RemotePath.Normalize(start.StartsWith('/') ? start : "/" + start);
        DialogResult = true;
    }
}

/// <summary>Pierwsze połączenie z serwerem: pokazuje odcisk klucza do porównania (np. z `ssh-keygen -lf`).</summary>
public sealed class HostKeyDialog : DialogBase
{
    public HostKeyDialog(HostKeyQuestion q) : base("Nieznany serwer", 600)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label($"Łączysz się pierwszy raz z {q.Connection.Host}:{q.Connection.Port}. Sprawdź, czy odcisk klucza zgadza się z kluczem serwera, zanim mu zaufasz."));
        var fp = new TextBox
        {
            Text = $"{q.Algorithm}\n{q.Sha256}", IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), Margin = new Thickness(0, 12, 0, 8),
        };
        body.Children.Add(fp);
        body.Children.Add(Label("Na serwerze: ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub (albo _rsa_, _ecdsa_). " +
                                "Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny klucz, połączenie zostanie zablokowane.", secondary: true, size: 12));
        body.Children.Add(RemoteUi.Footer("Ufam, połącz", () => DialogResult = true));
        SetBody(body);
    }
}

/// <summary>Hasło do konta albo do klucza prywatnego, z opcją zapamiętania w Menedżerze poświadczeń.</summary>
public sealed class SecretDialog : DialogBase
{
    readonly PasswordBox _box = new();
    readonly CheckBox _remember = new() { Content = "Zapamiętaj w Menedżerze poświadczeń Windows", Margin = new Thickness(0, 10, 0, 0) };

    public SecretAnswer? Answer { get; private set; }

    public SecretDialog(SecretQuestion q) : base(q.ForKey ? "Hasło do klucza" : "Hasło", 460)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var c = q.Connection;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(q.ForKey
            ? $"Hasło do klucza {Path.GetFileName(c.KeyPath)} ({c.User}@{c.Host})"
            : $"Hasło dla {c.User}@{c.Host}"));
        if (q.Error != null)
        {
            var err = Label(q.Error, size: 12);
            err.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x4F, 0x4F));
            err.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(err);
        }
        _box.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(_box);
        body.Children.Add(_remember);
        body.Children.Add(RemoteUi.Footer("Połącz", () =>
        {
            Answer = new SecretAnswer(_box.Password, _remember.IsChecked == true);
            DialogResult = true;
        }));
        SetBody(body);
        Loaded += (_, _) => _box.Focus();
    }
}
