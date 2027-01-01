using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Wspólne kawałki okien połączeń: siatka „etykieta: pole” i stopka z przyciskami.</summary>
static class RemoteUi
{
    public static Grid Form(out Action<string, FrameworkElement, FrameworkElement?> row, double label = 140)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(label) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row = (name, control, extra) =>
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 5, 10, 5) };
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
            else Grid.SetColumnSpan(control, 2); // pole bez przycisku obok sięga prawej krawędzi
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

/// <summary>
/// „Czy to na pewno Twój serwer?”: to samo okno dla serwera SSH i certyfikatu. Mówi, kiedy wystarczy kliknąć, a kiedy trzeba
/// najpierw porównać odcisk. Jak go odczytać na serwerze i szczegóły techniczne są pod „?”. Linux: <c>TrustWindow</c>.
/// </summary>
public sealed class TrustDialog : DialogBase
{
    /// <param name="why">Co się stanie po zaufaniu.</param>
    /// <param name="problem">Dlaczego system pyta (certyfikat); null = po prostu nowy serwer.</param>
    TrustDialog(string server, string why, string? problem, string fingerprint, string help) : base(L.T($"Pierwsze połączenie z {server}"), 620)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Pieces.Text(L.T("Czy to na pewno Twój serwer?"), 16, bold: true));
        foreach (var text in new[] { why, problem })
        {
            if (text == null) continue;
            var t = Label(text, size: 13);
            t.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(t);
        }

        var cases = new Grid { Margin = new Thickness(0, 14, 0, 14) };
        cases.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        cases.ColumnDefinitions.Add(new ColumnDefinition());
        void Case(string when, string what)
        {
            var margin = new Thickness(0, cases.RowDefinitions.Count > 0 ? 8 : 0, 0, 0);
            cases.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock left = Pieces.Text(when, 13, bold: true), right = Pieces.Text(what, 13);
            Grid.SetColumn(right, 1);
            foreach (var t in new[] { left, right })
            {
                t.Margin = margin;
                Grid.SetRow(t, cases.RowDefinitions.Count - 1);
                cases.Children.Add(t); // układ: przy budowaniu okna, przed pokazaniem
            }
        }
        Case(L.T("Twój komputer, sieć domowa"), L.T("Zwykle wystarczy połączyć."));
        Case(L.T("Przez internet albo cudzy serwer"), L.T("Najpierw porównaj odcisk z tym, który poda właściciel."));
        body.Children.Add(cases);

        var box = Pieces.Fingerprint(fingerprint, 13);
        box.VerticalContentAlignment = VerticalAlignment.Center;
        var copy = Pieces.CopyButton(() => fingerprint);
        var how = new HelpMark(L.T("Jak odczytać odcisk na serwerze?"), help);
        copy.VerticalAlignment = how.VerticalAlignment = VerticalAlignment.Top;
        copy.Height = how.Height = 34;
        body.Children.Add(Pieces.FormRow(L.T("Odcisk"), 70, box, copy, how));

        body.Children.Add(Buttons(Primary(L.T("Ufam, połącz"), () => DialogResult = true), Cancel()));
        SetBody(body);
    }

    /// <summary>Klucz serwera: pierwsze połączenie albo klucz inny niż zapamiętany.</summary>
    public static DialogBase For(HostKeyQuestion q) => q.Changed ? new HostKeyChangedDialog(q)
        : new TrustDialog(q.Connection.Host, TrustText.Server(q), null, q.Sha256, TrustText.ServerHelp(q));

    /// <summary>FTPS i WebDAV: certyfikat, któremu system nie ufa (np. samopodpisany na NAS-ie).</summary>
    public static DialogBase For(CertificateQuestion q) =>
        new TrustDialog(q.Connection.Host, TrustText.Certificate(q), TrustText.CertificateProblem(q), "SHA256:" + q.Sha256, TrustText.CertificateHelp(q));
}

/// <summary>Klucz serwera inny niż zapamiętany: ostrzeżenie, stary i nowy odcisk, a zgoda dopiero po zaznaczeniu pola.</summary>
public sealed class HostKeyChangedDialog : DialogBase
{
    public HostKeyChangedDialog(HostKeyQuestion q) : base(L.T("Klucz serwera się zmienił"), 620)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var warn = Pieces.Text(L.T($"UWAGA: serwer {q.Where} pokazuje inny klucz niż zapamiętany. To może oznaczać podsłuch połączenia (atak „man in the middle”) albo przeinstalowany serwer."), bold: true, color: Look.Error);
        warn.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(warn);
        void Print(string title, string text)
        {
            body.Children.Add(Label(title, secondary: true, size: 12));
            var box = Pieces.Fingerprint(text, 13);
            box.Margin = new Thickness(0, 4, 0, 8);
            body.Children.Add(box);
        }
        Print(L.T("Zapamiętany klucz (SHA256):"), string.Join("\n", q.Previous!));
        Print(L.T("Nowy klucz serwera:"), $"{q.Algorithm}\n{q.Sha256}");
        body.Children.Add(Label(TrustText.ServerHelp(q), secondary: true, size: 12));
        // Domyślnie „Anuluj”, zgoda dopiero po zaznaczeniu, że sprawdzono nowy odcisk.
        var understood = new CheckBox { Content = L.T("Sprawdziłem nowy odcisk na serwerze i chcę zastąpić stary klucz"), Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(understood);
        var replace = Button(L.T("Zastąp klucz i połącz"), () => DialogResult = true);
        void Allow() => Pieces.Enable(replace, understood.IsChecked == true, L.T("Najpierw porównaj odcisk z serwerem i zaznacz pole nad przyciskami."));
        Allow();
        understood.Checked += (_, _) => Allow();
        understood.Unchecked += (_, _) => Allow();
        var cancel = Primary(L.T("Anuluj"), () => DialogResult = false);
        cancel.IsCancel = true;
        body.Children.Add(Buttons(replace, cancel));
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

    public SecretDialog(SecretQuestion q) : base(q.ForKey ? L.T("Hasło do klucza") : L.T("Hasło"), 640)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var c = q.Connection;
        if (App.Hosts?.IsEncrypted == true) _remember.Content = L.T("Zapamiętaj w bazie hostów (zaszyfrowanej hasłem głównym)");
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(q.ForKey
            ? L.T($"Hasło do klucza {Path.GetFileName(q.KeyPath)} ({c.User}@{c.Host})")
            : L.T($"Hasło dla {c.User}@{c.Host}")));
        if (q.Error != null)
        {
            var err = Label(q.Error, size: 12);
            err.Foreground = Look.Error;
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
            var hint = Label(!q.CanRemember
                ? L.T("Hasło klucza zostaje tylko na czas tego połączenia. Żeby nie wpisywać go za każdym razem, dodaj klucz do agenta SSH (ssh-add) - wtedy program użyje go bez pytania. „Anuluj” pomija ten klucz.")
                : L.T("Nie pamiętasz hasła do klucza? Anuluj, a potem prawy klik na hoście (sekcja „Hosty”) → „Klucze SSH…” → „Więcej ▾” → „Przełącz … na hasło konta…”."),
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
