using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Ui;

/// <summary>Okna serwerów (SFTP / FTP / FTPS): dodanie i edycja hosta, zaufanie kluczowi / certyfikatowi, hasło.</summary>
public static class ServerDialogs
{
    static readonly RemoteProtocol[] Protocols = { RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp };

    /// <summary>
    /// Nowy serwer (<paramref name="existing"/> null) albo edycja. Zapis do bazy hostów (wspólny format z desktopem:
    /// host z jednym sposobem „Pliki”), hasło do magazynu (Android Keystore). True - zapisano.
    /// </summary>
    public static async Task<bool> EditAsync(HostEntry? existing)
    {
        var method = existing == null ? null : HostEdit.FileMethods(existing).Select(x => x.Method).FirstOrDefault();
        var old = method?.Connection;

        var name = new TextBox { Text = existing?.Name ?? "", PlaceholderText = L.T("np. NAS w domu") };
        var protocol = new ComboBox
        {
            ItemsSource = new[] { L.T("SFTP (SSH)"), L.T("FTPS (FTP z TLS)"), L.T("FTP - bez szyfrowania") },
            SelectedIndex = old == null ? 0 : Array.IndexOf(Protocols, old.Protocol),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var address = new TextBox { Text = old?.Host ?? existing?.Address ?? "", PlaceholderText = L.T("adres albo nazwa, np. 192.168.1.10") };
        var port = new TextBox { Text = (old?.Port ?? 22).ToString() };
        var user = new TextBox { Text = old?.User ?? existing?.User ?? "" };
        var password = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = old != null && Remote.Secrets?.Exists(old.CredentialTarget) == true ? L.T("zapisane - zostaw puste, żeby nie zmieniać") : "",
        };
        var start = new TextBox { Text = old?.StartPath ?? "", PlaceholderText = L.T("puste = folder domowy") };

        // Zmiana protokołu: domyślny port, jeśli użytkownik go nie zmieniał.
        protocol.SelectionChanged += (_, _) =>
        {
            if (protocol.SelectedIndex < 0) return;
            var p = Protocols[protocol.SelectedIndex];
            if (port.Text is "22" or "21" or "990" or "") port.Text = RemoteConnection.DefaultPort(p, false).ToString();
        };

        var form = new StackPanel { Spacing = 6 };
        void Field(string label, Control c)
        {
            form.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0) });
            form.Children.Add(c);
        }
        Field(L.T("Nazwa (opcjonalnie)"), name);
        Field(L.T("Protokół"), protocol);
        Field(L.T("Adres serwera"), address);
        Field(L.T("Port"), port);
        Field(L.T("Użytkownik (FTP: puste = anonimowo)"), user);
        Field(L.T("Hasło"), password);
        Field(L.T("Folder startowy"), start);

        string? Validate(int _)
        {
            if (string.IsNullOrWhiteSpace(address.Text)) return L.T("Podaj adres serwera.");
            if (!int.TryParse(port.Text, out var p) || p is < 1 or > 65535) return L.T("Port to liczba od 1 do 65535.");
            if (protocol.SelectedIndex == 0 && string.IsNullOrWhiteSpace(user.Text)) return L.T("SFTP wymaga nazwy użytkownika.");
            return null;
        }

        int r = await Dialogs.ShowAsync(existing == null ? L.T("Nowy serwer") : L.T("Serwer"), form,
            new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Zapisz"), true) }, Validate);
        if (r != 1) return false;

        var proto = Protocols[Math.Max(0, protocol.SelectedIndex)];
        var host = address.Text!.Trim();
        var login = (user.Text ?? "").Trim();
        int portNo = int.Parse(port.Text!);
        var startPath = string.IsNullOrWhiteSpace(start.Text) ? "" : RemotePath.Normalize(start.Text.Trim());
        var oldTarget = old?.CredentialTarget;
        if (old != null) Remote.Disconnect(old);

        RemoteConnection? saved = null;
        App.Hosts.Update(db =>
        {
            var h = existing ?? new HostEntry();
            h.Name = (name.Text ?? "").Trim();
            h.Address = host;
            h.User = login;
            var m = method ?? new HostMethod { Kind = HostMethodKind.Files };
            var c = m.Connection ?? new RemoteConnection();
            // Inny serwer = inny klucz / certyfikat: zapomnij potwierdzone.
            if (c.Host != host || c.Port != portNo || c.Protocol != proto)
            {
                c.HostKeyAlgorithm = c.HostKeySha256 = c.CertificateSha256 = c.KeyExchange = null;
            }
            c.Name = h.Name;
            c.Protocol = proto;
            c.Host = host;
            c.Port = portNo;
            c.User = proto != RemoteProtocol.Sftp && login.Length == 0 ? "anonymous" : login;
            c.Auth = proto != RemoteProtocol.Sftp && login.Length == 0 ? RemoteAuth.Anonymous : RemoteAuth.Password;
            c.FtpsImplicit = proto == RemoteProtocol.Ftps && portNo == 990;
            c.StartPath = startPath;
            m.Connection = c;
            if (method == null) h.Methods.Add(m);
            if (existing == null) db.Hosts.Add(h);
            saved = c;
        });

        if (saved != null && Remote.Secrets is { } secrets)
        {
            if (oldTarget != null && oldTarget != saved.CredentialTarget) secrets.Delete(oldTarget);
            if (!string.IsNullOrEmpty(password.Text) && saved.Auth == RemoteAuth.Password)
                secrets.Set(saved.CredentialTarget, saved.User, password.Text);
        }
        return true;
    }

    /// <summary>Nazwa serwera jak na liście: własna nazwa albo użytkownik@adres.</summary>
    public static string Label(HostEntry host) =>
        !string.IsNullOrWhiteSpace(host.Name) ? host.Name
        : HostEdit.FileMethods(host).Select(x => x.Connection.DisplayName).FirstOrDefault() ?? host.Address;

    /// <summary>Usunięcie serwera z bazy razem z zapisanym hasłem.</summary>
    public static async Task<bool> DeleteAsync(HostEntry host)
    {
        var label = Label(host);
        if (!await Dialogs.ConfirmAsync(L.T("Usunąć serwer?"), L.T($"„{label}” zniknie z listy razem z zapisanym hasłem. Pliki na serwerze zostają."), L.T("Usuń")))
            return false;
        foreach (var (_, c) in HostEdit.FileMethods(host))
        {
            Remote.Disconnect(c);
            try { Remote.Secrets?.Delete(c.CredentialTarget); } catch { }
        }
        App.Hosts.Update(db => db.Hosts.RemoveAll(h => h.Id == host.Id));
        return true;
    }

    public static Task<bool> TrustHostKeyAsync(HostKeyQuestion q) =>
        Dialogs.ConfirmAsync(L.T("Nowy serwer"),
            L.T($"Pierwsze połączenie z {q.Connection.Host}. Odcisk klucza serwera ({q.Algorithm}):\n\n{q.Sha256}\n\nPołączyć i zapamiętać ten klucz? Jeśli serwer kiedyś pokaże inny, połączenie zostanie zablokowane."),
            L.T("Ufaj i połącz"));

    public static Task<bool> TrustCertificateAsync(CertificateQuestion q) =>
        Dialogs.ConfirmAsync(L.T("Certyfikat bez zaufania"),
            L.T($"Serwer {q.Connection.Host} przedstawił certyfikat, któremu system nie ufa: {q.Problem}\n\nDla: {q.Subject}\nWystawca: {q.Issuer}\nWażny: {q.NotBefore:d} - {q.NotAfter:d}\nOdcisk SHA-256:\n{q.Sha256}\n\nZaufać temu certyfikatowi i go zapamiętać?"),
            L.T("Ufaj i połącz"));

    public static async Task<SecretAnswer?> AskSecretAsync(SecretQuestion q)
    {
        var box = new TextBox { PasswordChar = '•' };
        Dialogs.FocusOnShow(box, 0);
        var remember = new CheckBox { Content = L.T("Zapamiętaj hasło"), IsChecked = true, IsVisible = q.CanRemember };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Dialogs.Text(q.ForKey
            ? L.T($"Hasło do klucza dla {q.Connection.DisplayName}")
            : L.T($"Hasło dla {q.Connection.User}@{q.Connection.Host}")));
        if (q.Error != null) body.Children.Add(new TextBlock { Text = q.Error, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        body.Children.Add(box);
        body.Children.Add(remember);
        int r = await Dialogs.ShowAsync(L.T("Hasło"), body, new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Połącz"), true) });
        return r == 1 ? new SecretAnswer(box.Text ?? "", remember.IsChecked == true) : null;
    }
}
