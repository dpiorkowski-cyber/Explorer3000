using Explorer3000.Controls;
using Explorer3000.Services;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Wspólna podstawa okien budowanych w kodzie: pasek tytułu WPF-UI + treść.</summary>
public abstract class DialogBase : FluentWindow
{
    protected DialogBase(string title, double width)
    {
        Title = title;
        Width = width;
        MinWidth = MinHeight = 0; // motyw daje oknom co najmniej 460 na 320: pod krótkim pytaniem zostawała pusta połowa okna
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        // „Zawsze na wierzchu”: okna bez właściciela (panel, historia, synchronizacja) inaczej chowałyby się pod głównym.
        Topmost = App.Config?.AlwaysOnTop == true;
        ContentRendered += (_, _) =>
        {
            _rendered = true;
            if (_height <= 0) return;
            Height = ActualHeight;
            SizeToContent = SizeToContent.Manual;
        };
        // Dopiero po ułożeniu: w samym SizeChanged okno systemu ma jeszcze stary rozmiar, a Top bywa nieustalone.
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(KeepOnScreen, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Okno dopasowane do treści, które urosło po otwarciu (np. szczegóły udostępnienia: hasło i kod QR dochodzą po
    /// chwili), rośnie w dół i chowało przyciski pod krawędzią ekranu: wtedy przesuwa się w górę.
    /// </summary>
    void KeepOnScreen()
    {
        if (!IsVisible || SizeToContent == SizeToContent.Manual || WindowState != WindowState.Normal || double.IsNaN(Top)) return;
        var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
        double top = Math.Max(screen.Top / scale, Math.Min(Top, screen.Bottom / scale - ActualHeight));
        if (top < Top) Top = top;
    }

    bool _rendered, _closeWhenRendered;

    /// <summary>
    /// Zamknięcie okna, które pokazało się, ale jeszcze się nie narysowało (np. okno postępu szybkiej kopii), czeka
    /// na pierwsze narysowanie. Inaczej pasek tytułu WPF-UI w ContentRendered pyta o uchwyt zamkniętego już okna
    /// i rzuca „Wartość zero parametru Hwnd nie jest prawidłowa”.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _rendered || !IsVisible) return;
        e.Cancel = true;
        if (_closeWhenRendered) return;
        _closeWhenRendered = true;
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(Close);
    }

    readonly DockPanel _root = new();
    Notice? _status;

    /// <summary>
    /// Miejsce na wynik albo błąd, zawsze widoczne nad przyciskami, poza przewijaną częścią. Pierwsze użycie musi być
    /// w trakcie budowania okna, bo dopiero ono rezerwuje miejsce; wysokość ustala <see cref="StatusLines"/>.
    /// W oknie z własnym układem (przyciski nie są ostatnim wierszem treści) lepszy jest zwykły <see cref="Notice"/> nad nimi.
    /// </summary>
    public Notice Status
    {
        get
        {
            if (_status != null) return _status;
            _status = new Notice(StatusLines) { Margin = new Thickness(20, 0, 20, 10) };
            DockPanel.SetDock(_status, Dock.Bottom);
            if (_root.Children.Count > 0) _root.Children.Insert(_root.Children.Count - 1, _status); // układ: raz, przy budowaniu okna, zanim dostanie rozmiar
            return _status;
        }
    }

    /// <summary>Ile linii ma <see cref="Status"/>. Ustawiać przed pierwszym użyciem.</summary>
    public int StatusLines { get; init; } = 2;

    /// <summary>
    /// Zdanie obok przycisków: co się stanie po kliknięciu głównego. Zajmuje miejsce do przycisków, dłuższe się skraca.
    /// Pierwsze użycie przed <see cref="SetBody"/>.
    /// </summary>
    public TextBlock Hint => _hint ??= new Func<TextBlock>(() =>
    {
        var t = Steady.Line(Label("", secondary: true, size: 13));
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(0, 16, 16, 0); // jak odstęp nad przyciskami
        return t;
    })();

    TextBlock? _hint;

    /// <summary>Główny przycisk okna: robi to samo co Enter.</summary>
    protected static Button Primary(string text, Action run) => Button(text, run, primary: true);

    protected static Button Button(string text, Action run, bool primary = false)
    {
        var b = primary
            ? new Wpf.Ui.Controls.Button { Content = text, MinWidth = 90, Appearance = ControlAppearance.Primary, IsDefault = true }
            : new Button { Content = text, MinWidth = 90 };
        b.Click += (_, _) => run();
        return b;
    }

    /// <summary>Czerwony przycisk dla tego, czego nie da się cofnąć („Usuń trwale”). Enter nigdy go nie naciska.</summary>
    protected static Button Danger(string text, Action run)
    {
        var b = new Wpf.Ui.Controls.Button
        {
            Content = text, MinWidth = 90, Background = Look.Danger, MouseOverBackground = Look.Danger, PressedBackground = Look.Danger,
            Foreground = Look.OnDanger, PressedForeground = Look.OnDanger, BorderBrush = Look.Danger, MouseOverBorderBrush = Look.Danger, PressedBorderBrush = Look.Danger,
        };
        b.Click += (_, _) => run();
        return b;
    }

    protected static Button Cancel(string? text = null) => new() { Content = text ?? L.T("Anuluj"), MinWidth = 90, IsCancel = true };

    /// <summary>Ostatni wiersz okna. Wyjście bez zmian („Anuluj”, „Zamknij”) stoi zawsze na końcu, w każdym oknie w tym samym miejscu.</summary>
    protected static StackPanel Buttons(params UIElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var b in buttons)
        {
            if (row.Children.Count > 0 && b is FrameworkElement next) next.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(b);
        }
        return row;
    }

    readonly List<UIElement> _later = new();
    double _height;

    /// <summary>
    /// Okno ma jeden rozmiar od otwarcia do zamknięcia: klikanie w środku go nie zmienia, a dłuższa treść się przewija.
    /// Wysokość bierze się z treści przy otwarciu razem z tym, co pokaże się później: ukrytymi komunikatami o błędach
    /// (same) i elementami podanymi tutaj. Miejsce na treść, której przy otwarciu jeszcze nie ma, daje <c>MinHeight</c>.
    /// </summary>
    protected void Reserve(params UIElement[] later) => _later.AddRange(later);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (SizeToContent != SizeToContent.Height) return base.MeasureOverride(availableSize);
        // Układ liczy się kilka razy, zanim okno się pokaże: wysokość z pierwszego razu obowiązuje do końca.
        if (_height > 0) return new Size(base.MeasureOverride(availableSize).Width, _height);
        var errors = Texts(this).Where(t => t.Visibility == Visibility.Collapsed && ReferenceEquals(t.Foreground, Look.Error)).ToList();
        foreach (var error in errors)
            error.IsVisibleChanged += (_, _) =>
            {
                if (error.IsVisible) Dispatcher.InvokeAsync(error.BringIntoView, System.Windows.Threading.DispatcherPriority.Background);
            };
        var hidden = _later.Concat(errors).Where(c => c.Visibility == Visibility.Collapsed).ToList();
        foreach (var c in hidden) c.Visibility = Visibility.Visible;
        var size = base.MeasureOverride(availableSize);
        foreach (var c in hidden) c.Visibility = Visibility.Collapsed;
        _height = size.Height;
        return size;
    }

