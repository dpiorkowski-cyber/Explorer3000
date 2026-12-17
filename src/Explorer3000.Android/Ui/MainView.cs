using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Android.Services;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Główny widok: jeden panel plików na telefonie w pionie, dwa obok siebie na tablecie i w poziomie (szerokość od
/// <see cref="TwoPaneWidth"/>). Bez dostępu do pamięci - prośba o dostęp. Nad wszystkim warstwa okien (<see cref="Dialogs"/>).
/// </summary>
public sealed class MainView : Grid
{
    /// <summary>Dwa panele od tej szerokości (dp) - tablet w pionie albo telefon w poziomie.</summary>
    const double TwoPaneWidth = 700;

    readonly ContentControl _content = new();
    readonly Grid _dialogs = new();
    FilePane? _left, _right, _active;
    Grid? _panes;
    bool _two;
    TopLevel? _top;

    public MainView()
    {
        TopLevel.SetAutoSafeAreaPadding(this, false); // marginesy pasków systemu ustawia OnAttachedToVisualTree (stale, bez wyścigu przy starcie)
        Children.Add(_content);
        Children.Add(_dialogs);
        Dialogs.Attach(_dialogs);
        App.Resumed += Update;
        Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top != null) _top.BackRequested += OnBack;
        // Pasek stanu i nawigacji systemu: treść poza nimi (Avalonia robi to sama tylko dla ContentControl).
        // Avalonia podaje SafeAreaPadding jako piksele / RenderScaling, ale przy starcie RenderScaling jeszcze wynosi 1
        // (emulator: 63 zamiast 24 dp), a później już gęstość ekranu - dlatego przeliczenie przez oba.
        if (_top?.InsetsManager is { } insets)
        {
            var top = _top;
            Thickness Dp(Thickness v)
            {
                double density = global::Android.App.Application.Context.Resources?.DisplayMetrics?.Density ?? 1;
                double s = density > 0 && top.RenderScaling > 0 ? density / top.RenderScaling : 1;
                return new Thickness(v.Left / s, v.Top / s, v.Right / s, v.Bottom / s);
            }
            Margin = Dp(insets.SafeAreaPadding);
            insets.SafeAreaChanged += (_, a) => Margin = Dp(a.SafeAreaPadding);
        }
        // Klawiatura ekranowa: okna dialogowe kończą się nad nią (część zasłoniętą liczy się od dołu widoku, który ma
        // już margines paska nawigacji).
        if (_top?.InputPane is { } pane)
        {
            void Keyboard(Rect r) =>
                Dialogs.SetKeyboardHeight(r.Height <= 0 ? 0 : Math.Max(0, Bounds.Bottom - Math.Max(r.Top, 0)));
            pane.StateChanged += (_, a) =>
                Keyboard(a.NewState == Avalonia.Controls.Platform.InputPaneState.Open ? a.EndRect : default);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_top != null) _top.BackRequested -= OnBack;
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_left != null) Layout();
    }

    void OnBack(object? sender, RoutedEventArgs e)
    {
        if (Dialogs.CancelTop()) e.Handled = true;
        else if (_left != null && ReferenceEquals(_content.Content, _panes) && (_active ?? _left).HandleBack()) e.Handled = true;
    }

    /// <summary>Po starcie i po powrocie do programu (np. z ustawień, gdzie właśnie włączono dostęp).</summary>
    void Update()
    {
        if (StorageAccess.Granted)
        {
            if (_left == null)
            {
                _left = NewPane();
                _active = _left;
                _panes = new Grid();
                _content.Content = _panes;
                Layout();
            }
            else
            {
                _left.Refresh();
                if (_two) _right?.Refresh();
            }
        }
        else
        {
            _content.Content = AccessRequest();
        }
    }

    FilePane NewPane()
    {
        var pane = new FilePane();
        pane.Activated += p => _active = p;
        pane.Other = () => !_two ? null : ReferenceEquals(pane, _left) ? _right : _left;
        return pane;
    }

    /// <summary>Jeden albo dwa panele - zależnie od szerokości (obrót ekranu, tablet).</summary>
    void Layout()
    {
        bool two = Bounds.Width >= TwoPaneWidth;
        if (_panes == null || (two == _two && _panes.Children.Count > 0)) return;
        _two = two;
        _panes.Children.Clear();
        _panes.ColumnDefinitions.Clear();
        if (!two)
        {
            _panes.Children.Add(_left!);
            _active = _left;
            return;
        }
        _right ??= NewPane();
        _panes.ColumnDefinitions = new ColumnDefinitions("*,1,*");
        var line = new Border { Background = Look.LineBrush };
        Grid.SetColumn(line, 1);
        Grid.SetColumn(_right, 2);
        _panes.Children.Add(_left!);
        _panes.Children.Add(line);
        _panes.Children.Add(_right);
    }

    static Control AccessRequest()
    {
        var button = new Button
        {
            Content = L.T("Zezwól na dostęp do plików"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(16, 10),
            Classes = { "accent" },
        };
        button.Click += (_, _) =>
        {
            if (MainActivity.Current is { } activity) StorageAccess.Request(activity);
        };
        return new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "Explorer3000", FontSize = 28, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = L.T("Menedżer plików potrzebuje dostępu do wszystkich plików w telefonie i na karcie SD. Po dotknięciu przycisku włącz „Zezwól na dostęp do wszystkich plików” i wróć do programu."),
                    TextWrapping = TextWrapping.Wrap,
                },
                button,
            },
        };
    }
}
