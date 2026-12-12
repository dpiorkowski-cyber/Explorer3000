using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okno dialogowe budowane w kodzie: treść + przyciski na dole.</summary>
public class DialogWindow : Window
{
    public readonly StackPanel Body = new() { Spacing = 10, Margin = new Thickness(20, 16, 20, 12) };
    public readonly StackPanel Footer = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 0, 20, 18) };

    public DialogWindow(string title, double width)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 820;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // „Zawsze na wierzchu”: okna bez właściciela (synchronizacja, raport) inaczej chowałyby się pod głównym.
        Topmost = App.Config?.AlwaysOnTop == true;
        var dock = new DockPanel();
        DockPanel.SetDock(Footer, Dock.Bottom);
        dock.Children.Add(Footer);
        dock.Children.Add(new ScrollViewer { Content = Body, MaxHeight = 700 });
        Content = dock;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(false);
        };
    }

    public Button AddButton(string text, Action onClick, bool primary = false)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (primary)
        {
            b.Classes.Add("accent");
            b.IsDefault = true;
        }
        b.Click += (_, _) => onClick();
        Footer.Children.Add(b);
        return b;
    }
}

public static class Dialogs
{
    public static async Task<bool> Confirm(Window owner, string title, string text, string yes = "Tak", string no = "Nie")
    {
        var w = new DialogWindow(title, 480);
        AddText(w, text);
        var yesBtn = new Button { Content = yes, MinWidth = 90 };
        var noBtn = new Button { Content = no, MinWidth = 90, IsDefault = true };
        yesBtn.Classes.Add("accent");
        yesBtn.Click += (_, _) => w.Close(true);
        noBtn.Click += (_, _) => w.Close(false);
        w.Footer.Children.Add(yesBtn);
        w.Footer.Children.Add(noBtn);
        return await w.ShowDialog<bool>(owner);
    }

