using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>Wykres prędkości (pole pod linią), jak w oknie postępu FreeFileSync. Skala dopasowuje się do maksimum.</summary>
public sealed class SpeedGraph : Control
{
    IReadOnlyList<double> _values = Array.Empty<double>();
    ISolidColorBrush _brush = Look.GraphData;
    static readonly IPen GridPen = new Pen(Look.GraphGrid, 1);

    public ISolidColorBrush Brush
    {
        set
        {
            _brush = value;
            InvalidateVisual();
        }
    }

    public void SetValues(IReadOnlyList<double> values)
    {
        _values = values.ToArray();
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Look.GraphBack, null, new Rect(0, 0, w, h), 4, 4);
        for (int i = 1; i < 4; i++) dc.DrawLine(GridPen, new Point(0, Math.Round(h * i / 4) + 0.5), new Point(w, Math.Round(h * i / 4) + 0.5));
        if (_values.Count < 2) return;
        double max = _values.Max();
        if (max <= 0) return;
        max *= 1.15;
        double step = w / (_values.Count - 1);
        Point At(int i) => new(i * step, h - _values[i] / max * h);

        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(0, h), true);
            for (int i = 0; i < _values.Count; i++) g.LineTo(At(i));
            g.LineTo(new Point(w, h));
            g.EndFigure(true);
        }
        dc.DrawGeometry(new SolidColorBrush(_brush.Color, 1 / 3.0), null, area);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(At(0), false);
            for (int i = 1; i < _values.Count; i++) g.LineTo(At(i));
            g.EndFigure(false);
        }
        dc.DrawGeometry(null, new Pen(_brush, 1.5), line);
    }
}

/// <summary>
/// Postęp synchronizacji jak w FreeFileSync: osobno dane (bajty) i elementy, każde z paskiem, prędkością
/// i wykresem prędkości w czasie, plus czas trwania i szacowany czas do końca.
/// </summary>
public sealed class SyncProgressPanel : StackPanel
{

    readonly Metric _bytes = new(L.T("Dane"), Look.GraphData);
    readonly Metric _items = new(L.T("Elementy"), Look.GraphFiles);
    readonly TextBlock _time = Look.Text("", 13, muted: true);
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly Stopwatch _clock = new();
    SyncSpeedMeter _meter = new();
    SyncProgress? _last;

    public SyncProgressPanel()
    {
        Spacing = 12;
        Children.Add(_bytes.Root);
        Children.Add(_items.Root);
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
        _items.Root.IsVisible = p.ItemsTotal > 0; // serwer podaje tylko bajty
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

    /// <summary>Wstrzymane: czas stoi, więc przerwa nie psuje prędkości ani szacunku do końca.</summary>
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

    sealed class Metric
    {
        public readonly Grid Root = new() { ColumnDefinitions = new ColumnDefinitions("250,*") };
        public readonly TextBlock Amount = Look.Text("", 13);
        public readonly TextBlock Rate = Look.Text("", 16, bold: true);
        public readonly ProgressBar Bar = new() { Height = 6, MinHeight = 6, Minimum = 0, Maximum = 1000, Margin = new Thickness(0, 8, 0, 0) };
        public readonly SpeedGraph Graph = new() { Height = 72, Margin = new Thickness(16, 0, 0, 0) };

        public Metric(string title, ISolidColorBrush color)
        {
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(Look.Text(title, 12.5, muted: true));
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
