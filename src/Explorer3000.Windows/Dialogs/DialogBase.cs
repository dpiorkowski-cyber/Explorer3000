using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Wspólna podstawa okien budowanych w kodzie: pasek tytułu WPF-UI + treść.</summary>
public abstract class DialogBase : FluentWindow
{
    protected DialogBase(string title, double width)
    {
        Title = title;
        Width = width;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        // „Zawsze na wierzchu”: okna bez właściciela (panel, historia, synchronizacja) inaczej chowałyby się pod głównym.
        Topmost = App.Config?.AlwaysOnTop == true;
        ContentRendered += (_, _) => _rendered = true;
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

    bool _fitScreen;

    protected void SetBody(UIElement body)
    {
        // Okno dopasowane do treści bywa wyższe niż mały ekran (np. „Nowy host” na 1366×768: „Zapisz” poza ekranem):
        // wtedy treść się przewija. Okna z własnym MaxHeight albo ScrollViewerem radzą sobie same.
        if (SizeToContent == SizeToContent.Height && double.IsPositiveInfinity(MaxHeight) && body is not ScrollViewer)
        {
            MaxHeight = SystemParameters.WorkArea.Height - 20;
            _fitScreen = true;
        }
        if (_fitScreen && body is not ScrollViewer)
            body = new ScrollViewer { Content = body, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new DockPanel();
        root.SetResourceReference(Panel.BackgroundProperty, "E3WindowBrush");
        var bar = new TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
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
