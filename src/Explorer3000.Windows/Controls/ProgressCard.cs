using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Explorer3000.Controls;

/// <summary>
/// Karta postępu długiej operacji (kopiowanie z serwera i na serwer, pobieranie pliku) w prawym dolnym rogu okna:
/// tytuł, bieżący plik, pasek i przycisk „Przerwij”. Kilka operacji naraz = kilka kart jedna nad drugą.
/// </summary>
public sealed class ProgressCard : Border, IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _detail = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 6) };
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
        Margin = new Thickness(0, 8, 0, 0);
        Padding = new Thickness(14, 10, 14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "E3AccentBrush");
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
        _host.Children.Remove(this);
        Closed?.Invoke();
    }
}
