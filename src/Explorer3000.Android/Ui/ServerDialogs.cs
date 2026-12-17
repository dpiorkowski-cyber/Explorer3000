using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Android.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Ui;

/// <summary>Okna serwerów (SFTP / FTP / FTPS / WebDAV / SMB): dodanie i edycja hosta, zaufanie kluczowi / certyfikatowi, hasło.</summary>
public static class ServerDialogs
{
    // Każdy rodzaj z bazy hostów musi tu być: inaczej edycja (indeks -1) zapisałaby serwer jako SFTP.
    static readonly RemoteProtocol[] Protocols =
        { RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp, RemoteProtocol.WebDav, RemoteProtocol.WebDavHttp, RemoteProtocol.Smb };

    /// <summary>
    /// Nowy serwer (<paramref name="existing"/> null) albo edycja. Zapis do bazy hostów (wspólny format z desktopem:
    /// host z jednym sposobem „Pliki” albo „Udział sieciowy (SMB)”), hasło do magazynu (Android Keystore). True - zapisano.
    /// </summary>
    public static async Task<bool> EditAsync(HostEntry? existing)
    {
        var (method, old) = existing == null ? default : PhoneServers.Of(existing).FirstOrDefault();
        bool oldAnonymous = old?.Auth == RemoteAuth.Anonymous;

        var name = new TextBox { Text = existing?.Name ?? "", PlaceholderText = L.T("np. NAS w domu") };
        var protocol = new ComboBox
        {
            ItemsSource = new[]
            {
                L.T("SFTP (SSH)"), L.T("FTPS (FTP z TLS)"), L.T("FTP - bez szyfrowania"),
                L.T("WebDAV (HTTPS - Nextcloud, Synology…)"), L.T("WebDAV po HTTP (bez szyfrowania)"), L.T("SMB (udział Windows, NAS)"),
            },
            SelectedIndex = old == null ? 0 : Array.IndexOf(Protocols, old.Protocol),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var address = new TextBox { Text = old?.Host ?? existing?.Address ?? "", PlaceholderText = L.T("adres albo nazwa, np. 192.168.1.10") };
        var port = new TextBox { Text = (old?.Port ?? 22).ToString() };
        var user = new TextBox { Text = oldAnonymous ? "" : old?.User ?? existing?.User ?? "" };
        var password = new TextBox
        {
            PasswordChar = '•',
            PlaceholderText = old != null && Remote.Secrets?.Exists(old.CredentialTarget) == true ? L.T("zapisane - zostaw puste, żeby nie zmieniać") : "",
        };
        var start = new TextBox
        {
            Text = old?.Protocol == RemoteProtocol.Smb ? old.StartPath.TrimStart('/') : old?.StartPath ?? "",
        };

        var form = new StackPanel { Spacing = 6 };
        TextBlock Field(string label, Control c)
        {
            var caption = new TextBlock { Text = label, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 4, 0, 0), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            form.Children.Add(caption);
            form.Children.Add(c);
            return caption;
        }
        Field(L.T("Nazwa (opcjonalnie)"), name);
        Field(L.T("Protokół"), protocol);
        Field(L.T("Adres serwera"), address);
        Field(L.T("Port"), port);
        Field(L.T("Użytkownik (FTP, WebDAV i SMB: puste = gość, bez logowania)"), user);
        Field(L.T("Hasło"), password);
        var startCaption = Field("", start);
        // WebDAV: gdzie wpisać ścieżkę (Nextcloud…) i ostrzeżenie dla zwykłego HTTP - te same teksty co na desktopie.
        var davHint = new TextBlock { Text = WebDavHints.PathHint, FontSize = 12, Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var httpWarning = new TextBlock { Text = WebDavHints.HttpWarning, FontSize = 12, Foreground = Avalonia.Media.Brushes.IndianRed, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        form.Children.Add(davHint);
        form.Children.Add(httpWarning);

        // SMB: zamiast folderu startowego udział (i podfolder); domowego folderu SMB nie ma.
        void ShowStart(RemoteProtocol p)
        {
            bool smb = p == RemoteProtocol.Smb;
            bool dav = RemoteConnection.IsWebDav(p);
            startCaption.Text = smb ? L.T("Udział i folder (np. dane albo dane/zdjęcia)") : L.T("Folder startowy");
            start.PlaceholderText = smb ? L.T("puste = lista udziałów") : dav ? L.T("puste = główny folder serwera") : L.T("puste = folder domowy");
            davHint.IsVisible = dav;
            httpWarning.IsVisible = p == RemoteProtocol.WebDavHttp;
        }
        ShowStart(old?.Protocol ?? RemoteProtocol.Sftp);

        // Zmiana protokołu: domyślny port, jeśli użytkownik go nie zmieniał.
        protocol.SelectionChanged += (_, _) =>
        {
            if (protocol.SelectedIndex < 0) return;
            var p = Protocols[protocol.SelectedIndex];
            if (port.Text is "22" or "21" or "990" or "445" or "443" or "80" or "") port.Text = RemoteConnection.DefaultPort(p, false).ToString();
            ShowStart(p);
        };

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
        // WebDAV: wklejony cały adres https://serwer/ścieżka zamienia się na samą ścieżkę (jak na desktopie).
        var startText = WebDavHints.StartPath(proto, start.Text);
        var startPath = startText.Length == 0 ? "" : RemotePath.Normalize(startText);
        var oldTarget = old?.CredentialTarget;
        if (old != null) Remote.Disconnect(old);

        HostEntry? savedHost = null;
        HostMethod? savedMethod = null;
        App.Hosts.Update(db =>
        {
            var h = existing ?? new HostEntry();
            h.Name = (name.Text ?? "").Trim();
            h.Address = host;
            h.User = login;
            var m = method ?? new HostMethod();
            savedHost = h;
            savedMethod = m;
            if (method == null) h.Methods.Add(m);
            if (existing == null) db.Hosts.Add(h);
            if (proto == RemoteProtocol.Smb)
            {
                // Sposób SMB jak na desktopie: udział, użytkownik hosta, port tylko inny niż 445.
                m.Kind = HostMethodKind.Smb;
                m.Connection = null;
                m.User = null;
                m.Share = startPath == "/" ? null : startPath.TrimStart('/');
                m.Port = portNo == RemoteConnection.DefaultPort(RemoteProtocol.Smb, false) ? null : portNo;
                return;
            }
            m.Kind = HostMethodKind.Files;
            m.Share = null;
            m.Port = null;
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
        });

        var saved = savedHost == null ? null
            : PhoneServers.Of(savedHost).Where(x => x.Method.Id == savedMethod!.Id).Select(x => x.Connection).FirstOrDefault();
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
        : PhoneServers.Of(host).Select(x => x.Connection.DisplayName).FirstOrDefault() ?? host.Address;

    /// <summary>Usunięcie serwera z bazy razem z zapisanym hasłem.</summary>
    public static async Task<bool> DeleteAsync(HostEntry host)
    {
        var label = Label(host);
        if (!await Dialogs.ConfirmAsync(L.T("Usunąć serwer?"), L.T($"„{label}” zniknie z listy razem z zapisanym hasłem. Pliki na serwerze zostają."), L.T("Usuń")))
            return false;
        foreach (var (_, c) in PhoneServers.Of(host))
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
