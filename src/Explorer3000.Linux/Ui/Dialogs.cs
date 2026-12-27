using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okno dialogowe budowane w kodzie: treść + przyciski na dole.</summary>
public class DialogWindow : Window
{
    readonly ScrollViewer _scroll = new() { MaxHeight = 700 };
    readonly List<Control> _later = new();
    double _height;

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
        dock.Children.Add(_scroll);
        _scroll.Content = Body;
        Content = dock;
        // Niski ekran (np. 900x600): okno wyższe niż pulpit chowało przyciski pod dolną krawędzią.
        Opened += (_, _) =>
        {
            Height = _height;
            SizeToContent = SizeToContent.Manual;
            if (Screens.ScreenFromWindow(this) is not { Scaling: > 0 } screen) return;
            double max = screen.WorkingArea.Height / screen.Scaling - 40; // pasek tytułu od systemu
            if (max < MaxHeight) MaxHeight = max;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(false);
        };
    }

    /// <summary>
    /// Okno ma jeden rozmiar od otwarcia do zamknięcia: klikanie w środku go nie zmienia, a dłuższa treść się przewija.
    /// Wysokość bierze się z treści przy otwarciu razem z tym, co pokaże się później: ukrytymi komunikatami o błędach
    /// (same) i elementami podanymi tutaj. Miejsce na treść, której przy otwarciu jeszcze nie ma, daje <c>MinHeight</c>.
    /// </summary>
    public void Reserve(params Control[] later) => _later.AddRange(later);

    protected override Size MeasureOverride(Size availableSize)
    {
        // Układ liczy się kilka razy, zanim okno się pokaże: wysokość z pierwszego razu obowiązuje do końca.
        if (_height > 0)
        {
            var again = base.MeasureOverride(availableSize);
            return SizeToContent == SizeToContent.Manual ? again : again.WithHeight(_height);
        }
        var errors = Body.GetLogicalDescendants().OfType<TextBlock>().Where(t => !t.IsVisible && ReferenceEquals(t.Foreground, Look.Error)).ToList();
        foreach (var error in errors)
            error.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && error.IsVisible) Dispatcher.UIThread.Post(error.BringIntoView, DispatcherPriority.Background);
            };
        var hidden = _later.Concat(errors).Where(c => !c.IsVisible).ToList();
        foreach (var c in hidden) c.IsVisible = true;
        var size = base.MeasureOverride(availableSize);
        foreach (var c in hidden) c.IsVisible = false;
        _height = size.Height;
        return size;
    }

    /// <summary>
    /// Modalnie nad właścicielem. Gdy jest schowany (praca w tle) albo już zamknięty, ShowDialog rzuca wyjątkiem i pytanie
    /// czy komunikat przepadały po cichu - wtedy okno pokazuje się osobno. Wynik trzeba zbierać w przyciskach.
    /// </summary>
    public async Task ShowOverAsync(Window owner)
    {
        if (owner.IsVisible)
        {
            await ShowDialog<bool>(owner);
            return;
        }
        var closed = new TaskCompletionSource();
        Closed += (_, _) => closed.TrySetResult();
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        Show();
        await closed.Task;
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
    /// <param name="details">Długa lista pod pytaniem (np. polecenia do przejrzenia), w przewijanym polu.</param>
    public static async Task<bool> Confirm(Window owner, string title, string text, string? yes = null, string? no = null, string? details = null)
    {
        var w = new DialogWindow(title, string.IsNullOrEmpty(details) ? 480 : 680);
        AddText(w, text);
        if (!string.IsNullOrEmpty(details))
            w.Body.Children.Add(new TextBox { Text = details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), MaxHeight = 280 });
        var yesBtn = new Button { Content = yes ?? L.T("Tak"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var noBtn = new Button { Content = no ?? L.T("Nie"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        yesBtn.Classes.Add("accent");
        bool agreed = false;
        yesBtn.Click += (_, _) =>
        {
            agreed = true;
            w.Close(true);
        };
        noBtn.Click += (_, _) => w.Close(false);
        w.Footer.Children.Add(yesBtn);
        w.Footer.Children.Add(noBtn);
        await w.ShowOverAsync(owner);
        return agreed;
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
            var b = new Button { Content = options[i], MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) =>
            {
                chosen = index;
                w.Close(true);
            };
            w.Footer.Children.Add(b);
        }
        await w.ShowOverAsync(owner);
        return chosen;
    }

    // ---------------------------------------------------------- połączenia SFTP / FTP / FTPS

    /// <summary>Pierwsze połączenie: odcisk klucza serwera do porównania. True = ufam.</summary>
    public static async Task<bool> TrustHostKey(Window owner, HostKeyQuestion q)
    {
        var w = new DialogWindow(q.Changed ? L.T("Klucz serwera się zmienił") : L.T("Nieznany serwer"), 620);
        if (q.Changed)
        {
            w.Body.Children.Add(new TextBlock
            {
                Text = L.T($"UWAGA: serwer {q.Where} pokazuje inny klucz niż zapamiętany. To może oznaczać podsłuch połączenia (atak „man in the middle”) albo przeinstalowany serwer."),
                TextWrapping = TextWrapping.Wrap, Foreground = Look.Error, FontWeight = FontWeight.Bold,
            });
            w.Body.Children.Add(Look.Text(L.T("Zapamiętany klucz (SHA256):"), 12, muted: true));
            w.Body.Children.Add(new TextBox { Text = string.Join("\n", q.Previous!), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
            w.Body.Children.Add(Look.Text(L.T("Nowy klucz serwera:"), 12, muted: true));
        }
        else AddText(w, L.T($"Łączysz się pierwszy raz z {q.Where}. Sprawdź, czy odcisk klucza zgadza się z kluczem serwera, zanim mu zaufasz."));
        w.Body.Children.Add(new TextBox { Text = $"{q.Algorithm}\n{q.Sha256}", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
        w.Body.Children.Add(new TextBlock
        {
            Text = L.T("Na serwerze: ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub (albo _rsa_, _ecdsa_).") + " "
                + (q.KnownHostsFile != null
                    ? L.T($"Po zaufaniu klucz trafi do {q.KnownHostsFile} (tak jak w ssh) i do programu; jeśli serwer kiedyś pokaże inny klucz, program znów zapyta.")
                    : L.T("Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny klucz, program znów zapyta.")),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
        });
        // Zmieniony klucz: zgoda tylko po zaznaczeniu, że sprawdzono nowy odcisk.
        var understood = new CheckBox { Content = L.T("Sprawdziłem nowy odcisk na serwerze i chcę zastąpić stary klucz") };
        if (q.Changed) w.Body.Children.Add(understood);
        bool trust = false;
        var yes = w.AddButton(q.Changed ? L.T("Zastąp klucz i połącz") : L.T("Ufam, połącz"), () => { trust = true; w.Close(true); }, primary: !q.Changed);
        if (q.Changed)
        {
            yes.IsEnabled = false;
            understood.IsCheckedChanged += (_, _) => yes.IsEnabled = understood.IsChecked == true;
        }
        w.AddButton(L.T("Anuluj"), () => w.Close(false), primary: q.Changed);
        await w.ShowOverAsync(owner); // połączenie może wracać, gdy okno jest schowane w tle
        return trust;
    }

    /// <summary>FTPS: certyfikat, któremu system nie ufa (np. samopodpisany na NAS-ie). True = ufam.</summary>
    public static async Task<bool> TrustCertificate(Window owner, CertificateQuestion q)
    {
        var w = new DialogWindow(L.T("Niezaufany certyfikat"), 640);
        AddText(w, L.T($"Certyfikat serwera {q.Connection.Host}:{q.Connection.Port}: {q.Problem}. ") +
                   L.T("Sprawdź, czy odcisk zgadza się z certyfikatem na serwerze, zanim mu zaufasz."));
        w.Body.Children.Add(new TextBox
        {
            Text = L.T($"SHA256: {q.Sha256}\nPodmiot: {q.Subject}\nWystawca: {q.Issuer}\nWażny: {q.NotBefore:d} – {q.NotAfter:d}"),
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"),
        });
        w.Body.Children.Add(new TextBlock
        {
            Text = L.T("Na serwerze: openssl x509 -noout -fingerprint -sha256 -in certyfikat.pem (w TrueNAS: Credentials → Certificates). Po zaufaniu odcisk zostaje zapamiętany; jeśli serwer kiedyś pokaże inny certyfikat, połączenie zostanie zablokowane."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
        });
        bool trust = false;
        w.AddButton(L.T("Ufam, połącz"), () => { trust = true; w.Close(true); }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        await w.ShowOverAsync(owner); // połączenie może wracać, gdy okno jest schowane w tle
        return trust;
    }

    /// <summary>
    /// Pytanie „gio mount” przy podłączaniu dysku (certyfikat serwera): treść i odpowiedzi od gio oraz wynik porównania
    /// odcisku z zapamiętanym. Wynik: numer odpowiedzi od 0 albo -1 (zamknięte okno).
    /// </summary>
    public static async Task<int> AskGio(Window owner, string host, GioQuestion q)
    {
        var w = new DialogWindow(L.T("Podłączanie dysku: pytanie gio"), 640);
        AddText(w, L.T($"Podłączam {host} jako dysk. System (gio) pyta, czy kontynuować:"));
        w.Body.Children.Add(new TextBox { Text = q.Message.Replace("\t", "    "), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
        bool different = q.Certificate == GioCertificate.Different, same = q.Certificate == GioCertificate.Same;
        var note = new TextBlock
        {
            Text = q.Certificate switch
            {
                GioCertificate.Same => L.T("Odcisk od gio zgadza się z certyfikatem, któremu zaufano w programie."),
                GioCertificate.Different => L.T("UWAGA: gio widzi inny certyfikat niż ten, któremu zaufano w programie. To może oznaczać podsłuch połączenia (atak „man in the middle”).")
                    + "\n" + L.T($"Zapamiętany odcisk (SHA1): {q.Saved}"),
                GioCertificate.NoFingerprint => L.T("gio nie podał odcisku, więc program nie może porównać tego certyfikatu z zapamiętanym."),
                _ => L.T("Program nie ma zapamiętanego certyfikatu tego serwera, więc nie ma z czym porównać."),
            },
            TextWrapping = TextWrapping.Wrap,
        };
        if (different)
        {
            note.Foreground = Look.Error;
            note.FontWeight = FontWeight.Bold;
        }
        w.Body.Children.Add(note);
        // Inny certyfikat: jak przy zmienionym kluczu SSH - zgoda dopiero po zaznaczeniu.
        var understood = new CheckBox { Content = L.T("Sprawdziłem certyfikat na serwerze i mimo to chcę kontynuować") };
        if (different) w.Body.Children.Add(understood);
        int chosen = -1;
        for (int i = 0; i < q.Choices.Count; i++)
        {
            int index = i;
            // Domyślna jest zgoda tylko przy zgodnym odcisku; inaczej ostatnia odpowiedź (odmowa).
            var b = w.AddButton(q.Choices[i], () => { chosen = index; w.Close(true); }, primary: i == (same ? 0 : q.Choices.Count - 1));
            if (different && i == 0)
            {
                b.IsEnabled = false;
                understood.IsCheckedChanged += (_, _) => b.IsEnabled = understood.IsChecked == true;
            }
        }
        await w.ShowOverAsync(owner);
        return chosen;
    }

    /// <summary>Hasło do konta albo do klucza; null = anulowano.</summary>
    public static async Task<SecretAnswer?> AskSecret(Window owner, SecretQuestion q, bool canRemember)
    {
        var c = q.Connection;
        var w = new DialogWindow(q.ForKey ? L.T("Hasło do klucza") : L.T("Hasło"), 460);
        AddText(w, q.ForKey ? L.T($"Hasło do klucza {Path.GetFileName(q.KeyPath)} ({c.User}@{c.Host})") : L.T($"Hasło dla {c.User}@{c.Host}"));
        if (q.Error != null) w.Body.Children.Add(new TextBlock { Text = q.Error, Foreground = Look.Error, TextWrapping = TextWrapping.Wrap });
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        bool vault = App.Hosts?.IsEncrypted == true; // przy haśle głównym hasło idzie do zaszyfrowanej bazy, secret-tool niepotrzebny
        var remember = new CheckBox
        {
            Content = vault ? L.T("Zapamiętaj w bazie hostów (zaszyfrowanej hasłem głównym)")
                : canRemember ? L.T("Zapamiętaj w pęku kluczy systemu") : L.T($"Zapamiętaj (wymaga pakietu {SystemPackages.SecretTool.Name(SystemPackages.Current)})"),
            IsEnabled = canRemember || vault,
        };
        if (q.CanRemember) w.Body.Children.Add(remember);
        // Instalacja klucza na wielu hostach: hasło tylko w pamięci, do końca tej partii.
        var batch = new CheckBox
        {
            Content = q.ForKey ? L.T("Użyj tego samego hasła do klucza dla pozostałych hostów w tej partii")
                : L.T("Użyj tego samego hasła dla pozostałych hostów w tej partii"),
        };
        ToolTip.SetTip(batch, L.T("Hasło zostaje tylko w pamięci do końca instalacji i nie jest nigdzie zapisywane. Gdy nie pasuje, program zapyta o hasło dla tego hosta."));
        if (q.OfferBatch) w.Body.Children.Add(batch);
        if (q.ForKey && !q.CanRemember)
            w.Body.Children.Add(Look.Text(L.T("Hasło klucza zostaje tylko na czas tego połączenia. Żeby nie wpisywać go za każdym razem, dodaj klucz do agenta SSH (ssh-add) - wtedy program użyje go bez pytania. „Anuluj” pomija ten klucz."), 12, muted: true));
        else if (q.ForKey)
            w.Body.Children.Add(Look.Text(L.T("Nie pamiętasz hasła do klucza? Anuluj, a potem prawy klik na hoście (sekcja „Hosty”) → „Klucze SSH…” → „Przełącz na hasło konta…”."), 12, muted: true));
        SecretAnswer? answer = null;
        w.AddButton(L.T("Połącz"), () =>
        {
            answer = new SecretAnswer(box.Text ?? "", q.CanRemember && remember.IsChecked == true, q.OfferBatch && batch.IsChecked == true);
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => box.Focus();
        await w.ShowOverAsync(owner);
        return answer;
    }

    /// <summary>„Otwórz terminal tutaj” z komunikatem, gdy się nie udało (wcześniej błąd znikał bez śladu).</summary>
    public static void OpenTerminal(Visual from, string dir)
    {
        if (Desktop.OpenTerminal(dir) is { } error && TopLevel.GetTopLevel(from) is Window owner)
            _ = Info(owner, L.T("Terminal"), error);
    }

    public static async Task Info(Window owner, string title, string text)
    {
        ErrorLog.WriteShown(text);
        var w = new DialogWindow(title, 480);
        AddText(w, text);
        var ok = new Button { Content = "OK", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        ok.Click += (_, _) => w.Close(true);
        w.Footer.Children.Add(ok);
        await w.ShowOverAsync(owner);
    }

    public static async Task<string?> Input(Window owner, string title, string prompt, string initial, bool selectWithoutExtension = false)
    {
        var w = new DialogWindow(title, 460);
        AddText(w, prompt);
        var box = new TextBox { Text = initial };
        w.Body.Children.Add(box);
        string? result = null;
        var ok = new Button { Content = "OK", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        ok.Classes.Add("accent");
        ok.Click += (_, _) =>
        {
            result = box.Text;
            w.Close(true);
        };
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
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
        var w = new DialogWindow(L.T("Pliki już istnieją"), 860);
        AddText(w, conflicts.Count == 1
            ? L.T("1 plik już istnieje w folderze docelowym. Pozostałe elementy zostaną obsłużone bez pytania.")
            : L.T($"{conflicts.Count} plików z {total} już istnieje w folderze docelowym. Pozostałe elementy zostaną obsłużone bez pytania."));

        string[] options = { L.T("Zastąp"), L.T("Pomiń"), L.T("Zachowaj oba") };
        var combos = new List<(TransferStep Step, ComboBox Box)>();
        var list = new StackPanel { Spacing = 4 };
        foreach (var step in conflicts.Take(500))
        {
            bool newer = step.SourceModified > step.DestModified;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,200,200,150") };
            var name = new TextBlock { Text = PathUtil.Printable(Path.GetRelativePath(targetDir, step.Dest)), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var src = Look.Text($"{step.SourceModified:dd.MM.yyyy HH:mm} · {Fmt.Size(step.SourceSize)}{(newer ? L.T(" · nowszy") : "")}", 12, muted: true);
            var dst = Look.Text($"{step.DestModified:dd.MM.yyyy HH:mm} · {Fmt.Size(step.DestSize)}{(!newer && step.DestModified > step.SourceModified ? L.T(" · nowszy") : "")}", 12, muted: true);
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
        header.Children.Add(Look.Text(L.T("Plik"), 12, bold: true));
        var h1 = Look.Text(L.T("Przenoszony / kopiowany"), 12, bold: true);
        var h2 = Look.Text(L.T("Istniejący w celu"), 12, bold: true);
        var h3 = Look.Text(L.T("Akcja"), 12, bold: true);
        Grid.SetColumn(h1, 1);
        Grid.SetColumn(h2, 2);
        Grid.SetColumn(h3, 3);
        header.Children.Add(h1);
        header.Children.Add(h2);
        header.Children.Add(h3);
        w.Body.Children.Add(header);
        w.Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380 });

        // Ostatni przycisk „Dla wszystkich” - ta sama reguła obejmuje konflikty, których lista nie pokazuje.
        Func<TransferStep, ConflictChoice>? all = null;
        void SetAll(Func<TransferStep, ConflictChoice> pick)
        {
            all = pick;
            foreach (var (s, box) in combos) box.SelectedIndex = (int)pick(s);
        }

        var bulk = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        bulk.Children.Add(Look.Text(L.T("Dla wszystkich:  "), 13));
        bulk.Children.Add(SmallButton(L.T("Zastąp tylko starsze"), () => SetAll(s => s.SourceModified > s.DestModified ? ConflictChoice.Replace : ConflictChoice.Skip)));
        bulk.Children.Add(SmallButton(L.T("Zastąp wszystkie"), () => SetAll(_ => ConflictChoice.Replace)));
        bulk.Children.Add(SmallButton(L.T("Pomiń wszystkie"), () => SetAll(_ => ConflictChoice.Skip)));
        bulk.Children.Add(SmallButton(L.T("Zachowaj oba"), () => SetAll(_ => ConflictChoice.KeepBoth)));
        w.Body.Children.Add(bulk);
        if (conflicts.Count > 500)
            w.Body.Children.Add(Look.Text(L.T($"Pokazano 500 z {conflicts.Count}; pozostałe dostaną wybór z przycisków „Dla wszystkich” (bez niego zastępowane są tylko starsze)."), 12, muted: true));

        var ok = new Button { Content = L.T("Wykonaj"), MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        ok.Classes.Add("accent");
        ok.Click += (_, _) =>
        {
            foreach (var (s, box) in combos) s.Choice = (ConflictChoice)Math.Max(0, box.SelectedIndex);
            // Poza listą (powyżej 500): reguła z przycisków, a bez niej domyślna z planu (zastąp tylko nowszym).
            if (all != null)
                foreach (var s in conflicts.Skip(500)) s.Choice = all(s);
            w.Close(true);
        };
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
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

    static void AddText(DialogWindow w, string text) => w.Body.Children.Add(Look.Text(SystemMessages.Explain(text)));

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
        AddButton(L.T("Zamknij"), () => Close(), primary: true);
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
            var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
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

    public CustomActionsWindow(MenuConfig menu) : base(L.T("Własne akcje menu"), 640)
    {
        _menu = menu;
        Body.Children.Add(Look.Text(L.T("Akcje pojawiają się w menu pod prawym klikiem. Zmienne: {path}, {paths}, {dir}, {name}, {nameNoExt}, {ext}."), 13, muted: true));
        Body.Children.Add(_list);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Look.Button(L.T("Dodaj…"), async () => await Edit(null)));
        buttons.Children.Add(Look.Button(L.T("Edytuj…"), async () => await Edit(_list.SelectedIndex)));
        buttons.Children.Add(Look.Button(L.T("Usuń"), Remove));
        buttons.Children.Add(Look.Button(L.T("W górę"), () => Move(-1)));
        buttons.Children.Add(Look.Button(L.T("W dół"), () => Move(1)));
        Body.Children.Add(buttons);
        AddButton(L.T("Zapisz"), () => Close(true), primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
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
        { ("files", L.T("Pliki")), ("folders", L.T("Foldery")), ("both", L.T("Pliki i foldery")), ("background", L.T("Puste miejsce w folderze")) };
    static readonly (string Id, string Label)[] Multi =
        { ("each", L.T("Osobno dla każdego zaznaczonego")), ("once", L.T("Raz dla wszystkich ({paths})")) };

    public CustomAction Result { get; }

    public CustomActionWindow(CustomAction action) : base(L.T("Własna akcja"), 640)
    {
        Result = action;
        var name = new TextBox { Text = action.Name };
        var program = new TextBox { Text = action.Program, PlaceholderText = L.T("np. code, /usr/bin/python3, bash") };
        var args = new TextBox { Text = action.Arguments };
        var wd = new TextBox { Text = action.WorkingDirectory };
        var exts = new TextBox { Text = action.Extensions, PlaceholderText = L.T(".sh;.py (puste = wszystkie)") };
        var applies = new ComboBox { ItemsSource = Applies.Select(a => a.Label).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(Applies, a => a.Id == action.AppliesTo)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var multi = new ComboBox { ItemsSource = Multi.Select(a => a.Label).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(Multi, a => a.Id == action.MultiMode)), HorizontalAlignment = HorizontalAlignment.Stretch };
        var admin = new CheckBox { Content = L.T("Uruchom jako administrator (pkexec)"), IsChecked = action.RunAsAdmin };
        var terminal = new CheckBox { Content = L.T("Uruchom w terminalu (zobaczysz wynik)"), IsChecked = !action.HideWindow };
        var confirm = new CheckBox { Content = L.T("Zapytaj przed uruchomieniem"), IsChecked = action.Confirm };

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
        Row(L.T("Nazwa w menu"), name);
        Row(L.T("Program"), program);
        Row(L.T("Argumenty"), args);
        Row(L.T("Folder roboczy"), wd);
        Row(L.T("Pokazuj dla"), applies);
        Row(L.T("Tylko rozszerzenia"), exts);
        Row(L.T("Wiele zaznaczonych"), multi);
        Body.Children.Add(grid);
        Body.Children.Add(admin);
        Body.Children.Add(terminal);
        Body.Children.Add(confirm);

        var examples = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        examples.Children.Add(Look.Text(L.T("Przykłady:"), 12, muted: true));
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
        Example("VS Code", L.T("Otwórz w VS Code"), "code", "\"{path}\"", 2, false);
        Example("file / strings", L.T("Co to za plik?"), "bash", "-c \"file '{path}'; echo; strings -n 8 '{path}' | head -50\"", 0, true);
        Example("sha256sum", "sha256sum", "sha256sum", "{paths}", 0, true);
        Body.Children.Add(examples);

        AddButton(L.T("Zapisz"), () =>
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
        AddButton(L.T("Anuluj"), () => Close(false));
    }
}
