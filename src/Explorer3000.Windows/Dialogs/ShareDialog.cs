using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;
using Button = System.Windows.Controls.Button;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Nowe udostępnienie albo jego edycja: folder, nazwa, protokół, dostęp (tylko odczyt domyślnie), logowanie
/// (użytkownik + losowe hasło albo gość), port, „uruchamiaj razem z programem”. Hasło idzie do magazynu
/// haseł (nie do config.json) - zapisuje je wywołujący (<see cref="Password"/>).
/// </summary>
public sealed class ShareDialog : DialogBase
{
    public SharedFolder Result { get; private set; }
    /// <summary>Hasło do zapisania (null = bez zmian albo gość).</summary>
    public string? Password { get; private set; }
    public bool StartNow { get; private set; }

    readonly TextBox _path = new(), _name = new(), _user = new(), _password = new();
    readonly Wpf.Ui.Controls.TextBox _port = new() { Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
    readonly RadioButton _ftps, _smb, _https, _readOnly, _readWrite, _uploadOnly, _loginPassword, _loginGuest, _loginSeparate;
    readonly TextBlock _protoHelp, _error, _smbHelp;
    readonly CheckBox _auto = new();
    readonly StackPanel _passwordBlock = new();
    readonly IReadOnlyList<SharedFolder> _others;
    readonly string? _oldPassword;
    readonly SharedFolder _original;
    readonly bool _isNew;

    public ShareDialog(SharedFolder share, bool isNew, string? currentPassword, IReadOnlyList<SharedFolder> others)
        : base(isNew ? L.T("Udostępnij w sieci") : L.T($"Udostępnienie: {share.Name}"), 620)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        _isNew = isNew;
        _original = share.Clone();
        var src = share.Clone();
        if (src.User.Length == 0) src.User = ShareEdit.DefaultUser();
        Result = src;
        _others = others;
        _oldPassword = currentPassword;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        // --- folder
        body.Children.Add(Header(L.T("Folder")));
        var pathRow = new DockPanel();
        var browse = new Button { Content = "…", Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Wybierz folder") };
        browse.Click += (_, _) =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder do udostępnienia"), _path.Text) is { } p)
            {
                if (_name.Text.Trim().Length == 0 || _name.Text == ShareEdit.DefaultName(_path.Text)) _name.Text = ShareEdit.DefaultName(p);
                _path.Text = p;
            }
        };
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        _path.Text = src.Path;
        pathRow.Children.Add(_path);
        body.Children.Add(pathRow);

        body.Children.Add(Header(L.T("Nazwa")));
        _name.Text = src.Name.Length > 0 ? src.Name : src.Path.Length > 0 ? ShareEdit.DefaultName(src.Path) : "";
        body.Children.Add(_name);

        // --- protokół
        body.Children.Add(Header(L.T("Sposób")));
        var protoRow = new StackPanel { Orientation = Orientation.Horizontal };
        RadioButton Proto(ShareProtocol p, string tip)
        {
            var rb = new RadioButton { Content = ShareEdit.ProtocolName(p), GroupName = "proto", Tag = p, Margin = new Thickness(0, 0, 18, 0), IsChecked = src.Protocol == p, ToolTip = tip };
            rb.Checked += (_, _) => Update();
            protoRow.Children.Add(rb);
            return rb;
        }
        _ftps = Proto(ShareProtocol.Ftps, L.T("Wbudowany serwer FTPS"));
        _smb = Proto(ShareProtocol.Smb, L.T("Udział systemowy Windows"));
        _https = Proto(ShareProtocol.Https, L.T("Strona dla telefonów i telewizorów"));
        // Sposób niedostępny na tym komputerze (np. SMB bez obsługi udziałów systemowych) - wyłączony.
        foreach (var rb in new[] { _smb, _https })
            if (!ShareEdit.Available((ShareProtocol)rb.Tag))
            {
                rb.IsEnabled = false;
                rb.ToolTip = L.T("Niedostępne na tym komputerze");
                if (rb.IsChecked == true) _ftps.IsChecked = true;
            }
        body.Children.Add(protoRow);
        _protoHelp = Label("", secondary: true, size: 13);
        _protoHelp.Margin = new Thickness(0, 6, 0, 0);
        _protoHelp.MinHeight = 36; // opisy sposobów mają jedną albo dwie linie
        body.Children.Add(_protoHelp);

        // --- dostęp i logowanie
        body.Children.Add(Header(L.T("Dostęp")));
        var accessRow = new StackPanel { Orientation = Orientation.Horizontal };
        _readOnly = new RadioButton { Content = L.T("Tylko odczyt"), GroupName = "access", IsChecked = src.ReadOnly && !src.UploadOnly, Margin = new Thickness(0, 0, 18, 0) };
        _readWrite = new RadioButton { Content = L.T("Odczyt i zapis"), GroupName = "access", IsChecked = !src.ReadOnly && !src.UploadOnly, Margin = new Thickness(0, 0, 18, 0), ToolTip = L.T("Inni mogą dodawać, zmieniać i usuwać pliki w tym folderze") };
        // Skrzynka: tylko strona HTTPS z hasłem - inni wysyłają pliki, ale nie widzą zawartości folderu.
        _uploadOnly = new RadioButton { Content = L.T("Tylko wysyłanie (skrzynka)"), GroupName = "access", IsChecked = src.UploadOnly, ToolTip = L.T("Inni mogą tylko wrzucać pliki - bez przeglądania i pobierania; plik o zajętej nazwie dostaje dopisek (2). Tylko HTTPS z hasłem.") };
        accessRow.Children.Add(_readOnly);
        accessRow.Children.Add(_readWrite);
        accessRow.Children.Add(_uploadOnly);
        body.Children.Add(accessRow);

        body.Children.Add(Header(L.T("Logowanie")));
        var loginRow = new StackPanel { Orientation = Orientation.Horizontal };
        bool separate = src.Login == ShareLogin.Password && src.SeparateAccount && src.Protocol == ShareProtocol.Smb;
        _loginPassword = new RadioButton { Content = L.T("Użytkownik i hasło"), GroupName = "login", IsChecked = src.Login == ShareLogin.Password && !separate, Margin = new Thickness(0, 0, 18, 0) };
        // SMB: osobne konto do udziałów (kreator) - inni nie poznają nazwy ani hasła konta Windows.
        _loginSeparate = new RadioButton { Content = L.T("Osobne konto do udziałów"), GroupName = "login", IsChecked = separate, Margin = new Thickness(0, 0, 18, 0), ToolTip = L.T("Kreator założy lokalne konto tylko do udziałów - nie zdradzasz nazwy ani hasła swojego konta Windows") };
        _loginGuest = new RadioButton { Content = L.T("Gość bez hasła (tylko odczyt)"), GroupName = "login", IsChecked = src.Login == ShareLogin.Guest, ToolTip = L.T("Każdy w sieci lokalnej może przeglądać i pobierać pliki") };
        _loginPassword.Checked += (_, _) => Update();
        _loginSeparate.Checked += (_, _) => Update();
        _loginGuest.Checked += (_, _) => Update();
        loginRow.Children.Add(_loginPassword);
        loginRow.Children.Add(_loginSeparate);
        loginRow.Children.Add(_loginGuest);
        body.Children.Add(loginRow);
        _smbHelp = Label("", secondary: true, size: 13);
        _smbHelp.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(_smbHelp);

        var userLabel = Label(L.T("Użytkownik"), secondary: true, size: 13);
        userLabel.Margin = new Thickness(0, 10, 0, 4);
        _passwordBlock.Children.Add(userLabel);
        _user.Text = src.User;
        _passwordBlock.Children.Add(_user);
        var passLabel = Label(L.T("Hasło (zapisane w magazynie haseł, nie w ustawieniach)"), secondary: true, size: 13);
        passLabel.Margin = new Thickness(0, 10, 0, 4);
        _passwordBlock.Children.Add(passLabel);
        var passRow = new DockPanel();
        var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
        copy.Click += (_, _) => App.Ops.SetClipboardText(_password.Text);
        var gen = new Button { Content = L.T("Losuj nowe"), Margin = new Thickness(6, 0, 0, 0) };
        gen.Click += (_, _) => _password.Text = SharePasswords.Generate();
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(gen, Dock.Right);
        passRow.Children.Add(copy);
        passRow.Children.Add(gen);
        _password.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _password.Text = ShareEdit.InitialPassword(share, isNew, currentPassword);
        passRow.Children.Add(_password);
        _passwordBlock.Children.Add(passRow);
        if (_password.Text.Length == 0)
        {
            var kept = Label(L.T("Nie udało się odczytać dotychczasowego hasła (zablokowany magazyn haseł). Puste pole zostawia je bez zmian."), secondary: true, size: 12);
            kept.TextWrapping = TextWrapping.Wrap;
            _passwordBlock.Children.Add(kept);
        }
        body.Children.Add(_passwordBlock);
        Reserve(_passwordBlock);

        // --- port i start
        body.Children.Add(Header(L.T("Port")));
        _port.Text = src.Port > 0 ? src.Port.ToString() : "";
        body.Children.Add(_port);

        _auto.Content = L.T("Uruchamiaj razem z Explorer3000");
        _auto.IsChecked = src.AutoStart;
        _auto.Margin = new Thickness(0, 14, 0, 0);
        _auto.ToolTip = L.T("Domyślnie wyłączone: udostępnienie startuje dopiero po kliknięciu");
        body.Children.Add(_auto);

        _error = Label("", size: 13);
        _error.Foreground = Look.Error;
        _error.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var start = new Button { Content = L.T("Zapisz i uruchom"), MinWidth = 130, IsDefault = true };
        start.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        start.Foreground = Look.OnAccent;
        start.Click += (_, _) => Save(startNow: true);
        var save = new Button { Content = L.T("Zapisz"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => Save(startNow: false);
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(start);
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);

        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Update();
        Loaded += (_, _) => (_path.Text.Length == 0 ? _path : _name).Focus();
    }

    ShareProtocol Protocol => _smb.IsChecked == true ? ShareProtocol.Smb : _https.IsChecked == true ? ShareProtocol.Https : ShareProtocol.Ftps;

    static TextBlock Header(string text)
    {
        var t = Label(text);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 14, 0, 6);
        return t;
    }

