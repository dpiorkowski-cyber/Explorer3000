using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Kreator osobnego konta do udziałów SMB (Windows): nazwa (domyślnie „udzialy”), hasło (losowe albo własne, zapamiętane
/// w magazynie haseł), jedno okno administratora (<see cref="WindowsSmb.SetupAccount"/>). Z innych komputerów loguje się
/// tym kontem - nazwa i hasło konta Windows właściciela nie wychodzą poza komputer.
/// </summary>
public sealed class ShareAccountDialog : DialogBase
{
    /// <summary>Nazwa ustawionego konta i jego hasło (po „Utwórz konto”).</summary>
    public string? Account { get; private set; }
    public string? Password { get; private set; }

    readonly TextBox _name = new(), _password = new();
    readonly CheckBox _remember = new();
    readonly Button _ok;
    readonly string? _oldName, _saved;
    bool _busy;

    public ShareAccountDialog(string? savedPassword)
        : base(L.T("Osobne konto do udziałów SMB"), 600)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        StatusLines = 3;
        Status.Clear(); // błąd i postęp zakładania konta
        _oldName = WindowsSmb.SeparateAccountName;
        _saved = _oldName != null ? savedPassword : null;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Wrap(L.T("Inne komputery i telefony będą logować się do udziałów tym kontem zamiast Twoim kontem Windows - jego nazwa i hasło nie wychodzą poza ten komputer. Konto służy tylko do udziałów: nie zaloguje się przy tym komputerze i nie pokazuje się na ekranie logowania.")));
        body.Children.Add(Wrap(L.T("Explorer3000 założy je jednym oknem administratora."), secondary: true));

        body.Children.Add(Caption(L.T("Nazwa konta")));
        _name.Text = _oldName ?? SmbNames.DefaultShareAccount;
        _name.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        body.Children.Add(_name);

        var passHead = new StackPanel { Orientation = Orientation.Horizontal };
        passHead.Children.Add(Caption(L.T("Hasło")));
        if (_saved != null)
        {
            // Hasło już ustawione: zielony znak, pole zostaje do zmiany.
            var set = Label("✓ " + L.T("Już ustawione"), size: 13);
            set.FontWeight = FontWeights.SemiBold;
            set.Foreground = Look.Ok;
            set.Margin = new Thickness(10, 12, 0, 4);
            passHead.Children.Add(set);
        }
        else
        {
            var hint = Caption(L.T("(co najmniej 8 znaków; losowe można skopiować i wysłać)"));
            hint.Margin = new Thickness(6, 12, 0, 4);
            passHead.Children.Add(hint);
        }
        body.Children.Add(passHead);
        var passRow = new DockPanel();
        var copy = Pieces.CopyButton(() => _password.Text);
        copy.Margin = new Thickness(6, 0, 0, 0);
        var gen = new Button { Content = L.T("Losuj nowe"), Margin = new Thickness(6, 0, 0, 0) };
        gen.Click += (_, _) => _password.Text = SharePasswords.Generate();
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(gen, Dock.Right);
        passRow.Children.Add(copy);
        passRow.Children.Add(gen);
        _password.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        _password.Text = _saved ?? SharePasswords.Generate();
        passRow.Children.Add(_password);
        body.Children.Add(passRow);

        _remember.Content = L.T("Zapamiętaj hasło w Explorer3000 (szczegóły udziału pokażą je i skopiują)");
        _remember.IsChecked = true;
        _remember.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_remember);

        // Zmiana hasła istniejącego konta: podłączone komputery próbują dalej starym i Windows blokuje konto.
        if (_oldName != null)
        {
            var note = Wrap(L.T("Po zmianie hasła połączone komputery zostaną rozłączone - połącz je ponownie z nowym hasłem. Komputer, który dalej próbuje starym, zablokuje konto na ok. 10 minut (Windows blokuje po 10 złych próbach; szczegóły udziału pokażą wtedy „Odblokuj”)."), secondary: true);
            note.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(note);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        _ok = new Button { Content = _oldName == null ? L.T("Utwórz konto (administrator)") : L.T("Zapisz (administrator)"), MinWidth = 160, IsDefault = true };
        _ok.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _ok.Foreground = Look.OnAccent;
        _ok.Click += async (_, _) => await SaveAsync();
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        SetBody(body);
        // Konto zakłada się w tle: zamknięte okno (Esc) kończyło się błędem przy DialogResult, a program uznawał,
        // że konta nie ma.
        Closing += (_, e) => e.Cancel = _busy;
    }

    static TextBlock Wrap(string text, bool secondary = false)
    {
        var t = Label(text, secondary: secondary, size: 13);
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(0, 0, 0, 8);
        return t;
    }

    static TextBlock Caption(string text)
    {
        var t = Label(text, secondary: true, size: 13);
        t.Margin = new Thickness(0, 12, 0, 4);
        return t;
    }

    async Task SaveAsync()
    {
        var name = _name.Text.Trim().ToLowerInvariant();
        var p = _password.Text;
        // Windows: nazwa konta najwyżej 20 znaków.
        var err = SmbNames.LoginNameError(name, 20)
            ?? (p.Length < 8 ? L.T("Hasło musi mieć co najmniej 8 znaków.") : null)
            ?? (string.Equals(name, Environment.UserName, StringComparison.OrdinalIgnoreCase) ? L.T("To nazwa Twojego konta - wybierz inną.") : null);
        if (err != null)
        {
            Status.Error(err);
            return;
        }
        Pieces.Enable(_ok, false, L.T("Zakładanie konta do udziałów…"));
        _busy = true;
        Status.Info(L.T("Zakładam konto do udziałów. Windows może zapytać o hasło administratora."));
        App.Ops.Status(L.T("Zakładanie konta do udziałów…"));
        // Zmiana hasła albo nazwy: połączone komputery rozłączone, żeby nie wchodziły dalej starymi danymi.
        bool changed = _saved == null || p != _saved || name != _oldName;
        try
        {
            await Task.Run(() => WindowsSmb.SetupAccount(name, _oldName, p, changed));
        }
        catch (Exception ex)
        {
            Status.Error(ex.Message);
            Pieces.Enable(_ok, true, "");
            _busy = false;
            App.Ops.Status("");
            return;
        }
        App.Ops.Status("");
        App.Config.SambaLogin = name;
        App.Ops.SaveConfig();
        if (_remember.IsChecked == true)
        {
            while (true)
            {
                try
                {
                    await Task.Run(() => ShareManager.SetSambaPassword(p));
                    break;
                }
                catch (Exception ex)
                {
                    if (!ChoiceDialog.Retry(this, Title, L.T("Konto jest gotowe, ale programowi nie udało się zapamiętać hasła.") + "\n\n" + SystemMessages.Explain(ex.Message))) break;
                }
            }
        }
        Account = name;
        Password = p;
        _busy = false;
        DialogResult = true;
    }
}
