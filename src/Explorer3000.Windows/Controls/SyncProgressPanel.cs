using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Controls;

/// <summary>
/// Nad czym program teraz pracuje: skąd i dokąd, każda ścieżka w swojej linii. Zawsze dwie linie. Za długa jest skrócona
/// w środku, więc widać początek i nazwę pliku. W jednym tekście długie „Z” zawijało się i spychało „Do” poza okno.
/// </summary>
public sealed class WorkPlace : StackPanel
{
    readonly MiddleText _first = new(), _second = new();

    public WorkPlace()
    {
        Children.Add(_first.Block);
        Children.Add(_second.Block);
    }

    /// <summary>Jedna albo dwie linie (<see cref="SyncProgress.Describe"/>).</summary>
    public void Show(string text)
    {
        var lines = text.Split('\n', 2);
        _first.Show(lines[0]);
        _second.Show(lines.Length > 1 ? lines[1] : "");
    }

    /// <summary>WPF umie skracać tylko koniec, a w ścieżce najważniejsza jest nazwa pliku.</summary>
    sealed class MiddleText
    {
        public readonly TextBlock Block = Steady.Line(new TextBlock { FontSize = 13, Margin = new Thickness(0, 2, 0, 0) });
        string _full = "";

        public MiddleText()
        {
            Block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Block.SizeChanged += (_, e) =>
            {
                if (e.WidthChanged) Fit();
            };
        }

        public void Show(string text)
        {
            _full = text;
            Fit();
        }

        void Fit()
        {
            double width = Block.ActualWidth;
            var shown = _full;
            if (width > 0 && !Fits(_full, width))
            {
                int low = 0, high = _full.Length - 1;
                while (low < high)
                {
                    int kept = (low + high + 1) / 2;
                    if (Fits(Cut(kept), width)) low = kept;
                    else high = kept - 1;
                }
                shown = Cut(low);
            }
            Block.Text = shown; // układ: jedna linia o stałej wysokości (Steady.Line), szerokość daje okno
            Block.ToolTip = shown == _full ? null : _full;
        }

        /// <summary>Tyle znaków z całości: trochę z początku, więcej z końca.</summary>
        string Cut(int kept) => _full[..(kept / 3)] + "…" + _full[^(kept - kept / 3)..];

        bool Fits(string text, double width) => new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Block.FontFamily, Block.FontStyle, Block.FontWeight, Block.FontStretch), Block.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace <= width;
    }
}

/// <summary>Co się nie udało: lista w miejscu o stałej wysokości. Przewija się w środku, a tekst da się zaznaczyć i skopiować.</summary>
public sealed class ErrorList : Decorator
{
    const int Most = 1000;
    readonly TextBox _text = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 13, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 0, VerticalContentAlignment = VerticalAlignment.Top,
        Style = new Style(typeof(TextBox)), // bez ramki i podświetlenia pola do pisania
    };

    public ErrorList()
    {
        _text.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        Child = _text;
    }

    public void Show(IReadOnlyList<string> errors)
    {
        // układ: rośnie tylko przewijana treść, miejsce daje rodzic
        _text.Text = string.Join("\n", errors.Take(Most).Select(e => (errors.Count > 1 ? "• " : "") + SystemMessages.Explain(e)))
            + (errors.Count > Most ? L.T($"\n… i {errors.Count - Most} więcej") : "");
        _text.ScrollToHome();
    }
}

/// <summary>
/// Postęp synchronizacji jak w FreeFileSync: osobno dane (bajty) i elementy, każde z paskiem, prędkością
/// i wykresem prędkości w czasie, plus czas trwania i szacowany czas do końca. Od początku do końca tej samej wysokości.
/// </summary>
public sealed class SyncProgressPanel : StackPanel
{
    readonly Metric _bytes;
    readonly Metric _items;
    readonly TextBlock _time = Steady.Line(Text(13, secondary: true));
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Stopwatch _clock = new();
    SyncSpeedMeter _meter = new();
    SyncProgress? _last;

    public SyncProgressPanel() : this(72) { }

    /// <param name="graphHeight">Wysokość każdego z dwóch wykresów.</param>
    public SyncProgressPanel(double graphHeight)
    {
        _bytes = new Metric(L.T("Dane"), Look.GraphData, graphHeight);
        _items = new Metric(L.T("Elementy"), Look.GraphFiles, graphHeight);
        Steady.SameWidthDigits(_time);
        Children.Add(_bytes.Root);
        Children.Add(_items.Root);
        _time.Margin = new Thickness(0, 10, 0, 0);
        Children.Add(_time);
        _timer.Tick += (_, _) => Sample();
    }

    public void Start()
    {
        _meter = new SyncSpeedMeter();
        _last = null;
        _clock.Restart();
        _timer.Start();
        _bytes.Clear();
        _items.Clear();
        Sample();
    }

