using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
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

/// <summary>
/// Klucz serwera do potwierdzenia: pierwsze połączenie (odcisk do porównania, np. z `ssh-keygen -lf`) albo klucz inny
/// niż zapamiętany - wtedy ostrzeżenie, stary i nowy odcisk, a zgoda dopiero po zaznaczeniu pola.
/// </summary>
public sealed class HostKeyDialog : DialogBase
{
    public HostKeyDialog(HostKeyQuestion q) : base(q.Changed ? L.T("Klucz serwera się zmienił") : L.T("Nieznany serwer"), 620)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var mono = new FontFamily("Cascadia Mono, Consolas");
        if (q.Changed)
        {
            var warn = Label(L.T($"UWAGA: serwer {q.Where} pokazuje inny klucz niż zapamiętany. To może oznaczać podsłuch połączenia (atak „man in the middle”) albo przeinstalowany serwer."));
            warn.Foreground = Look.Error;
            warn.FontWeight = FontWeights.SemiBold;
            body.Children.Add(warn);
            body.Children.Add(Label(L.T("Zapamiętany klucz (SHA256):"), secondary: true, size: 12));
            body.Children.Add(new TextBox { Text = string.Join("\n", q.Previous!), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = mono, Margin = new Thickness(0, 4, 0, 8) });
            body.Children.Add(Label(L.T("Nowy klucz serwera:"), secondary: true, size: 12));
        }
        else body.Children.Add(Label(L.T($"Łączysz się pierwszy raz z {q.Where}. Sprawdź, czy odcisk klucza zgadza się z kluczem serwera, zanim mu zaufasz.")));
        var fp = new TextBox
        {
            Text = $"{q.Algorithm}\n{q.Sha256}", IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = mono, Margin = new Thickness(0, q.Changed ? 4 : 12, 0, 8),
        };
        body.Children.Add(fp);
        body.Children.Add(Label(L.T("Na serwerze: ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub (albo _rsa_, _ecdsa_).") + " "
            + (q.KnownHostsFile != null
                ? L.T($"Po zaufaniu klucz trafi do {q.KnownHostsFile} (tak jak w ssh) i do programu; jeśli serwer kiedyś pokaże inny klucz, program znów zapyta.")
                : L.T("Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny klucz, program znów zapyta.")), secondary: true, size: 12));
        if (!q.Changed)
        {
            body.Children.Add(RemoteUi.Footer(L.T("Ufam, połącz"), () => DialogResult = true));
            SetBody(body);
            return;
        }
        // Zmieniony klucz: domyślnie „Anuluj”, zgoda dopiero po zaznaczeniu, że sprawdzono nowy odcisk.
        var understood = new CheckBox { Content = L.T("Sprawdziłem nowy odcisk na serwerze i chcę zastąpić stary klucz"), Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(understood);
        var replace = new Button { Content = L.T("Zastąp klucz i połącz"), IsEnabled = false, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        replace.Click += (_, _) => DialogResult = true;
        understood.Checked += (_, _) => replace.IsEnabled = true;
        understood.Unchecked += (_, _) => replace.IsEnabled = false;
        var cancel = new Wpf.Ui.Controls.Button { Content = L.T("Anuluj"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsCancel = true, IsDefault = true, MinWidth = 90 };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        footer.Children.Add(replace);
        footer.Children.Add(cancel);
        body.Children.Add(footer);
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
                : L.T("Nie pamiętasz hasła do klucza? Anuluj, a potem prawy klik na hoście (sekcja „Hosty”) → „Klucze SSH…” → „Przełącz na hasło konta…”."),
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
