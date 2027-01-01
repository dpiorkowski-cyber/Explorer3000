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
    readonly DockPanel _dock = new();
    readonly Grid _bottom = new() { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
    Notice? _status;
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
        DockPanel.SetDock(_bottom, Dock.Bottom);
        Grid.SetColumn(Footer, 1);
        _bottom.Children.Add(Footer);
        _dock.Children.Add(_bottom);
        _dock.Children.Add(_scroll);
        _scroll.Content = Body;
        Content = _dock;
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
    /// Miejsce na wynik albo błąd, zawsze widoczne nad przyciskami, poza przewijaną częścią. Pierwsze użycie musi być
    /// w trakcie budowania okna, bo dopiero ono rezerwuje miejsce; wysokość ustala <see cref="StatusLines"/>.
    /// </summary>
    public Notice Status
    {
        get
        {
            if (_status != null) return _status;
            _status = new Notice(StatusLines) { Margin = new Thickness(20, 0, 20, 10) };
            DockPanel.SetDock(_status, Dock.Bottom);
            _dock.Children.Insert(1, _status); // układ: raz, przy budowaniu okna, zanim dostanie rozmiar
            return _status;
        }
    }

    /// <summary>Ile linii ma <see cref="Status"/>. Ustawiać przed pierwszym użyciem.</summary>
    public int StatusLines { get; init; } = 2;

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

    /// <summary>Zdanie obok przycisków: co się stanie po kliknięciu głównego. Zajmuje miejsce do przycisków, dłuższe się skraca.</summary>
    public TextBlock Hint
    {
        get
        {
            if (_hint != null) return _hint;
            _hint = Steady.Line(Look.Text("", 13, muted: true));
            _hint.VerticalAlignment = VerticalAlignment.Center;
            _hint.Margin = new Thickness(20, 0, 0, 18); // układ: przy budowaniu okna, przed pokazaniem
            _bottom.ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)];
            _bottom.Children.Add(_hint); // układ: przy budowaniu okna, przed pokazaniem
            return _hint;
        }
    }

    TextBlock? _hint;

    /// <summary>Przycisk po lewej stronie stopki, z dala od pozostałych: inna droga niż „zrób” i „anuluj”.</summary>
    public void AddLeft(Button button)
    {
        button.Margin = new Thickness(20, 0, 0, 18);
        _bottom.Children.Add(button); // układ: przy budowaniu okna, przed pokazaniem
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
        // Wyjście bez zmian stoi zawsze na końcu, w każdym oknie w tym samym miejscu.
        // układ: przyciski stopki dodaje się przy budowaniu okna, przed pokazaniem
        if (Footer.Children.Count > 0 && Footer.Children[^1] is Button { Content: string last } && Leaves(last) && !Leaves(text)) Footer.Children.Insert(Footer.Children.Count - 1, b);
        else Footer.Children.Add(b);
        return b;

        static bool Leaves(string caption) => caption == L.T("Anuluj") || caption == L.T("Zamknij");
    }
}

