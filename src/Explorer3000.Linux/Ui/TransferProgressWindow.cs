using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Postęp kopiowania / przenoszenia (Ctrl+V, przeciąganie) - jak okno synchronizacji (jak w wersji Windows):
/// dane i elementy z prędkością i wykresem, czas do końca, bieżący plik „Z / Do”, „Przerwij”. Pojawia się dopiero,
/// gdy operacja trwa dłużej niż chwilę, i zamyka się samo po zakończeniu.
/// </summary>
public sealed class TransferProgressWindow : DialogWindow
{
    readonly TextBlock _title;
    readonly TextBlock _info = Look.Text("", 13, muted: true);
    readonly ProgressBar _bar = new() { Height = 6, MinHeight = 6, IsIndeterminate = true };
    readonly SyncProgressPanel _progress = new() { IsVisible = false };
    readonly Button _cancel;
    readonly CancellationTokenSource _cts = new();
    readonly string _noun;
    bool _running = true;

    public CancellationToken Token => _cts.Token;

    public TransferProgressWindow(string noun, string what, string target) : base($"{noun}: {what} → {target}", 900)
    {
        _noun = noun;
        ShowInTaskbar = true;
        _title = Look.Text($"{noun}: liczenie danych…", 15, bold: true);
        _info.Text = $"{what} → {target}";
        Body.Children.Add(_title);
        Body.Children.Add(_info);
        Body.Children.Add(_bar);
        Body.Children.Add(_progress);
        _cancel = AddButton("Przerwij", () => { });
        _cancel.Click += (_, _) =>
        {
            _cancel.IsEnabled = false;
            _cancel.Content = "Przerywanie…";
            _cts.Cancel();
        };
        // Zamknięcie okna (też Esc) w trakcie = przerwanie; okno zamknie się po zatrzymaniu.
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
        _bar.IsVisible = false;
        _progress.IsVisible = true;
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
        if (IsVisible) Close();
    }
}
