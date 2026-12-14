using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Postęp kopiowania / przenoszenia (Ctrl+V, przeciąganie) - wygląda jak okno synchronizacji: dane i elementy
/// z prędkością i wykresem, czas do końca, bieżący plik „Z / Do”, „Przerwij”. Okno pojawia się dopiero, gdy
/// operacja trwa dłużej niż chwilę (szybkie kopie nie mrugają oknem) i zamyka się samo po zakończeniu.
/// </summary>
public sealed class TransferProgressDialog : DialogBase
{
    readonly TextBlock _title;
    readonly TextBlock _info;
    readonly ProgressBar _bar = new() { Height = 6, Margin = new Thickness(0, 10, 0, 0), IsIndeterminate = true };
    readonly Controls.SyncProgressPanel _progress = new() { Visibility = Visibility.Collapsed };
    readonly Button _cancel = new() { Content = "Przerwij", MinWidth = 110 };
    readonly CancellationTokenSource _cts = new();
    readonly string _noun;
    bool _running = true;

    public CancellationToken Token => _cts.Token;

    public TransferProgressDialog(string noun, string what, string target) : base($"{noun}: {what} → {target}", 900)
    {
        _noun = noun;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _title = Label($"{noun}: liczenie danych…");
        _title.FontWeight = FontWeights.SemiBold;
        _title.FontSize = 15;
        _info = Label($"{what} → {target}", secondary: true, size: 13);
        _info.Margin = new Thickness(0, 6, 0, 0);

        _cancel.Click += (_, _) =>
        {
            _cancel.IsEnabled = false;
            _cancel.Content = "Przerywanie…";
            _cts.Cancel();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(_cancel);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(_title);
        body.Children.Add(_info);
        body.Children.Add(_bar);
        body.Children.Add(_progress);
        body.Children.Add(buttons);
        SetBody(body);

        // Zamknięcie okna w trakcie = przerwanie (zamknie się po zatrzymaniu).
        Closing += (_, e) =>
        {
            if (!_running) return;
            e.Cancel = true;
            _cts.Cancel();
        };
    }

    /// <summary>Policzone dane - start właściwego postępu.</summary>
    public void Started()
    {
        _bar.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _progress.Start();
        _title.Text = $"{_noun}…";
    }

    public void Report(SyncProgress p)
    {
        double frac = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal : 0;
        _title.Text = $"{_noun}… {Math.Clamp(frac, 0, 1):P0}";
        _progress.Report(p);
        if (p.Current.Length > 0) _info.Text = p.Describe();
    }

    /// <summary>Koniec: zatrzymuje zegar i zamyka okno.</summary>
    public void Done()
    {
        _running = false;
        _progress.Stop();
        if (IsLoaded) Close();
    }
}
