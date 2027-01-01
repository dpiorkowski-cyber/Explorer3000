using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;
using Button = System.Windows.Controls.Button;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Nowe udostępnienie albo jego edycja: folder, nazwa, kto ma to otworzyć (od tego zależy sposób), dostęp (tylko odczyt domyślnie), logowanie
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
    readonly Wpf.Ui.Controls.TextBox _port = new() { Width = 140 };
    readonly List<(RadioButton Button, ShareProtocol Protocol)> _ways = [];
    readonly RadioButton _readOnly, _readWrite, _uploadOnly, _loginPassword, _loginGuest, _loginSeparate;
    readonly TextBlock _lifetime, _smbHelp, _accessWhy;
    readonly CheckBox _auto = new();
    readonly StackPanel _passwordBlock = new();
    readonly StackPanel _smbBlock = new();
    Variants _login = null!; // pola hasła, opis udziału Windows albo nic (gość): w tym samym miejscu
    Slot _separateSlot = null!;
    readonly IReadOnlyList<SharedFolder> _others;
    readonly string? _oldPassword;
    readonly SharedFolder _original;
    readonly bool _isNew;

    public ShareDialog(SharedFolder share, bool isNew, string? currentPassword, IReadOnlyList<SharedFolder> others)
        : base(isNew ? L.T("Udostępnij w sieci") : L.T($"Udostępnienie: {share.Name}"), 700)
    {
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        _isNew = isNew;
        _original = share.Clone();
        var src = share.Clone();
        if (src.User.Length == 0) src.User = ShareEdit.DefaultUser();
        Result = src;
        _others = others;
        _oldPassword = currentPassword;
        Status.Clear(); // błąd zapisu: nie przesuwa przycisków
        const double label = 100;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        var browse = new Button { Content = "…", ToolTip = L.T("Wybierz folder") };
        browse.Click += (_, _) =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder do udostępnienia"), _path.Text) is { } p)
            {
                if (_name.Text.Trim().Length == 0 || _name.Text == ShareEdit.DefaultName(_path.Text)) _name.Text = ShareEdit.DefaultName(p);
                _path.Text = p;
            }
        };
        _path.Text = src.Path;
        _name.Text = src.Name.Length > 0 ? src.Name : src.Path.Length > 0 ? ShareEdit.DefaultName(src.Path) : "";
        body.Children.Add(Pieces.FormRow(L.T("Folder:"), label, _path, browse));
        body.Children.Add(Pieces.FormRow(L.T("Nazwa:"), label, _name));

        // --- kto to otworzy: od tego zależy sposób udostępnienia
        body.Children.Add(Header(L.T("Kto ma to otworzyć?")));
        foreach (var p in ShareEdit.Ways)
        {
            var rb = new RadioButton { GroupName = "proto", IsChecked = src.Protocol == p };
            var card = Pieces.ChoiceCard(rb, ShareEdit.Audience(p), ShareEdit.AudienceHelp(p));
            card.Margin = new Thickness(0, _ways.Count == 0 ? 0 : 6, 0, 0);
            body.Children.Add(card);
            Pieces.Enable(rb, ShareEdit.Available(p), L.T("Na tym komputerze nie da się tak udostępniać."));
            rb.Checked += (_, _) => Update();
            _ways.Add((rb, p));
        }
        if (!_ways.Any(x => x.Button.IsChecked == true && x.Button.IsEnabled)) _ways[0].Button.IsChecked = true;
        _lifetime = Steady.Lines(Label("", secondary: true, size: 13), 1);
        _lifetime.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(_lifetime);

        // --- dostęp i logowanie
        body.Children.Add(Header(L.T("Co wolno?")));
        var accessRow = new StackPanel { Orientation = Orientation.Horizontal };
        _readOnly = new RadioButton { Content = L.T("Tylko odczyt"), GroupName = "access", IsChecked = src.ReadOnly && !src.UploadOnly, Margin = new Thickness(0, 0, 18, 0) };
        _readWrite = new RadioButton { Content = L.T("Odczyt i zapis"), GroupName = "access", IsChecked = !src.ReadOnly && !src.UploadOnly, Margin = new Thickness(0, 0, 18, 0), ToolTip = L.T("Inni mogą dodawać, zmieniać i usuwać pliki w tym folderze") };
        // Tylko strona HTTPS z hasłem: inni wysyłają pliki, ale nie widzą zawartości folderu.
        _uploadOnly = new RadioButton { Content = L.T("Tylko wysyłanie do mnie"), GroupName = "access", IsChecked = src.UploadOnly, ToolTip = L.T("Inni mogą tylko wrzucać pliki, bez przeglądania i pobierania. Plik o zajętej nazwie dostaje dopisek (2).") };
        accessRow.Children.Add(_readOnly);
        accessRow.Children.Add(_readWrite);
        accessRow.Children.Add(_uploadOnly);
        body.Children.Add(accessRow);
        _accessWhy = Steady.Lines(Label("", secondary: true, size: 12), 1); // powód szarej opcji widać, nie tylko w dymku
        _accessWhy.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(_accessWhy);

        body.Children.Add(Header(L.T("Logowanie")));
        var loginRow = new StackPanel { Orientation = Orientation.Horizontal };
        bool separate = src.Login == ShareLogin.Password && src.SeparateAccount && src.Protocol == ShareProtocol.Smb;
        _loginPassword = new RadioButton { Content = L.T("Użytkownik i hasło"), GroupName = "login", IsChecked = src.Login == ShareLogin.Password && !separate, Margin = new Thickness(0, 0, 18, 0) };
        // SMB: osobne konto do udziałów (kreator) - inni nie poznają nazwy ani hasła konta Windows.
        _loginSeparate = new RadioButton { Content = L.T("Osobne konto do udziałów"), GroupName = "login", IsChecked = separate, ToolTip = L.T("Kreator założy lokalne konto tylko do udziałów - nie zdradzasz nazwy ani hasła swojego konta Windows") };
        _loginGuest = new RadioButton { Content = L.T("Gość bez hasła (tylko odczyt)"), GroupName = "login", IsChecked = src.Login == ShareLogin.Guest, Margin = new Thickness(0, 0, 18, 0), ToolTip = L.T("Każdy w sieci lokalnej może przeglądać i pobierać pliki") };
        _loginPassword.Checked += (_, _) => Update();
        _loginSeparate.Checked += (_, _) => Update();
        _loginGuest.Checked += (_, _) => Update();
        _loginPassword.MinWidth = 200; // podpis zmienia się przy udziale Windows, sąsiedzi stoją
        _separateSlot = new Slot(_loginSeparate);
        loginRow.Children.Add(_loginPassword);
        loginRow.Children.Add(_loginGuest);
        loginRow.Children.Add(_separateSlot); // na końcu: schowane nie robi dziury między pozostałymi
        body.Children.Add(loginRow);
        _smbHelp = Steady.Lines(Label("", secondary: true, size: 13), 5);
        _smbHelp.Margin = new Thickness(0, 8, 0, 0);
        _smbBlock.Children.Add(_smbHelp);

        _user.Text = src.User;
        _passwordBlock.Children.Add(Pieces.FormRow(L.T("Użytkownik:"), label, _user));
        var gen = new Button { Content = L.T("Losuj nowe") };
        gen.Click += (_, _) => _password.Text = SharePasswords.Generate();
        _password.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _password.Text = ShareEdit.InitialPassword(share, isNew, currentPassword);
        _password.ToolTip = L.T("Zapisane w magazynie haseł systemu, nie w ustawieniach programu");
        _passwordBlock.Children.Add(Pieces.FormRow(L.T("Hasło:"), label, _password, gen, Pieces.CopyButton(() => _password.Text)));
        if (_password.Text.Length == 0)
        {
            var kept = Label(L.T("Nie udało się odczytać dotychczasowego hasła (zablokowany magazyn haseł). Puste pole zostawia je bez zmian."), secondary: true, size: 12);
            kept.Margin = new Thickness(0, 6, 0, 0);
            _passwordBlock.Children.Add(kept);
        }
        _login = new Variants(_passwordBlock, _smbBlock);
        _passwordBlock.VerticalAlignment = _smbBlock.VerticalAlignment = VerticalAlignment.Top;
        body.Children.Add(_login);

        // --- port i start
        _port.Text = src.Port > 0 ? src.Port.ToString() : "";
        _auto.Content = L.T("Uruchamiaj razem z Explorer3000");
        _auto.IsChecked = src.AutoStart;
        _auto.Margin = new Thickness(18, 0, 0, 0);
        _auto.VerticalAlignment = VerticalAlignment.Center;
        _auto.ToolTip = L.T("Domyślnie wyłączone: udostępnienie startuje dopiero po kliknięciu");
        body.Children.Add(Pieces.FormRow(L.T("Port:"), label, new StackPanel { Orientation = Orientation.Horizontal, Children = { _port, _auto } }));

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

    ShareProtocol Protocol => _ways.FirstOrDefault(x => x.Button.IsChecked == true).Protocol;

    static TextBlock Header(string text)
    {
        var t = Label(text);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 14, 0, 6);
        return t;
    }

    void Update()
    {
        if (_lifetime == null || _readWrite == null || _uploadOnly == null || _login == null || _separateSlot == null || _port == null) return;
        _lifetime.Text = ShareEdit.Lifetime(Protocol);
        bool guest = _loginGuest.IsChecked == true;
        Pieces.Enable(_readWrite, !guest, L.T("Gość bez hasła może tylko czytać."));
        if (guest) _readOnly.IsChecked = true;
        bool dropOk = !guest && Protocol == ShareProtocol.Https;
        var dropWhy = L.T("„Tylko wysyłanie do mnie” działa w przeglądarce i z hasłem.");
        Pieces.Enable(_uploadOnly, dropOk, dropWhy);
        if (!dropOk && _uploadOnly.IsChecked == true) _readOnly.IsChecked = true;
        _accessWhy.Text = guest ? L.T("Gość bez hasła może tylko czytać.") : dropOk ? "" : dropWhy;
        bool smb = Protocol == ShareProtocol.Smb;
        // Osobne konto tylko przy SMB; przy innym sposobie zaznaczone przechodzi na „Użytkownik i hasło”.
        _separateSlot.Shown = smb;
        if (!smb && _loginSeparate.IsChecked == true) _loginPassword.IsChecked = true;
        _loginPassword.Content = smb ? L.T("Konto tego komputera") : L.T("Użytkownik i hasło"); // układ: MinWidth mieści dłuższy napis
        var preview = Result.Clone();
        preview.SeparateAccount = _loginSeparate.IsChecked == true;
        _smbHelp.Text = smb && !guest && ShareManager.System is { } sys ? sys.LoginHelp(preview) : "";
        // SMB: logowanie kontem systemu (hasło programu nie ma tu zastosowania).
        _login.Show(smb ? _smbBlock : guest ? null : _passwordBlock);
        _port.PlaceholderText = L.T($"domyślny {SharedFolder.DefaultPort(Protocol)}");
        Pieces.Enable(_port, !smb, L.T("Udział Windows ma zawsze te same porty."));
    }

    void Save(bool startNow)
    {
        int port = 0;
        var portText = _port.Text.Trim();
        if (portText.Length > 0 && !int.TryParse(portText, out port))
        {
            Status.Error(L.T("Port to liczba, np. 2121 (puste = domyślny)."));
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
            Status.Error(err);
            return;
        }
        Result = s;
        Password = ownPassword && _password.Text.Length > 0 && (_isNew || _password.Text != _oldPassword) ? _password.Text : null;
        StartNow = startNow;
        DialogResult = true;
    }
}