    void Update()
    {
        if (_protoHelp == null || _readWrite == null || _uploadOnly == null || _passwordBlock == null || _smbHelp == null || _loginSeparate == null) return;
        _protoHelp.Text = ShareEdit.ProtocolHelp(Protocol);
        bool guest = _loginGuest.IsChecked == true;
        _readWrite.IsEnabled = !guest;
        if (guest) _readOnly.IsChecked = true;
        bool dropOk = !guest && Protocol == ShareProtocol.Https;
        _uploadOnly.IsEnabled = dropOk;
        if (!dropOk && _uploadOnly.IsChecked == true) _readOnly.IsChecked = true;
        bool smb = Protocol == ShareProtocol.Smb;
        // Osobne konto tylko przy SMB; przy innym sposobie zaznaczone przechodzi na „Użytkownik i hasło”.
        _loginSeparate.Visibility = smb ? Visibility.Visible : Visibility.Collapsed;
        if (!smb && _loginSeparate.IsChecked == true) _loginPassword.IsChecked = true;
        // SMB: logowanie kontem systemu (hasło programu nie ma tu zastosowania).
        _passwordBlock.Visibility = guest || smb ? Visibility.Collapsed : Visibility.Visible;
        _loginPassword.Content = smb ? L.T("Konto tego komputera") : L.T("Użytkownik i hasło");
        var preview = Result.Clone();
        preview.SeparateAccount = _loginSeparate.IsChecked == true;
        _smbHelp.Text = smb && !guest && ShareManager.System is { } sys ? sys.LoginHelp(preview) : "";
        _smbHelp.Visibility = _smbHelp.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _port.PlaceholderText = L.T($"domyślny {SharedFolder.DefaultPort(Protocol)}");
        _port.IsEnabled = Protocol != ShareProtocol.Smb; // SMB: port systemu (445)
    }

