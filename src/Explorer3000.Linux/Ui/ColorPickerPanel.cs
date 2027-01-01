using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Wybór koloru: pole nasycenia i jasności, suwak barwy, przezroczystość i zapis „#RRGGBB”. Własny, bo do jednego okna
/// nie warto dokładać osobnej biblioteki.
/// </summary>
sealed class ColorPickerPanel : StackPanel
{
    const double Side = 240, Tall = 150;

    readonly Border _hueLayer = new();
    readonly Border _dot = new() { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(2), BorderBrush = Brushes.White, BoxShadow = BoxShadows.Parse("0 0 2 1 #99000000"), IsHitTestVisible = false };
    readonly Slider _hue = new() { Minimum = 0, Maximum = 359, Width = Side };
    readonly Slider _alpha = new() { Minimum = 0, Maximum = 100, Width = Side };
    readonly TextBox _hex = new() { Width = 120 };
    double _h, _s, _v;
    byte _a;
    bool _updating;

    public event Action<Argb>? Changed;

    /// <param name="opaque">Kolor bez przezroczystości (tło okna): bez suwaka krycia.</param>
    public ColorPickerPanel(Argb color, bool opaque)
    {
        Spacing = 6;
        Width = Side;
        static LinearGradientBrush Gradient(RelativePoint to, Color a, Color b) => new()
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = to, GradientStops = { new GradientStop(a, 0), new GradientStop(b, 1) },
        };
        var field = new Canvas { Width = Side, Height = Tall, ClipToBounds = true, Cursor = new Cursor(StandardCursorType.Cross) };
        foreach (var layer in new[]
                 {
                     _hueLayer,
                     new Border { Background = Gradient(new RelativePoint(1, 0, RelativeUnit.Relative), Colors.White, Color.FromArgb(0, 255, 255, 255)) },
                     new Border { Background = Gradient(new RelativePoint(0, 1, RelativeUnit.Relative), Color.FromArgb(0, 0, 0, 0), Colors.Black) },
                 })
        {
            layer.Width = Side;
            layer.Height = Tall;
            layer.CornerRadius = new CornerRadius(4);
            field.Children.Add(layer);
        }
        field.Children.Add(_dot);
        void Pick(PointerEventArgs e)
        {
            var p = e.GetPosition(field);
            _s = Math.Clamp(p.X / Side, 0, 1);
            _v = 1 - Math.Clamp(p.Y / Tall, 0, 1);
            Push();
        }
        field.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(field).Properties.IsLeftButtonPressed) return;
            e.Pointer.Capture(field);
            Pick(e);
        };
        field.PointerMoved += (_, e) =>
        {
            if (ReferenceEquals(e.Pointer.Captured, field)) Pick(e);
        };
        field.PointerReleased += (_, e) => e.Pointer.Capture(null);
        Children.Add(field);

        var rainbow = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(Look.ToColor(Argb.FromHsv(i * 60, 1, 1)), i / 6.0));
        Children.Add(new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = rainbow, Margin = new Thickness(0, 4, 0, -8) });
        Avalonia.Automation.AutomationProperties.SetName(_hue, L.T("Barwa"));
        Children.Add(_hue);
        _hue.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            _h = e.NewValue;
            Push();
        };
        if (!opaque)
        {
            var percent = Steady.Room(Look.Text("", 12, muted: true), L.T($"Krycie: {100:0}%"));
            _alpha.ValueChanged += (_, e) =>
            {
                percent.Text = L.T($"Krycie: {e.NewValue:0}%");
                if (_updating) return;
                _a = (byte)Math.Round(e.NewValue * 2.55);
                Push();
            };
            Avalonia.Automation.AutomationProperties.SetName(_alpha, L.T("Krycie"));
            Children.Add(percent);
            _alpha.Margin = new Thickness(0, -8, 0, 0);
            Children.Add(_alpha);
        }
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(Look.Text(L.T("Zapis"), 13));
        ToolTip.SetTip(_hex, opaque ? L.T("Sześć cyfr szesnastkowych, np. #12907F") : L.T("Sześć cyfr szesnastkowych, np. #12907F, albo osiem z kryciem na początku, np. #8012907F"));
        Avalonia.Automation.AutomationProperties.SetName(_hex, L.T("Zapis"));
        line.Children.Add(_hex);
        Children.Add(line);
        _hex.TextChanged += (_, _) =>
        {
            if (_updating || !Argb.TryParse(_hex.Text, out var typed)) return;
            Take(opaque ? typed.WithAlpha(255) : typed);
            Refresh(text: false);
            Changed?.Invoke(Value);
        };
        Take(color);
        Refresh(text: true);
    }

    public Argb Value => Argb.FromHsv(_h, _s, _v, _a);

    void Take(Argb c)
    {
        var (h, s, v) = c.ToHsv();
        if (s > 0) _h = h; // szary nie ma barwy: suwak zostaje tam, gdzie był
        (_s, _v, _a) = (s, v, c.A);
    }

    void Push()
    {
        Refresh(text: true);
        Changed?.Invoke(Value);
    }

    void Refresh(bool text)
    {
        _updating = true;
        _hueLayer.Background = new SolidColorBrush(Look.ToColor(Argb.FromHsv(_h, 1, 1)));
        _dot.Background = new SolidColorBrush(Look.ToColor(Value.WithAlpha(255)));
        Canvas.SetLeft(_dot, _s * Side - 7);
        Canvas.SetTop(_dot, (1 - _v) * Tall - 7);
        _hue.Value = Math.Min(_h, _hue.Maximum);
        _alpha.Value = Math.Round(_a / 2.55);
        if (text) _hex.Text = Value.ToString();
        _updating = false;
    }
}
