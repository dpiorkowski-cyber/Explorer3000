using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Explorer3000.Controls;

/// <summary>
/// Karty jedna nad drugą od prawego dolnego rogu. Każda trzyma swoje miejsce do końca: gdy inna zniknie albo dojdzie nowa,
/// reszta nie skacze i „Przerwij” nie ucieka spod kursora. Gdy brakuje wysokości, następna kolumna staje obok.
/// Sam zajmuje całe miejsce, ale bez tła: kliknięcia obok kart trafiają w to, co jest pod nim.
/// </summary>
public sealed class CardStack : Panel
{
    /// <summary>Jedna wysokość każdej karty: dzięki niej dołożenie karty innego rodzaju nie rusza tych, które już stoją.</summary>
    public const double CardHeight = 72;

    readonly List<UIElement?> _places = new();

    protected override Size MeasureOverride(Size available)
    {
        for (int i = 0; i < _places.Count; i++)
            if (_places[i] is { } gone && !Children.Contains(gone)) _places[i] = null;
        foreach (UIElement card in Children)
        {
            card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (_places.Contains(card)) continue;
            int free = _places.IndexOf(null);
            if (free < 0) _places.Add(card);
            else _places[free] = card;
        }
        while (_places.Count > 0 && _places[^1] == null) _places.RemoveAt(_places.Count - 1);
        return default;
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (Children.Count == 0) return size;
        // Miejsca tej samej wielkości: karty mają stałą liczbę linii.
        var cards = Children.Cast<UIElement>().ToList();
        var card = new Size(cards.Max(c => c.DesiredSize.Width), cards.Max(c => c.DesiredSize.Height));
        int rows = Math.Max(1, (int)(size.Height / card.Height));
        for (int i = 0; i < _places.Count; i++)
            _places[i]?.Arrange(new Rect(size.Width - card.Width * (i / rows + 1), size.Height - card.Height * (i % rows + 1), card.Width, card.Height));
        return size;
    }
}

/// <summary>
/// Karta postępu długiej operacji (kopiowanie z serwera i na serwer, pobieranie pliku) w prawym dolnym rogu okna:
/// tytuł, bieżący plik, pasek i przycisk „Przerwij”. Kilka operacji naraz = kilka kart jedna nad drugą.
/// </summary>
public sealed class ProgressCard : Border, IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly TextBlock _title = Steady.Line(new TextBlock { FontWeight = FontWeights.SemiBold });
    readonly TextBlock _detail = Steady.Line(new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 6) });
    readonly ProgressBar _bar = new() { Height = 4, Minimum = 0, Maximum = 1000, IsIndeterminate = true };
    readonly Button _cancel = new() { Content = L.T("Przerwij"), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Panel _host;
    readonly DispatcherTimer? _delay;
    bool _closed;

    public CancellationToken Token => _cts.Token;

    /// <summary>Po zniknięciu karty (operacja skończona).</summary>
    public Action? Closed;

    /// <param name="delayMs">Karta pojawia się dopiero po tym czasie (krótkie operacje jej nie pokazują).</param>
    public ProgressCard(Panel host, string title, int delayMs)
    {
        _host = host;
        _title.Text = title;
        Width = 380;
        Height = CardStack.CardHeight;
        Margin = new Thickness(0, 8, 0, 0);
        Padding = new Thickness(14, 10, 14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "E3AccentTextBrush");
        _detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var text = new StackPanel();
        text.Children.Add(_title);
        text.Children.Add(_detail);
        text.Children.Add(_bar);
        var row = new DockPanel();
        DockPanel.SetDock(_cancel, Dock.Right);
        row.Children.Add(_cancel);
        row.Children.Add(text);
        Child = row;

        ToolTipService.SetShowOnDisabled(_cancel, true);
        _cancel.Click += (_, _) => Cancel();
        if (delayMs <= 0)
        {
            _host.Children.Add(this);
        }
        else
        {
            _delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
            _delay.Tick += (_, _) =>
            {
                _delay.Stop();
                if (!_closed) _host.Children.Add(this);
            };
            _delay.Start();
        }
    }

    public void Cancel()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        _cancel.IsEnabled = false;
        _detail.Text = L.T("Przerywanie…");
    }

    /// <param name="fraction">0…1 albo null (postęp nieznany).</param>
    public void Report(string detail, double? fraction)
    {
        if (_closed || _cts.IsCancellationRequested) return;
        _detail.Text = detail;
        _bar.IsIndeterminate = fraction == null;
        if (fraction is double f) _bar.Value = Math.Clamp(f, 0, 1) * 1000;
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _delay?.Stop();
        _host.Children.Remove(this); // układ: pozostałe karty trzymają swoje miejsca (CardStack)
        Closed?.Invoke();
    }
}