    /// <summary>Kilka przycisków; zwraca indeks wybranego albo -1 (Esc / zamknięcie).</summary>
    public static async Task<int> Choose(Window owner, string title, string text, params string[] options)
    {
        var w = new DialogWindow(title, 500);
        AddText(w, text);
        int chosen = -1;
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            var b = new Button { Content = options[i], MinWidth = 90 };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) =>
            {
                chosen = index;
                w.Close(true);
            };
            w.Footer.Children.Add(b);
        }
        await w.ShowDialog<bool>(owner);
        return chosen;
    }

    // ---------------------------------------------------------- połączenia SFTP / FTP / FTPS

    static Grid Form(out Action<string, Control, Control?> row)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*,Auto") };
        row = (label, control, extra) =>
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4), Opacity = 0.75 };
            control.Margin = new Thickness(0, 3);
            Grid.SetRow(l, r);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            if (extra != null)
            {
                extra.Margin = new Thickness(6, 3, 0, 3);
                Grid.SetRow(extra, r);
                Grid.SetColumn(extra, 2);
                grid.Children.Add(extra);
            }
        };
        return grid;
    }

    /// <summary>Nowe albo edytowane połączenie (SFTP, FTPS, FTP); null = anulowano. Hasła tu nie ma: pyta o nie pierwsze połączenie.</summary>
    public static async Task<RemoteConnection?> EditConnection(Window owner, RemoteConnection connection, bool isNew)
    {
        var c = connection.Clone();
        var w = new DialogWindow(isNew ? "Nowe połączenie z serwerem" : "Połączenie z serwerem", 560);
        RemoteProtocol[] protocols = [RemoteProtocol.Sftp, RemoteProtocol.Ftps, RemoteProtocol.Ftp];
        var name = new TextBox { Text = c.Name };
        var protocol = new ComboBox
        {
            ItemsSource = new[] { "SFTP (SSH)", "FTPS (FTP z szyfrowaniem TLS)", "FTP (bez szyfrowania)" },
            SelectedIndex = Array.IndexOf(protocols, c.Protocol), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var implicitTls = new CheckBox { Content = "FTPS niejawne (TLS od razu, zwykle port 990)", IsChecked = c.FtpsImplicit, Margin = new Thickness(0, 4, 0, 0) };
        var host = new TextBox { Text = c.Host };
        var port = new TextBox { Text = c.Port.ToString(), Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var user = new TextBox { Text = c.User };
        // Pozycje w kolejności RemoteAuth: hasło, klucz (tylko SFTP), anonimowo (tylko FTP/FTPS).
        var authItems = new[] { new ComboBoxItem { Content = "Hasło" }, new ComboBoxItem { Content = "Klucz prywatny (plik)" }, new ComboBoxItem { Content = "Anonimowo (bez hasła)" } };
        var auth = new ComboBox { ItemsSource = authItems, SelectedIndex = (int)c.Auth, HorizontalAlignment = HorizontalAlignment.Stretch };
        var key = new TextBox { Text = c.KeyPath ?? "" };
        var browse = new Button { Content = "Przeglądaj…" };
        var keysButton = new Button { Content = "Klucze…", Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(keysButton, "Klucze SSH: nowy, import, eksport, instalacja na serwerze");
        var keyButtons = new StackPanel { Orientation = Orientation.Horizontal };
        keyButtons.Children.Add(browse);
        keyButtons.Children.Add(keysButton);
        var start = new TextBox { Text = c.StartPath };
        var grid = Form(out var row);
        row("Nazwa", name, null);
        row("Protokół", new StackPanel { Children = { protocol, implicitTls } }, null);
        row("Serwer", host, null);
        row("Port", port, null);
        row("Użytkownik", user, null);
        row("Logowanie", auth, null);
        row("Plik klucza", key, keyButtons);
        row("Folder startowy", start, null);
        var ftpWarning = new TextBlock
        {
            Text = "FTP bez szyfrowania: hasło i pliki idą przez sieć jawnym tekstem i każdy po drodze może je odczytać. " +
                   "Jeśli serwer to umie (np. TrueNAS), wybierz FTPS albo SFTP.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.DarkOrange,
        };
        RemoteProtocol Protocol() => protocols[Math.Max(0, protocol.SelectedIndex)];

        // Port idzie za protokołem, dopóki użytkownik nie wpisał własnego.
        var portFor = (c.Protocol, c.FtpsImplicit);
        void FollowPort()
        {
            var now = (Protocol(), Protocol() == RemoteProtocol.Ftps && implicitTls.IsChecked == true);
            if ((port.Text ?? "").Trim() == RemoteConnection.DefaultPort(portFor.Item1, portFor.Item2).ToString())
                port.Text = RemoteConnection.DefaultPort(now.Item1, now.Item2).ToString();
            portFor = now;
        }
        string userBeforeAnonymous = c.Auth == RemoteAuth.Anonymous ? "" : c.User;
        void UpdateKey()
        {
            key.IsEnabled = browse.IsEnabled = auth.SelectedIndex == 1;
            // Anonimowo: użytkownik „anonymous”, bez hasła.
            bool anonymous = auth.SelectedIndex == 2;
            if (anonymous && user.IsEnabled)
            {
                if (user.Text != "anonymous") userBeforeAnonymous = user.Text ?? "";
                user.Text = "anonymous";
            }
            else if (!anonymous && !user.IsEnabled)
            {
                user.Text = userBeforeAnonymous;
            }
            user.IsEnabled = !anonymous;
        }
        void UpdateProtocol()
        {
            bool sftp = Protocol() == RemoteProtocol.Sftp;
            keysButton.IsEnabled = sftp;
            authItems[1].IsEnabled = sftp;
            authItems[2].IsEnabled = !sftp;
            if (auth.SelectedIndex < 0 || !authItems[auth.SelectedIndex].IsEnabled) auth.SelectedIndex = 0;
            implicitTls.IsVisible = Protocol() == RemoteProtocol.Ftps;
            ftpWarning.IsVisible = Protocol() == RemoteProtocol.Ftp;
        }
        protocol.SelectionChanged += (_, _) =>
        {
            UpdateProtocol();
            FollowPort();
        };
        implicitTls.IsCheckedChanged += (_, _) => FollowPort();
        auth.SelectionChanged += (_, _) => UpdateKey();
        UpdateProtocol();
        UpdateKey();
        browse.Click += async (_, _) =>
        {
            var storage = w.StorageProvider;
            var ssh = Path.Combine(KnownPaths.Profile, ".ssh");
            var opts = new FilePickerOpenOptions { Title = "Wybierz klucz prywatny" };
            if (Directory.Exists(ssh)) opts.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(ssh);
            var files = await storage.OpenFilePickerAsync(opts);
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) key.Text = p;
        };
        // Wybór klucza z listy (albo nowy / zaimportowany): ustawia logowanie kluczem i plik.
        keysButton.Click += async (_, _) =>
        {
            var current = (key.Text ?? "").Trim();
            var keys = new SshKeysWindow(App.Hosts.IsLocked ? null : App.Hosts.Database.HostOf(c)?.Id, pick: true, selectPath: current.Length > 0 ? current : null);
            await keys.ShowDialog<bool>(w);
            if (keys.SelectedKeyPath == null) return;
            auth.SelectedIndex = 1;
            key.Text = keys.SelectedKeyPath;
        };
        w.Body.Children.Add(grid);
        w.Body.Children.Add(ftpWarning);
        var help = new TextBlock
        {
            Text = "Hasło (albo hasło do klucza) podasz przy pierwszym połączeniu; możesz je zapamiętać w pęku kluczy systemu (Secret Service). " +
                   "Plik konfiguracji nie zawiera haseł. Folder startowy pusty = katalog domowy.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
        };
        w.Body.Children.Add(help);
        string? trusted = c.HostKeySha256 != null ? $"Zaufany klucz serwera: {c.HostKeyAlgorithm} {c.HostKeySha256}"
            : c.CertificateSha256 != null ? $"Zaufany certyfikat serwera (SHA256): {c.CertificateSha256}" : null;
        if (trusted != null)
            w.Body.Children.Add(new TextBlock { Text = trusted, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7 });
        var error = new TextBlock { Foreground = Brushes.IndianRed, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        w.Body.Children.Add(error);
        bool saved = false;
        w.AddButton("Zapisz", () =>
        {
            string h = (host.Text ?? "").Trim(), u = (user.Text ?? "").Trim();
            string? problem = h.Length == 0 || u.Length == 0 ? "Podaj serwer i użytkownika."
                : !int.TryParse((port.Text ?? "").Trim(), out int p) || p is < 1 or > 65535 ? "Port musi być liczbą od 1 do 65535."
                : auth.SelectedIndex == 1 && !File.Exists((key.Text ?? "").Trim()) ? "Wskaż istniejący plik klucza prywatnego."
                : null;
            if (problem != null)
            {
                error.Text = problem;
                error.IsVisible = true;
                return;
            }
            int portValue = int.Parse(port.Text!.Trim());
            var proto = Protocol();
            bool implicitValue = proto == RemoteProtocol.Ftps && implicitTls.IsChecked == true;
            if (!string.Equals(h, c.Host, StringComparison.OrdinalIgnoreCase) || portValue != c.Port || proto != c.Protocol || implicitValue != c.FtpsImplicit)
            {
                c.HostKeyAlgorithm = null; // inny adres albo protokół: zaufany klucz (certyfikat) dotyczył starego serwera
                c.HostKeySha256 = null;
                c.CertificateSha256 = null;
                c.KeyExchange = null;
            }
            c.Name = (name.Text ?? "").Trim();
            c.Protocol = proto;
            c.FtpsImplicit = implicitValue;
            c.Host = h;
            c.Port = portValue;
            c.User = u;
            c.Auth = (RemoteAuth)Math.Max(0, auth.SelectedIndex);
            c.KeyPath = c.Auth == RemoteAuth.Key ? key.Text!.Trim() : null;
            var s = (start.Text ?? "").Trim();
            c.StartPath = s.Length == 0 ? "" : RemotePath.Normalize(s.StartsWith('/') ? s : "/" + s);
            saved = true;
            w.Close(true);
        }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        w.Opened += (_, _) => (string.IsNullOrEmpty(host.Text) ? host : name).Focus();
        await w.ShowDialog<bool>(owner);
        return saved ? c : null;
    }

    /// <summary>Pierwsze połączenie: odcisk klucza serwera do porównania. True = ufam.</summary>
    public static async Task<bool> TrustHostKey(Window owner, HostKeyQuestion q)
    {
        var w = new DialogWindow("Nieznany serwer", 600);
        AddText(w, $"Łączysz się pierwszy raz z {q.Connection.Host}:{q.Connection.Port}. Sprawdź, czy odcisk klucza zgadza się z kluczem serwera, zanim mu zaufasz.");
        w.Body.Children.Add(new TextBox { Text = $"{q.Algorithm}\n{q.Sha256}", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
        w.Body.Children.Add(new TextBlock
        {
            Text = "Na serwerze: ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub (albo _rsa_, _ecdsa_). Po zaufaniu odcisk zostaje zapamiętany; " +
                   "jeśli serwer kiedyś pokaże inny klucz, połączenie zostanie zablokowane.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
        });
        bool trust = false;
        w.AddButton("Ufam, połącz", () => { trust = true; w.Close(true); }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        return trust;
    }

    /// <summary>FTPS: certyfikat, któremu system nie ufa (np. samopodpisany na NAS-ie). True = ufam.</summary>
    public static async Task<bool> TrustCertificate(Window owner, CertificateQuestion q)
    {
        var w = new DialogWindow("Niezaufany certyfikat", 640);
        AddText(w, $"Certyfikat serwera {q.Connection.Host}:{q.Connection.Port}: {q.Problem}. " +
                   "Sprawdź, czy odcisk zgadza się z certyfikatem na serwerze, zanim mu zaufasz.");
        w.Body.Children.Add(new TextBox
        {
            Text = $"SHA256: {q.Sha256}\nPodmiot: {q.Subject}\nWystawca: {q.Issuer}\nWażny: {q.NotBefore:d} – {q.NotAfter:d}",
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"),
        });
        w.Body.Children.Add(new TextBlock
        {
            Text = "Na serwerze: openssl x509 -noout -fingerprint -sha256 -in certyfikat.pem (w TrueNAS: Credentials → Certificates). " +
                   "Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny certyfikat, połączenie zostanie zablokowane.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
        });
        bool trust = false;
        w.AddButton("Ufam, połącz", () => { trust = true; w.Close(true); }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        return trust;
    }

    /// <summary>Hasło do konta albo do klucza; null = anulowano.</summary>
    public static async Task<SecretAnswer?> AskSecret(Window owner, SecretQuestion q, bool canRemember)
    {
        var c = q.Connection;
        var w = new DialogWindow(q.ForKey ? "Hasło do klucza" : "Hasło", 460);
        AddText(w, q.ForKey ? $"Hasło do klucza {Path.GetFileName(c.KeyPath)} ({c.User}@{c.Host})" : $"Hasło dla {c.User}@{c.Host}");
        if (q.Error != null) w.Body.Children.Add(new TextBlock { Text = q.Error, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap });
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        bool vault = App.Hosts?.IsEncrypted == true; // przy haśle głównym hasło idzie do zaszyfrowanej bazy, secret-tool niepotrzebny
        var remember = new CheckBox
        {
            Content = vault ? "Zapamiętaj w bazie hostów (zaszyfrowanej hasłem głównym)"
                : canRemember ? "Zapamiętaj w pęku kluczy systemu" : "Zapamiętaj (wymaga pakietu libsecret-tools)",
            IsEnabled = canRemember || vault,
        };
        if (q.CanRemember) w.Body.Children.Add(remember);
        // Instalacja klucza na wielu hostach: hasło tylko w pamięci, do końca tej partii.
        var batch = new CheckBox
        {
            Content = q.ForKey ? "Użyj tego samego hasła do klucza dla pozostałych hostów w tej partii"
                : "Użyj tego samego hasła dla pozostałych hostów w tej partii",
        };
        ToolTip.SetTip(batch, "Hasło zostaje tylko w pamięci do końca instalacji i nie jest nigdzie zapisywane. Gdy nie pasuje, program zapyta o hasło dla tego hosta.");
        if (q.OfferBatch) w.Body.Children.Add(batch);
        if (q.ForKey)
            w.Body.Children.Add(Look.Text("Nie pamiętasz hasła do klucza? Anuluj, a potem prawy klik na hoście (sekcja „Hosty”) → „Klucze SSH…” → „Przełącz na hasło konta…”.", 12, muted: true));
        SecretAnswer? answer = null;
        w.AddButton("Połącz", () =>
        {
            answer = new SecretAnswer(box.Text ?? "", q.CanRemember && remember.IsChecked == true, q.OfferBatch && batch.IsChecked == true);
            w.Close(true);
        }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        w.Opened += (_, _) => box.Focus();
        await w.ShowDialog<bool>(owner);
        return answer;
    }

    public static async Task Info(Window owner, string title, string text)
    {
        var w = new DialogWindow(title, 480);
        AddText(w, text);
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Click += (_, _) => w.Close(true);
        w.Footer.Children.Add(ok);
        await w.ShowDialog<bool>(owner);
    }

    public static async Task<string?> Input(Window owner, string title, string prompt, string initial, bool selectWithoutExtension = false)
    {
        var w = new DialogWindow(title, 460);
        AddText(w, prompt);
        var box = new TextBox { Text = initial };
        w.Body.Children.Add(box);
        string? result = null;
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true };
        ok.Classes.Add("accent");
        ok.Click += (_, _) =>
        {
            result = box.Text;
            w.Close(true);
        };
        var cancel = new Button { Content = "Anuluj", MinWidth = 90 };
        cancel.Click += (_, _) => w.Close(false);
        w.Footer.Children.Add(ok);
        w.Footer.Children.Add(cancel);
        w.Opened += (_, _) =>
        {
            box.Focus();
            int len = selectWithoutExtension ? Path.GetFileNameWithoutExtension(initial).Length : initial.Length;
            if (len == 0) len = initial.Length;
            box.SelectionStart = 0;
            box.SelectionEnd = len;
        };
        return await w.ShowDialog<bool>(owner) ? result : null;
    }

    /// <summary>Konflikty nazw dla całej operacji. Zwraca false przy anulowaniu.</summary>
    public static async Task<bool> Conflicts(Window owner, List<TransferStep> conflicts, int total, string targetDir)
    {
        var w = new DialogWindow("Pliki już istnieją", 860);
        AddText(w, conflicts.Count == 1
            ? "1 plik już istnieje w folderze docelowym. Pozostałe elementy zostaną przeniesione bez pytania."
            : $"{conflicts.Count} plików z {total} już istnieje w folderze docelowym. Pozostałe elementy zostaną przeniesione bez pytania.");

        string[] options = { "Zastąp", "Pomiń", "Zachowaj oba" };
        var combos = new List<(TransferStep Step, ComboBox Box)>();
        var list = new StackPanel { Spacing = 4 };
        foreach (var step in conflicts.Take(500))
        {
            bool newer = step.SourceModified > step.DestModified;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,200,200,150") };
            var name = new TextBlock { Text = Path.GetRelativePath(targetDir, step.Dest), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var src = Look.Text($"{step.SourceModified:dd.MM.yyyy HH:mm} · {Fmt.Size(step.SourceSize)}{(newer ? " · nowszy" : "")}", 12, muted: true);
            var dst = Look.Text($"{step.DestModified:dd.MM.yyyy HH:mm} · {Fmt.Size(step.DestSize)}{(!newer && step.DestModified > step.SourceModified ? " · nowszy" : "")}", 12, muted: true);
            var combo = new ComboBox { ItemsSource = options, SelectedIndex = (int)step.Choice, HorizontalAlignment = HorizontalAlignment.Stretch };
            Grid.SetColumn(src, 1);
            Grid.SetColumn(dst, 2);
            Grid.SetColumn(combo, 3);
            row.Children.Add(name);
            row.Children.Add(src);
            row.Children.Add(dst);
            row.Children.Add(combo);
            list.Children.Add(row);
            combos.Add((step, combo));
        }
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,200,200,150") };
        header.Children.Add(Look.Text("Plik", 12, bold: true));
        var h1 = Look.Text("Przenoszony / kopiowany", 12, bold: true);
        var h2 = Look.Text("Istniejący w celu", 12, bold: true);
        var h3 = Look.Text("Akcja", 12, bold: true);
        Grid.SetColumn(h1, 1);
        Grid.SetColumn(h2, 2);
        Grid.SetColumn(h3, 3);
        header.Children.Add(h1);
        header.Children.Add(h2);
        header.Children.Add(h3);
        w.Body.Children.Add(header);
        w.Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380 });

        void SetAll(Func<TransferStep, ConflictChoice> pick)
        {
            foreach (var (s, box) in combos) box.SelectedIndex = (int)pick(s);
        }

        var bulk = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        bulk.Children.Add(Look.Text("Dla wszystkich:  ", 13));
        bulk.Children.Add(SmallButton("Zastąp tylko starsze", () => SetAll(s => s.SourceModified > s.DestModified ? ConflictChoice.Replace : ConflictChoice.Skip)));
        bulk.Children.Add(SmallButton("Zastąp wszystkie", () => SetAll(_ => ConflictChoice.Replace)));
        bulk.Children.Add(SmallButton("Pomiń wszystkie", () => SetAll(_ => ConflictChoice.Skip)));
        bulk.Children.Add(SmallButton("Zachowaj oba", () => SetAll(_ => ConflictChoice.KeepBoth)));
        w.Body.Children.Add(bulk);
        if (conflicts.Count > 500)
            w.Body.Children.Add(Look.Text($"Pokazano 500 z {conflicts.Count}; pozostałe dostaną wybór z przycisków „Dla wszystkich”.", 12, muted: true));

        var ok = new Button { Content = "Wykonaj", MinWidth = 110, IsDefault = true };
        ok.Classes.Add("accent");
        ConflictChoice? bulkChoice = null;
        ok.Click += (_, _) =>
        {
            foreach (var (s, box) in combos) s.Choice = (ConflictChoice)Math.Max(0, box.SelectedIndex);
            // Konflikty poza listą (powyżej 500) dostają wybór pierwszego wiersza.
            bulkChoice = combos.Count > 0 ? combos[0].Step.Choice : ConflictChoice.Skip;
            foreach (var s in conflicts.Skip(500)) s.Choice = bulkChoice.Value;
            w.Close(true);
        };
        var cancel = new Button { Content = "Anuluj", MinWidth = 90 };
        cancel.Click += (_, _) => w.Close(false);
        w.Footer.Children.Add(ok);
        w.Footer.Children.Add(cancel);
        return await w.ShowDialog<bool>(owner);
    }

    static Button SmallButton(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 3) };
        b.Click += (_, _) => action();
        return b;
    }

    static void AddText(DialogWindow w, string text) => w.Body.Children.Add(Look.Text(text));

}

/// <summary>Okno "etykieta: wartość" z kopiowaniem (hash, pochodzenie pliku, xattr).</summary>
public sealed class InfoWindow : DialogWindow
{
    readonly Grid _rows = new() { ColumnDefinitions = new ColumnDefinitions("170,*,Auto") };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };

    public InfoWindow(string title, string subtitle) : base(title, 720)
    {
        Body.Children.Add(Look.Text(subtitle, 15, bold: true));
        Body.Children.Add(_rows);
        Body.Children.Add(_actions);
        AddButton("Zamknij", () => Close(), primary: true);
    }

    public TextBox AddRow(string label, string value, bool copyable = true, bool multiline = false)
    {
        int row = _rows.RowDefinitions.Count;
        _rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = Look.Text(label, 13, muted: true);
        l.Margin = new Thickness(0, 4, 10, 4);
        var v = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            FontFamily = new FontFamily("monospace"),
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            AcceptsReturn = multiline,
            MaxHeight = multiline ? 220 : double.PositiveInfinity,
        };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        _rows.Children.Add(l);
        _rows.Children.Add(v);
        if (copyable)
        {
            var copy = new Button { Content = "Kopiuj", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            copy.Click += async (_, _) =>
            {
                var clip = GetTopLevel(this)?.Clipboard;
                if (clip != null) await clip.SetTextAsync(v.Text ?? "");
            };
            Grid.SetRow(copy, row);
            Grid.SetColumn(copy, 2);
            _rows.Children.Add(copy);
        }
        return v;
    }

    public void AddAction(string text, Action action)
    {
        var b = new Button { Content = text };
        b.Click += (_, _) => action();
        _actions.Children.Add(b);
    }

    public void AddNote(string text) => Body.Children.Add(Look.Text(text, 12, muted: true));
}

/// <summary>Własne akcje: lista + edycja. Na Linuxie menu kontekstowe nie ma natywnego odpowiednika z Windows, więc tu jest serce konfiguracji.</summary>
public sealed class CustomActionsWindow : DialogWindow
{
    readonly MenuConfig _menu;
    readonly ListBox _list = new() { Height = 260 };

    public CustomActionsWindow(MenuConfig menu) : base("Własne akcje menu", 640)
    {
        _menu = menu;
        Body.Children.Add(Look.Text("Akcje pojawiają się w menu pod prawym klikiem. Zmienne: {path}, {paths}, {dir}, {name}, {nameNoExt}, {ext}.", 13, muted: true));
        Body.Children.Add(_list);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Look.Button("Dodaj…", async () => await Edit(null)));
        buttons.Children.Add(Look.Button("Edytuj…", async () => await Edit(_list.SelectedIndex)));
        buttons.Children.Add(Look.Button("Usuń", Remove));
        buttons.Children.Add(Look.Button("W górę", () => Move(-1)));
        buttons.Children.Add(Look.Button("W dół", () => Move(1)));
        Body.Children.Add(buttons);
        AddButton("Zapisz", () => Close(true), primary: true);
        AddButton("Anuluj", () => Close(false));
        _list.DoubleTapped += async (_, _) => await Edit(_list.SelectedIndex);
        Refresh(0);
    }

    void Refresh(int select)
    {
        _list.ItemsSource = _menu.CustomActions.Select(a => $"{a.Name}   ·   {a.Program} {a.Arguments}").ToList();
        if (_menu.CustomActions.Count > 0) _list.SelectedIndex = Math.Clamp(select, 0, _menu.CustomActions.Count - 1);
    }

    void Remove()
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        var id = _menu.CustomActions[i].Id;
        _menu.CustomActions.RemoveAt(i);
        _menu.Entries.RemoveAll(e => e.Kind == MenuEntryKind.Custom && e.Id == id);
        Refresh(i);
    }

    void Move(int delta)
    {
        int i = _list.SelectedIndex;
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _menu.CustomActions.Count) return;
        (_menu.CustomActions[i], _menu.CustomActions[j]) = (_menu.CustomActions[j], _menu.CustomActions[i]);
        Refresh(j);
    }

    async Task Edit(int? index)
    {
        var source = index is int i && i >= 0 && i < _menu.CustomActions.Count ? _menu.CustomActions[i].Clone() : new CustomAction();
        var dlg = new CustomActionWindow(source);
        if (!await dlg.ShowDialog<bool>(this)) return;
        if (index is int k && k >= 0 && k < _menu.CustomActions.Count)
        {
            _menu.CustomActions[k] = dlg.Result;
            Refresh(k);
        }
        else
        {
            _menu.CustomActions.Add(dlg.Result);
            _menu.InsertCustomEntry(dlg.Result.Id);
            Refresh(_menu.CustomActions.Count - 1);
        }
    }
}

