using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Controls;

/// <summary>
/// Postęp synchronizacji jak w FreeFileSync: osobno dane (bajty) i elementy, każde z paskiem, prędkością
/// i wykresem prędkości w czasie, plus czas trwania i szacowany czas do końca.
/// </summary>
public sealed class SyncProgressPanel : StackPanel
{
    readonly Metric _bytes;
    readonly Metric _items;
    readonly TextBlock _time = Text(13, secondary: true);
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Stopwatch _clock = new();
    SyncSpeedMeter _meter = new();
    SyncProgress? _last;

    public SyncProgressPanel()
    {
        _bytes = new Metric(L.T("Dane"), Look.GraphData);
        _items = new Metric(L.T("Elementy"), Look.GraphFiles);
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
        _bytes.Graph.SetValues(Array.Empty<double>());
        _items.Graph.SetValues(Array.Empty<double>());
        Sample();
    }

    public void Report(SyncProgress p)
    {
        _last = p;
        _bytes.Bar.Value = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal * 1000 : p.ItemsTotal > 0 && p.ItemsDone == p.ItemsTotal ? 1000 : 0;
        _items.Bar.Value = p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal * 1000 : 0;
        _bytes.Amount.Text = p.BytesTotal > 0 ? L.T($"{Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)}") : L.T("nic do kopiowania");
        _items.Amount.Text = L.T($"{p.ItemsDone:N0} z {p.ItemsTotal:N0}");
    }

    void Sample()
    {
        var t = _clock.Elapsed;
        if (_last is { } p)
        {
            _meter.Add(t.TotalSeconds, p.BytesDone, p.ItemsDone);
            _bytes.Rate.Text = SyncSpeedMeter.Rate(_meter.BytesPerSecond);
            _items.Rate.Text = L.T($"{_meter.ItemsPerSecond:0.#} elementów/s");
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
        _items.Rate.Text = L.T($"średnio {items / secs:0.#} elementów/s");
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
        public readonly TextBlock Amount = Text(13);
        public readonly TextBlock Rate = Text(16, bold: true);
        public readonly ProgressBar Bar = new() { Height = 6, Maximum = 1000, Margin = new Thickness(0, 8, 0, 0) };
        public readonly SpeedGraph Graph = new() { Height = 72, Margin = new Thickness(16, 0, 0, 0) };

        public Metric(string title, SolidColorBrush color)
        {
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
    }
}