    public void Report(SyncProgress p)
    {
        _last = p;
        _bytes.Bar.Value = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal * 1000 : p.ItemsTotal > 0 && p.ItemsDone == p.ItemsTotal ? 1000 : 0;
        _items.Bar.Value = p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal * 1000 : 0;
        _bytes.Amount.Text = p.BytesTotal > 0 ? L.T($"{Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)}") : L.T("nic do kopiowania");
        // Serwer i część archiwów podają tylko ilość danych.
        _items.Amount.Text = p.ItemsTotal > 0 ? L.T($"{p.ItemsDone:N0} z {p.ItemsTotal:N0}") : L.T("liczba plików nie jest znana");
    }

    void Sample()
    {
        var t = _clock.Elapsed;
        if (_last is { } p)
        {
            _meter.Add(t.TotalSeconds, p.BytesDone, p.ItemsDone);
            _bytes.Rate.Text = SyncSpeedMeter.Rate(_meter.BytesPerSecond);
            _items.Rate.Text = p.ItemsTotal > 0 ? L.T($"{_meter.ItemsPerSecond:0.#} elementów/s") : "";
            _bytes.Graph.SetValues(_meter.ByteRateHistory);
            _items.Graph.SetValues(_meter.ItemRateHistory);
            var rem = _meter.Remaining(t.TotalSeconds, p.BytesDone, p.BytesTotal, p.ItemsDone, p.ItemsTotal);
            var left = rem is { } r ? L.T($"ok. {SyncSpeedMeter.Clock(r)}") : L.T("szacowanie…");
            _time.Text = L.T($"Czas: {SyncSpeedMeter.Clock(t)}    Pozostało: {left}");
        }
        else
        {
            _time.Text = L.T($"Czas: {SyncSpeedMeter.Clock(t)}");
        }
    }

    /// <summary>Koniec: zatrzymuje zegar, pokazuje średnie prędkości i łączny czas.</summary>
    public void Finish(SyncResult result) =>
        Finish(result.Bytes, result.Copied + result.Overwritten + result.Deleted + result.CreatedDirs, result.Duration);

    /// <summary>Koniec (też kopiowanie): zatrzymuje zegar, pokazuje średnie prędkości i łączny czas.</summary>
    public void Finish(long bytes, int items, TimeSpan duration)
    {
        _timer.Stop();
        Sample();
        _clock.Stop();
        double secs = Math.Max(duration.TotalSeconds, 0.001);
        _bytes.Rate.Text = L.T($"średnio {SyncSpeedMeter.Rate(bytes / secs)}");
        _items.Rate.Text = items > 0 ? L.T($"średnio {items / secs:0.#} elementów/s") : "";
        _time.Text = L.T($"Czas: {SyncSpeedMeter.Clock(duration)}");
    }

    public void Stop() => _timer.Stop();

    /// <summary>Wstrzymana operacja: czas i prędkość stoją.</summary>
    public void Pause()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _clock.Stop();
        _bytes.Rate.Text = _items.Rate.Text = "";
        _time.Text = L.T($"Czas: {SyncSpeedMeter.Clock(_clock.Elapsed)}");
    }

    public void Resume()
    {
        if (_timer.IsEnabled || _clock.Elapsed == TimeSpan.Zero) return;
        _clock.Start();
        _timer.Start();
    }

    static TextBlock Text(double size, bool secondary = false, bool bold = false)
    {
        var t = new TextBlock { FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }

    sealed class Metric
    {
        public readonly Grid Root = new() { Margin = new Thickness(0, 12, 0, 0) };
        public readonly TextBlock Amount = Steady.Line(Text(13));
        public readonly TextBlock Rate = Steady.Line(Text(16, bold: true));
        public readonly ProgressBar Bar = new() { Height = 6, MinHeight = 6, Maximum = 1000, Margin = new Thickness(0, 8, 0, 0) };
        public readonly SpeedGraph Graph = new() { Margin = new Thickness(16, 0, 0, 0) };

        public Metric(string title, SolidColorBrush color, double height)
        {
            Steady.SameWidthDigits(Rate);
            Steady.SameWidthDigits(Amount);
            Graph.Height = height;
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = Text(12.5, secondary: true);
            head.Text = title;
            left.Children.Add(head);
            left.Children.Add(Rate);
            left.Children.Add(Amount);
            Bar.Foreground = color;
            left.Children.Add(Bar);
            Graph.Brush = color;
            Grid.SetColumn(Graph, 1);
            Root.Children.Add(left);
            Root.Children.Add(Graph);
        }

        public void Clear()
        {
            Bar.Value = 0;
            Rate.Text = Amount.Text = "";
            Graph.SetValues([]);
        }
    }
}