public sealed class CustomActionWindow : DialogWindow
{
    static readonly (string Id, string Label)[] Applies =
        { ("files", "Pliki"), ("folders", "Foldery"), ("both", "Pliki i foldery"), ("background", "Puste miejsce w folderze") };
    static readonly (string Id, string Label)[] Multi =
        { ("each", "Osobno dla każdego zaznaczonego"), ("once", "Raz dla wszystkich ({paths})") };

    public CustomAction Result { get; }

    public CustomActionWindow(CustomAction action) : base("Własna akcja", 640)
    {
        Result = action;
        var name = new TextBox { Text = action.Name };
        var program = new TextBox { Text = action.Program, PlaceholderText = "np. code, /usr/bin/python3, bash" };
        var args = new TextBox { Text = action.Arguments };
        var wd = new TextBox { Text = action.WorkingDirectory };
        var exts = new TextBox { Text = action.Extensions, PlaceholderText = ".sh;.py (puste = wszystkie)" };
        var applies = new ComboBox { ItemsSource = Applies.Select(a => a.Label).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(Applies, a => a.Id == action.AppliesTo)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var multi = new ComboBox { ItemsSource = Multi.Select(a => a.Label).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(Multi, a => a.Id == action.MultiMode)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var admin = new CheckBox { Content = "Uruchom jako administrator (pkexec)", IsChecked = action.RunAsAdmin };
        var terminal = new CheckBox { Content = "Uruchom w terminalu (zobaczysz wynik)", IsChecked = !action.HideWindow };
        var confirm = new CheckBox { Content = "Zapytaj przed uruchomieniem", IsChecked = action.Confirm };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        void Row(string label, Control c)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            c.Margin = new Thickness(0, 3);
            Grid.SetRow(l, r);
            Grid.SetRow(c, r);
            Grid.SetColumn(c, 1);
            grid.Children.Add(l);
            grid.Children.Add(c);
        }
        Row("Nazwa w menu", name);
        Row("Program", program);
        Row("Argumenty", args);
        Row("Folder roboczy", wd);
        Row("Pokazuj dla", applies);
        Row("Tylko rozszerzenia", exts);
        Row("Wiele zaznaczonych", multi);
        Body.Children.Add(grid);
        Body.Children.Add(admin);
        Body.Children.Add(terminal);
        Body.Children.Add(confirm);

        var examples = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        examples.Children.Add(Look.Text("Przykłady:", 12, muted: true));
        void Example(string label, string n, string p, string a, int ap, bool term)
        {
            var btn = new Button { Content = label, Padding = new Thickness(6, 2), FontSize = 12 };
            examples.Children.Add(btn);
            btn.Click += (_, _) =>
            {
                name.Text = n;
                program.Text = p;
                args.Text = a;
                applies.SelectedIndex = ap;
                terminal.IsChecked = term;
            };
        }
        Example("VS Code", "Otwórz w VS Code", "code", "\"{path}\"", 2, false);
        Example("file / strings", "Co to za plik?", "bash", "-c \"file '{path}'; echo; strings -n 8 '{path}' | head -50\"", 0, true);
        Example("sha256sum", "sha256sum", "sha256sum", "{paths}", 0, true);
        Body.Children.Add(examples);

        AddButton("Zapisz", () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(program.Text)) return;
            Result.Name = name.Text.Trim();
            Result.Program = program.Text.Trim();
            Result.Arguments = args.Text ?? "";
            Result.WorkingDirectory = string.IsNullOrWhiteSpace(wd.Text) ? "{dir}" : wd.Text.Trim();
            Result.Extensions = exts.Text?.Trim() ?? "";
            Result.AppliesTo = Applies[Math.Max(0, applies.SelectedIndex)].Id;
            Result.MultiMode = Multi[Math.Max(0, multi.SelectedIndex)].Id;
            Result.RunAsAdmin = admin.IsChecked == true;
            Result.HideWindow = terminal.IsChecked != true;
            Result.Confirm = confirm.IsChecked == true;
            Close(true);
        }, primary: true);
        AddButton("Anuluj", () => Close(false));
    }
}
