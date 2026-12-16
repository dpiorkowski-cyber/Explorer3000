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

    public static FrameworkElement Footer(string okText, Action ok, string? cancelText = null, FrameworkElement? left = null)
    {
        var okButton = new Wpf.Ui.Controls.Button { Content = okText, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        okButton.Click += (_, _) => ok();
        var cancel = new Button { Content = cancelText ?? L.T("Anuluj"), IsCancel = true, MinWidth = 90 };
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

/// <summary>Nowe albo edytowane połączenie (SFTP, FTPS, FTP). Hasła tu nie ma: pyta o nie pierwsze połączenie.</summary>
public sealed class RemoteConnectionDialog : DialogBase
{
    readonly RemoteConnection _c;
    readonly TextBox _name = new();
    readonly ComboBox _protocol = new();
    readonly CheckBox _implicit = new() { Content = L.T("FTPS niejawne (TLS od razu, zwykle port 990)") };
    readonly TextBox _host = new();
    readonly TextBox _port = new() { Width = 80 }; // bez .Left - zob. HostMethodDialog._port
    readonly TextBox _user = new();
    readonly ComboBox _auth = new();
    readonly TextBox _key = new();
    readonly Button _browse = new() { Content = L.T("Przeglądaj…") };
    readonly TextBox _start = new();
    readonly TextBlock _ftpWarning = new()
    {
        Text = L.T("FTP bez szyfrowania: hasło i pliki idą przez sieć jawnym tekstem i każdy po drodze może je odczytać. Jeśli serwer to umie (np. TrueNAS), wybierz FTPS albo SFTP."),
        TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x2E)),
    };

    /// <summary>Kolejność pozycji listy protokołów.</summary>
    static readonly RemoteProtocol[] Protocols = [RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp];

    public RemoteConnection Result => _c;

    RemoteProtocol Protocol => Protocols[Math.Max(0, _protocol.SelectedIndex)];

    public RemoteConnectionDialog(RemoteConnection connection, bool isNew) : base(isNew ? L.T("Nowe połączenie z serwerem") : L.T("Połączenie z serwerem"), 560)
    {
        _c = connection.Clone();
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        _protocol.Items.Add("SFTP (SSH)");
        _protocol.Items.Add(L.T("FTPS (FTP z szyfrowaniem TLS)"));
        _protocol.Items.Add(L.T("FTP (bez szyfrowania)"));
        // Pozycje w kolejności RemoteAuth: hasło, klucz (tylko SFTP), anonimowo (tylko FTP/FTPS).
        _auth.Items.Add(new ComboBoxItem { Content = L.T("Hasło") });
        _auth.Items.Add(new ComboBoxItem { Content = L.T("Klucz prywatny (plik)") });
        _auth.Items.Add(new ComboBoxItem { Content = L.T("Anonimowo (bez hasła)") });
        _name.Text = _c.Name;
        _protocol.SelectedIndex = Array.IndexOf(Protocols, _c.Protocol);
        _implicit.IsChecked = _c.FtpsImplicit;
        _host.Text = _c.Host;
        _port.Text = _c.Port.ToString();
        _user.Text = _c.User;
        _auth.SelectedIndex = (int)_c.Auth;
        _key.Text = _c.KeyPath ?? "";
        _start.Text = _c.StartPath;

        var grid = RemoteUi.Form(out var row);
        row(L.T("Nazwa"), _name, null);
        _implicit.Margin = new Thickness(0, 6, 0, 0);
        row(L.T("Protokół"), new StackPanel { Children = { _protocol, _implicit } }, null);
        row(L.T("Serwer"), _host, null);
        row(L.T("Port"), new StackPanel { Orientation = Orientation.Horizontal, Children = { _port } }, null);
        row(L.T("Użytkownik"), _user, null);
        row(L.T("Logowanie"), _auth, null);
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal };
        keyButtons.Children.Add(_browse);
        var keysButton = new Button { Content = L.T("Klucze…"), Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Klucze SSH: nowy, import, eksport, instalacja na serwerze") };
        keyButtons.Children.Add(keysButton);
        row(L.T("Plik klucza"), _key, keyButtons);
        row(L.T("Folder startowy"), _start, null);

        // Wybór klucza z listy (albo nowy / zaimportowany): ustawia logowanie kluczem i plik.
        keysButton.Click += (_, _) =>
        {
            var dlg = new SshKeysDialog(App.Hosts.IsLocked ? null : App.Hosts.Database.HostOf(_c)?.Id, pick: true, selectPath: _key.Text.Trim().Length > 0 ? _key.Text.Trim() : null) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.SelectedKeyPath == null) return;
            _auth.SelectedIndex = 1;
            _key.Text = dlg.SelectedKeyPath;
        };
        // Port idzie za protokołem, dopóki użytkownik nie wpisał własnego.
        var portFor = (_c.Protocol, _c.FtpsImplicit);
        void FollowPort()
        {
            var now = (Protocol, Protocol == RemoteProtocol.Ftps && _implicit.IsChecked == true);
            if (_port.Text.Trim() == RemoteConnection.DefaultPort(portFor.Item1, portFor.Item2).ToString())
                _port.Text = RemoteConnection.DefaultPort(now.Item1, now.Item2).ToString();
            portFor = now;
        }
        string userBeforeAnonymous = _c.Auth == RemoteAuth.Anonymous ? "" : _c.User;
        void UpdateProtocol()
        {
            bool sftp = Protocol == RemoteProtocol.Sftp;
            keysButton.IsEnabled = sftp;
            ((ComboBoxItem)_auth.Items[1]).IsEnabled = sftp;
            ((ComboBoxItem)_auth.Items[2]).IsEnabled = !sftp;
            if (!((ComboBoxItem)_auth.SelectedItem).IsEnabled) _auth.SelectedIndex = 0;
            _implicit.Visibility = Protocol == RemoteProtocol.Ftps ? Visibility.Visible : Visibility.Collapsed;
            _ftpWarning.Visibility = Protocol == RemoteProtocol.Ftp ? Visibility.Visible : Visibility.Collapsed;
        }
        _protocol.SelectionChanged += (_, _) =>
        {
            UpdateProtocol();
            FollowPort();
        };
        _implicit.Checked += (_, _) => FollowPort();
        _implicit.Unchecked += (_, _) => FollowPort();

        _browse.Click += (_, _) =>
        {
            var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
            var dlg = new OpenFileDialog { Title = L.T("Wybierz klucz prywatny"), Filter = L.T("Wszystkie pliki|*.*"), InitialDirectory = Directory.Exists(sshDir) ? sshDir : "" };
            if (dlg.ShowDialog(this) == true) _key.Text = dlg.FileName;
        };
        void UpdateKey()
        {
            bool key = _auth.SelectedIndex == 1;
            _key.IsEnabled = key;
            _browse.IsEnabled = key;
            // Anonimowo: użytkownik „anonymous”, bez hasła.
            bool anonymous = _auth.SelectedIndex == 2;
            if (anonymous && _user.IsEnabled)
            {
                if (_user.Text != "anonymous") userBeforeAnonymous = _user.Text;
                _user.Text = "anonymous";
            }
            else if (!anonymous && !_user.IsEnabled)
            {
                _user.Text = userBeforeAnonymous;
            }
            _user.IsEnabled = !anonymous;
        }
        _auth.SelectionChanged += (_, _) => UpdateKey();
        UpdateProtocol();
        UpdateKey();

        var help = new TextBlock
        {
            Text = L.T("Hasło (albo hasło do klucza) podasz przy pierwszym połączeniu; możesz je zapamiętać w Menedżerze poświadczeń Windows. Plik konfiguracji nie zawiera haseł. Folder startowy pusty = katalog domowy."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(grid);
        body.Children.Add(_ftpWarning);
        body.Children.Add(help);
        string? trusted = _c.HostKeySha256 != null ? L.T($"Zaufany klucz serwera: {_c.HostKeyAlgorithm} {_c.HostKeySha256}")
            : _c.CertificateSha256 != null ? L.T($"Zaufany certyfikat serwera (SHA256): {_c.CertificateSha256}") : null;
        if (trusted != null)
        {
            var hk = new TextBlock { Text = trusted, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
            hk.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            body.Children.Add(hk);
        }
        body.Children.Add(RemoteUi.Footer(L.T("Zapisz"), Save));
        SetBody(body);
        Loaded += (_, _) => (string.IsNullOrEmpty(_host.Text) ? _host : _name).Focus();
    }

    void Save()
    {
        string host = _host.Text.Trim();
        string user = _user.Text.Trim();
        if (host.Length == 0 || user.Length == 0)
        {
            System.Windows.MessageBox.Show(this, L.T("Podaj serwer i użytkownika."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!int.TryParse(_port.Text.Trim(), out int port) || port is < 1 or > 65535)
        {
            System.Windows.MessageBox.Show(this, L.T("Port musi być liczbą od 1 do 65535."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        bool key = _auth.SelectedIndex == 1;
        if (key && !File.Exists(_key.Text.Trim()))
        {
            System.Windows.MessageBox.Show(this, L.T("Wskaż istniejący plik klucza prywatnego."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var protocol = Protocol;
        bool implicitTls = protocol == RemoteProtocol.Ftps && _implicit.IsChecked == true;
        // Inny serwer, port albo protokół: zaufany klucz hosta (certyfikat) dotyczył starego adresu.
        if (!string.Equals(host, _c.Host, StringComparison.OrdinalIgnoreCase) || port != _c.Port || protocol != _c.Protocol || implicitTls != _c.FtpsImplicit)
        {
            _c.HostKeyAlgorithm = null;
            _c.HostKeySha256 = null;
            _c.CertificateSha256 = null;
            _c.KeyExchange = null;
        }
        _c.Name = _name.Text.Trim();
        _c.Protocol = protocol;
        _c.FtpsImplicit = implicitTls;
        _c.Host = host;
        _c.Port = port;
        _c.User = user;
        _c.Auth = (RemoteAuth)Math.Max(0, _auth.SelectedIndex);
        _c.KeyPath = key ? _key.Text.Trim() : null;
        var start = _start.Text.Trim();
        _c.StartPath = start.Length == 0 ? "" : RemotePath.Normalize(start.StartsWith('/') ? start : "/" + start);
        DialogResult = true;
    }
}

/// <summary>Pierwsze połączenie z serwerem: pokazuje odcisk klucza do porównania (np. z `ssh-keygen -lf`).</summary>
public sealed class HostKeyDialog : DialogBase
{
    public HostKeyDialog(HostKeyQuestion q) : base(L.T("Nieznany serwer"), 600)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Łączysz się pierwszy raz z {q.Connection.Host}:{q.Connection.Port}. Sprawdź, czy odcisk klucza zgadza się z kluczem serwera, zanim mu zaufasz.")));
        var fp = new TextBox
        {
            Text = $"{q.Algorithm}\n{q.Sha256}", IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), Margin = new Thickness(0, 12, 0, 8),
        };
        body.Children.Add(fp);
        body.Children.Add(Label(L.T("Na serwerze: ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub (albo _rsa_, _ecdsa_). Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny klucz, połączenie zostanie zablokowane."), secondary: true, size: 12));
        body.Children.Add(RemoteUi.Footer(L.T("Ufam, połącz"), () => DialogResult = true));
        SetBody(body);
    }
}

/// <summary>FTPS: certyfikat, któremu system nie ufa (np. samopodpisany na NAS-ie). Odcisk do porównania z serwerem.</summary>
public sealed class CertificateDialog : DialogBase
{
    public CertificateDialog(CertificateQuestion q) : base(L.T("Niezaufany certyfikat"), 640)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T($"Certyfikat serwera {q.Connection.Host}:{q.Connection.Port}: {q.Problem}. ") +
                                L.T("Sprawdź, czy odcisk zgadza się z certyfikatem na serwerze, zanim mu zaufasz.")));
        var fp = new TextBox
        {
            Text = L.T($"SHA256: {q.Sha256}\nPodmiot: {q.Subject}\nWystawca: {q.Issuer}\nWażny: {q.NotBefore:d} – {q.NotAfter:d}"),
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), Margin = new Thickness(0, 12, 0, 8),
        };
        body.Children.Add(fp);
        body.Children.Add(Label(L.T("Na serwerze: openssl x509 -noout -fingerprint -sha256 -in certyfikat.pem (w TrueNAS: Credentials → Certificates). Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny certyfikat, połączenie zostanie zablokowane."), secondary: true, size: 12));
        body.Children.Add(RemoteUi.Footer(L.T("Ufam, połącz"), () => DialogResult = true));
        SetBody(body);
    }
}

/// <summary>Hasło do konta albo do klucza prywatnego, z opcją zapamiętania w Menedżerze poświadczeń.</summary>
public sealed class SecretDialog : DialogBase
{
    readonly PasswordBox _box = new();
    readonly CheckBox _remember = new() { Content = L.T("Zapamiętaj w Menedżerze poświadczeń Windows"), Margin = new Thickness(0, 10, 0, 0) };
    readonly CheckBox _batch = new() { Margin = new Thickness(0, 6, 0, 0) };

    public SecretAnswer? Answer { get; private set; }

    public SecretDialog(SecretQuestion q) : base(q.ForKey ? L.T("Hasło do klucza") : L.T("Hasło"), 460)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var c = q.Connection;
        if (App.Hosts?.IsEncrypted == true) _remember.Content = L.T("Zapamiętaj w bazie hostów (zaszyfrowanej hasłem głównym)");
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(q.ForKey
            ? L.T($"Hasło do klucza {Path.GetFileName(c.KeyPath)} ({c.User}@{c.Host})")
            : L.T($"Hasło dla {c.User}@{c.Host}")));
        if (q.Error != null)
        {
            var err = Label(q.Error, size: 12);
            err.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x4F, 0x4F));
            err.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(err);
        }
        _box.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(_box);
        if (q.CanRemember) body.Children.Add(_remember);
        if (q.OfferBatch)
        {
            // Instalacja klucza na wielu hostach: hasło tylko w pamięci, do końca tej partii.
            _batch.Content = q.ForKey ? L.T("Użyj tego samego hasła do klucza dla pozostałych hostów w tej partii")
                : L.T("Użyj tego samego hasła dla pozostałych hostów w tej partii");
            _batch.ToolTip = L.T("Hasło zostaje tylko w pamięci do końca instalacji i nie jest nigdzie zapisywane. Gdy nie pasuje, program zapyta o hasło dla tego hosta.");
            body.Children.Add(_batch);
        }
        if (q.ForKey)
        {
            var hint = Label(L.T("Nie pamiętasz hasła do klucza? Anuluj, a potem prawy klik na hoście (sekcja „Hosty”) → „Klucze SSH…” → „Przełącz na hasło konta…”."),
                secondary: true, size: 12);
            hint.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(hint);
        }
        body.Children.Add(RemoteUi.Footer(L.T("Połącz"), () =>
        {
            Answer = new SecretAnswer(_box.Password, q.CanRemember && _remember.IsChecked == true, q.OfferBatch && _batch.IsChecked == true);
            DialogResult = true;
        }));
        SetBody(body);
        Loaded += (_, _) => _box.Focus();
    }
}