    static IEnumerable<TextBlock> Texts(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is TextBlock text) yield return text;
            foreach (var deeper in Texts(child)) yield return deeper;
        }
    }

    /// <summary>
    /// Ostatni wiersz treści z przyciskami („Zapisz”, „Anuluj”): idzie na dół okna, poza przewijaną część, więc nie
    /// rusza się, gdy treść nad nim jest krótsza albo dłuższa.
    /// </summary>
    FrameworkElement? TakeFooter(UIElement body)
    {
        var rows = (body as ScrollViewer)?.Content as StackPanel ?? body as StackPanel;
        if (rows is not { Orientation: Orientation.Vertical, Children: { Count: > 1 } children }) return null;
        if (children[^1] is not FrameworkElement last || !HasDialogButton(last)) return null;
        children.Remove(last);
        var margin = rows.Margin;
        rows.Margin = new Thickness(margin.Left, margin.Top, margin.Right, 0);
        if (_hint != null)
        {
            var row = new DockPanel();
            DockPanel.SetDock(last, Dock.Right);
            row.Children.Add(last);
            row.Children.Add(_hint);
            last = row;
        }
        return new System.Windows.Controls.Border { Child = last, Margin = new Thickness(margin.Left, 0, margin.Right, margin.Bottom) };
    }

    static bool HasDialogButton(DependencyObject element) =>
        element is System.Windows.Controls.Button { IsCancel: true } or System.Windows.Controls.Button { IsDefault: true }
        || LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Any(HasDialogButton);

    bool _fitScreen;

    protected void SetBody(UIElement body)
    {
        var footer = SizeToContent == SizeToContent.Height ? TakeFooter(body) : null;
        // Okno dopasowane do treści bywa wyższe niż mały ekran (np. „Nowy host” na 1366×768: „Zapisz” poza ekranem):
        // wtedy treść się przewija. Okna z własnym MaxHeight albo ScrollViewerem radzą sobie same.
        if (SizeToContent == SizeToContent.Height && double.IsPositiveInfinity(MaxHeight))
        {
            MaxHeight = SystemParameters.WorkArea.Height - 20;
            _fitScreen = true;
        }
        if (_fitScreen && body is not ScrollViewer)
            body = new ScrollViewer { Content = body, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = _root;
        root.SetResourceReference(Panel.BackgroundProperty, "E3WindowBrush");
        var bar = new TitleBar { ShowMaximize = false, ShowMinimize = false };
        bar.SetBinding(TitleBar.TitleProperty, new System.Windows.Data.Binding(nameof(Title)) { Source = this }); // okno operacji zmienia tytuł
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        if (footer != null)
        {
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
        }
        if (_status != null) root.Children.Add(_status);
        root.Children.Add(body);
        Content = root;
    }

    /// <summary>
    /// Karta jak panele głównego okna (tło CardBackground, ramka, zaokrąglenie 8): lista w oknie odcina się od tła.
    /// Lista w środku powinna mieć przezroczyste tło i bez własnej ramki.
    /// </summary>
    internal static System.Windows.Controls.Border Card(UIElement child, Thickness? padding = null)
    {
        if (child is Control c)
        {
            c.Background = System.Windows.Media.Brushes.Transparent;
            c.BorderThickness = new Thickness(0);
        }
        var b = new System.Windows.Controls.Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Padding = padding ?? new Thickness(4),
            Child = child,
        };
        b.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        b.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return b;
    }

    protected static TextBlock Label(string text, bool secondary = false, double size = 14)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }
}