public static class Dialogs
{
    /// <param name="details">Długa lista pod pytaniem (np. polecenia do przejrzenia), w przewijanym polu.</param>
    /// <param name="danger">Zgody nie da się cofnąć: przycisk jest czerwony.</param>
    public static async Task<bool> Confirm(Window owner, string title, string text, string yes, string? no = null, string? details = null, bool danger = false)
    {
        var w = new DialogWindow(title, string.IsNullOrEmpty(details) ? 480 : 680);
        AddText(w, text);
        if (!string.IsNullOrEmpty(details))
            w.Body.Children.Add(new TextBox { Text = details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), MaxHeight = 280 });
        var yesBtn = new Button { Content = yes, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var noBtn = new Button { Content = no ?? L.T("Anuluj"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        yesBtn.Classes.Add(danger ? "danger" : "accent");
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

    /// <summary>Pierwsze połączenie albo zmieniony klucz serwera: odcisk do porównania. True = ufam.</summary>
    public static async Task<bool> TrustHostKey(Window owner, HostKeyQuestion q)
    {
        if (!q.Changed)
            return await new TrustWindow(q.Connection.Host, TrustText.Server(q), null, q.Sha256, TrustText.ServerHelp(q)).AskAsync(owner);
        var w = new DialogWindow(L.T("Klucz serwera się zmienił"), 620);
        w.Body.Children.Add(new TextBlock
        {
            Text = L.T($"UWAGA: serwer {q.Where} pokazuje inny klucz niż zapamiętany. To może oznaczać podsłuch połączenia (atak „man in the middle”) albo przeinstalowany serwer."),
            TextWrapping = TextWrapping.Wrap, Foreground = Look.Error, FontWeight = FontWeight.Bold,
        });
        w.Body.Children.Add(Look.Text(L.T("Zapamiętany klucz (SHA256):"), 12, muted: true));
        w.Body.Children.Add(new TextBox { Text = string.Join("\n", q.Previous!), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
        w.Body.Children.Add(Look.Text(L.T("Nowy klucz serwera:"), 12, muted: true));
        w.Body.Children.Add(new TextBox { Text = $"{q.Algorithm}\n{q.Sha256}", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace") });
        w.Body.Children.Add(Look.Text(TrustText.ServerHelp(q), 12, muted: true));
        // Zmieniony klucz: zgoda tylko po zaznaczeniu, że sprawdzono nowy odcisk.
        var understood = new CheckBox { Content = L.T("Sprawdziłem nowy odcisk na serwerze i chcę zastąpić stary klucz") };
        w.Body.Children.Add(understood);
        bool trust = false;
        var yes = w.AddButton(L.T("Zastąp klucz i połącz"), () => { trust = true; w.Close(true); });
        void Allow() => Pieces.Enable(yes, understood.IsChecked == true, L.T("Najpierw porównaj odcisk z serwerem i zaznacz pole nad przyciskami."));
        Allow();
        understood.IsCheckedChanged += (_, _) => Allow();
        w.AddButton(L.T("Anuluj"), () => w.Close(false), primary: true);
        await w.ShowOverAsync(owner); // połączenie może wracać, gdy okno jest schowane w tle
        return trust;
    }

    /// <summary>FTPS i WebDAV: certyfikat, któremu system nie ufa (np. samopodpisany na NAS-ie). True = ufam.</summary>
    public static Task<bool> TrustCertificate(Window owner, CertificateQuestion q) =>
        new TrustWindow(q.Connection.Host, TrustText.Certificate(q), TrustText.CertificateProblem(q), "SHA256:" + q.Sha256, TrustText.CertificateHelp(q)).AskAsync(owner);

    /// <summary>
    /// Pytanie „gio mount” przy podłączaniu dysku (certyfikat serwera): treść i odpowiedzi od gio oraz wynik porównania
    /// odcisku z zapamiętanym. Wynik: numer odpowiedzi od 0 albo -1 (zamknięte okno).
    /// </summary>
    public static async Task<int> AskGio(Window owner, string host, GioQuestion q)
    {
        bool different = q.Certificate == GioCertificate.Different;
        DialogWindow w;
        var understood = new CheckBox { Content = L.T("Sprawdziłem certyfikat na serwerze i mimo to chcę kontynuować") };
        if (different || q.Certificate == GioCertificate.Same)
        {
            w = new DialogWindow(L.T($"Podłączanie dysku z {host}"), 620);
            var title = Look.Text(different ? L.T("To inny certyfikat niż ten, któremu ufasz") : L.T("To ten sam serwer, któremu już ufasz"), 16, bold: true);
            w.Body.Children.Add(title);
            var note = Look.Text(different
                ? L.T("System widzi pod tym adresem inny certyfikat niż ten, który zapamiętał program. To może oznaczać podsłuch połączenia (atak „man in the middle”) albo nowy certyfikat na serwerze.")
                : L.T("System pyta o zaufanie osobno, ale odcisk certyfikatu zgadza się z tym, który zapamiętał program. Możesz podłączyć dysk."), 13);
            if (different) title.Foreground = note.Foreground = Look.Error;
            w.Body.Children.Add(note);
            w.Body.Children.Add(Look.Text(different ? L.T("Zapamiętany odcisk:") : L.T("Odcisk:"), 12, muted: true));
            w.Body.Children.Add(Pieces.Fingerprint(different ? q.Saved ?? "" : q.Fingerprint ?? "", 13));
            if (different)
            {
                w.Body.Children.Add(Look.Text(L.T("Teraz widzi:"), 12, muted: true));
                w.Body.Children.Add(Pieces.Fingerprint(q.Fingerprint ?? "", 13));
                w.Body.Children.Add(understood); // jak przy zmienionym kluczu SSH: zgoda dopiero po zaznaczeniu
            }
        }
        else w = new TrustWindow(host, L.T("System pyta, czy temu serwerowi można ufać, a program nie ma zapamiętanego certyfikatu, z którym mógłby go porównać."), null, q.Fingerprint, TrustText.GioHelp(q));
        int chosen = -1;
        for (int i = 0; i < q.Choices.Count; i++)
        {
            int index = i;
            // Domyślna jest zgoda, chyba że certyfikat jest inny: wtedy ostatnia odpowiedź (odmowa).
            var b = w.AddButton(q.Choices[i] switch { "Yes" => L.T("Ufam, podłącz"), "No" => L.T("Anuluj"), var other => other }, () => { chosen = index; w.Close(true); }, primary: i == (different ? q.Choices.Count - 1 : 0));
            if (different && i == 0)
            {
                void Allow() => Pieces.Enable(b, understood.IsChecked == true, L.T("Najpierw porównaj odcisk z serwerem i zaznacz pole nad przyciskami."));
                Allow();
                understood.IsCheckedChanged += (_, _) => Allow();
            }
        }
        await w.ShowOverAsync(owner);
        return chosen;
    }

    /// <summary>Hasło do konta albo do klucza; null = anulowano.</summary>
    public static async Task<SecretAnswer?> AskSecret(Window owner, SecretQuestion q, bool canRemember)
    {
        var c = q.Connection;
        var w = new DialogWindow(q.ForKey ? L.T("Hasło do klucza") : L.T("Hasło"), 640);
        AddText(w, q.ForKey ? L.T($"Hasło do klucza {Path.GetFileName(q.KeyPath)} ({c.User}@{c.Host})") : L.T($"Hasło dla {c.User}@{c.Host}"));
        if (q.Error != null) w.Body.Children.Add(new TextBlock { Text = q.Error, Foreground = Look.Error, TextWrapping = TextWrapping.Wrap });
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        // Bez secret-tool i bez hasła głównego pole jest szare, a pod nim powód i przycisk instalacji.
        var remember = Pieces.Remember(w, canRemember, out var rememberView);
        if (q.CanRemember) w.Body.Children.Add(rememberView);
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
            w.Body.Children.Add(Look.Text(L.T("Nie pamiętasz hasła do klucza? Anuluj, a potem prawy klik na hoście (sekcja „Hosty”) → „Klucze SSH…” → „Więcej ▾” → „Przełącz … na hasło konta…”."), 12, muted: true));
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

    /// <summary>Coś się nie udało, a można spróbować jeszcze raz. True = spróbuj ponownie.</summary>
    public static Task<bool> Retry(Window owner, string title, string text)
    {
        ErrorLog.WriteShown(text);
        return Confirm(owner, title, text, L.T("Spróbuj ponownie"), L.T("Zamknij"));
    }

    /// <summary>Pytanie o jedną wartość; null = anulowano.</summary>
    /// <param name="ok">Co się stanie po zatwierdzeniu („Utwórz”, „Zmień nazwę”).</param>
    /// <param name="check">
    /// Dlaczego wpisanego tekstu nie da się przyjąć (null = jest dobry). Powód stoi pod polem od razu w trakcie pisania, a przycisk
    /// jest szary, więc zła wartość nie wraca jako osobny komunikat po zamknięciu okna.
    /// </param>
    public static async Task<string?> Input(Window owner, string title, string prompt, string initial, bool selectWithoutExtension = false, string? ok = null, Func<string, string?>? check = null)
    {
        var w = new DialogWindow(title, 480);
        AddText(w, prompt);
        var box = new TextBox { Text = initial };
        w.Body.Children.Add(box);
        string? result = null;
        var yes = w.AddButton(ok ?? "OK", () =>
        {
            result = box.Text ?? "";
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        if (check != null)
        {
            var why = Steady.Lines(Look.Text("", 12), 2);
            w.Body.Children.Add(why);
            void Check()
            {
                var text = (box.Text ?? "").Trim();
                why.Text = check(text) ?? "";
                why.Foreground = text.Length == 0 ? Look.Muted : Look.Error;
                yes.IsEnabled = why.Text.Length == 0;
            }
            box.TextChanged += (_, _) => Check();
            Check();
        }
        w.Opened += (_, _) =>
        {
            box.Focus();
            int len = selectWithoutExtension ? Path.GetFileNameWithoutExtension(initial).Length : initial.Length;
            if (len == 0) len = initial.Length;
            box.SelectionStart = 0;
            box.SelectionEnd = len;
        };
        await w.ShowOverAsync(owner);
        return result;
    }

    static void AddText(DialogWindow w, string text) => w.Body.Children.Add(Look.Text(SystemMessages.Explain(text)));

}

/// <summary>Okno "etykieta: wartość" z kopiowaniem (hash, pochodzenie pliku, xattr).</summary>
public sealed class InfoWindow : DialogWindow
{
    readonly Grid _rows = new() { ColumnDefinitions = new ColumnDefinitions("170,*,Auto"), RowSpacing = 6 };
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
            var copy = Pieces.CopyButton(() => v.Text ?? "");
            copy.Margin = new Thickness(6, 0, 0, 0);
            copy.VerticalAlignment = VerticalAlignment.Top;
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
    readonly ListBox _list = Pieces.Rows(260);
    readonly Variants _listArea;
    readonly Control _empty = Pieces.Empty(L.T("Nie ma jeszcze żadnej własnej akcji. Kliknij „Dodaj…”."));
    Button _edit = null!, _remove = null!, _up = null!, _down = null!;

    public CustomActionsWindow(MenuConfig menu) : base(L.T("Własne akcje menu"), 640)
    {
        _menu = menu;
        Body.Children.Add(Look.Text(L.T("Akcje pojawiają się w menu pod prawym klikiem. Zmienne: {path}, {paths}, {dir}, {name}, {nameNoExt}, {ext}."), 13, muted: true));
        _listArea = new Variants(_list, _empty);
        Body.Children.Add(_listArea);
        _list.ItemTemplate = Pieces.ShortText;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Look.Button(L.T("Dodaj…"), async () => await Edit(null)));
        buttons.Children.Add(_edit = Look.Button(L.T("Edytuj…"), async () => await Edit(_list.SelectedIndex)));
        buttons.Children.Add(_remove = Look.Button(L.T("Usuń"), async () => await Remove()));
        buttons.Children.Add(_up = Look.Button(L.T("W górę"), () => Move(-1)));
        buttons.Children.Add(_down = Look.Button(L.T("W dół"), () => Move(1)));
        _list.SelectionChanged += (_, _) => Enable();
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
        _listArea.Show(_menu.CustomActions.Count > 0 ? _list : _empty);
        Enable();
    }

    void Enable()
    {
        int i = _list.SelectedIndex;
        var none = L.T("Najpierw wybierz akcję z listy.");
        Pieces.Enable(_edit, i >= 0, none);
        Pieces.Enable(_remove, i >= 0, none);
        Pieces.Enable(_up, i > 0, i < 0 ? none : L.T("Ta akcja jest już na górze."));
        Pieces.Enable(_down, i >= 0 && i < _menu.CustomActions.Count - 1, i < 0 ? none : L.T("Ta akcja jest już na dole."));
    }

    async Task Remove()
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        if (!await Dialogs.Confirm(this, L.T("Własne akcje menu"), L.T($"Usunąć akcję „{_menu.CustomActions[i].Name}”? Zniknie z menu po kliknięciu „Zapisz”."), L.T("Usuń"), L.T("Anuluj"))) return;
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
        var admin = new CheckBox { Content = L.T("Uruchom jako administrator (system zapyta o hasło)"), IsChecked = action.RunAsAdmin };
        ToolTip.SetTip(admin, L.T("Uruchamiane przez pkexec."));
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
        var why = Steady.Lines(Look.Text("", 12, muted: true), 1);
        Body.Children.Add(why);

        var save = AddButton(L.T("Zapisz"), () =>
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
        void Check()
        {
            why.Text = string.IsNullOrWhiteSpace(name.Text) ? L.T("Wpisz nazwę, pod którą akcja ma być w menu.")
                : string.IsNullOrWhiteSpace(program.Text) ? L.T("Wpisz program, który akcja ma uruchomić.") : "";
            Pieces.Enable(save, why.Text.Length == 0, why.Text);
        }
        name.TextChanged += (_, _) => Check();
        program.TextChanged += (_, _) => Check();
        Check();
    }
}