    void Save(bool startNow)
    {
        int port = 0;
        var portText = _port.Text.Trim();
        if (portText.Length > 0 && !int.TryParse(portText, out port))
        {
            _error.Text = L.T("Port to liczba, np. 2121 (puste = domyślny).");
            return;
        }
        var s = Result.Clone();
        s.Path = _path.Text.Trim().Trim('"');
        s.Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : ShareEdit.DefaultName(s.Path);
        s.Protocol = Protocol;
        s.Login = _loginGuest.IsChecked == true ? ShareLogin.Guest : ShareLogin.Password;
        s.UploadOnly = s.Login == ShareLogin.Password && s.Protocol == ShareProtocol.Https && _uploadOnly.IsChecked == true;
        // Skrzynka zapisana jako „tylko odczyt” - poza stroną HTTPS (i w starszych wersjach) nic nie zapisze.
        s.ReadOnly = s.Login == ShareLogin.Guest || _readOnly.IsChecked == true || s.UploadOnly;
        s.SeparateAccount = s.Protocol == ShareProtocol.Smb && _loginSeparate.IsChecked == true;
        s.User = _user.Text.Trim();
        s.Port = port == SharedFolder.DefaultPort(s.Protocol) ? 0 : port;
        s.AutoStart = _auto.IsChecked == true;
        var err = ShareEdit.Validate(s, _others);
        bool ownPassword = s.Login == ShareLogin.Password && s.Protocol != ShareProtocol.Smb;
        if (err == null && ownPassword && _password.Text.Length < 8 && !ShareEdit.KeepsPassword(_original, _isNew, _oldPassword, _password.Text))
            err = L.T("Hasło musi mieć co najmniej 8 znaków.");
        if (err != null)
        {
            _error.Text = err;
            return;
        }
        Result = s;
        Password = ownPassword && _password.Text.Length > 0 && (_isNew || _password.Text != _oldPassword) ? _password.Text : null;
        StartNow = startNow;
        DialogResult = true;
    }
}
