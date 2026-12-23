using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Postęp kopiowania / przenoszenia (Ctrl+V, przeciąganie) - jak okno synchronizacji (jak w wersji Windows):
/// dane i elementy z prędkością i wykresem, czas do końca, bieżący plik „Z / Do”, „Przerwij”. Pojawia się dopiero,
/// gdy operacja trwa dłużej niż chwilę. Po zakończeniu zostaje z podsumowaniem, chyba że włączono „Zamykaj okno
/// postępu automatycznie” (tu albo w ustawieniach; <see cref="AppConfig.TransferAutoClose"/>) albo jednorazowe zamknięcie.
/// </summary>
public sealed class TransferProgressWindow : DialogWindow
{
    readonly AppConfig _cfg;
    readonly Action _save;
    readonly TextBlock _title;
    readonly TextBlock _info = Look.Text("", 13, muted: true);
    readonly ProgressBar _bar = new() { Height = 6, MinHeight = 6, IsIndeterminate = true };
    readonly SyncProgressPanel _progress = new() { IsVisible = false };
    readonly CheckBox _autoClose = new() { Content = L.T("Zamykaj okno postępu automatycznie po zakończeniu") };
    readonly CheckBox _closeOnce = new() { Content = L.T("Zamknij to okno po zakończeniu (tylko teraz)") };
    readonly Button _button;
    readonly CancellationTokenSource _cts = new();
    readonly string _noun;
    bool _running = true;

    public CancellationToken Token => _cts.Token;

    public void Cancel() => _cts.Cancel();

    /// <summary>Ktoś zamyka okno główne w trakcie kopiowania - o tym decyduje ono, to nie jest „Przerwij”.</summary>
    public event Action? OwnerClosing;

    /// <summary>Najkrótszy czas widoczności przy automatycznym zamykaniu.</summary>
    static readonly TimeSpan MinVisible = TimeSpan.FromSeconds(1.5);
    readonly System.Diagnostics.Stopwatch _shown = new();

    public TransferProgressWindow(string noun, string what, string target, AppConfig cfg, Action save) : base($"{noun}: {what} → {target}", 900)
    {
        _noun = noun;
        _cfg = cfg;
        _save = save;
        ShowInTaskbar = true;
        Opened += (_, _) => _shown.Start();
        _title = Look.Text(L.T($"{noun}: liczenie danych…"), 15, bold: true);
        _info.Text = $"{what} → {target}";
        Body.Children.Add(_title);
        Body.Children.Add(_info);
        Body.Children.Add(_bar);
        Body.Children.Add(_progress);

        _autoClose.IsChecked = cfg.TransferAutoClose;
        ToolTip.SetTip(_autoClose, L.T("To samo ustawienie jest w ⚙ Ustawieniach"));
        ToolTip.SetTip(_closeOnce, L.T("Tylko ta operacja - ustawienie się nie zmienia"));
        // Jednorazowo: przy stałym „zamykaj” zbędne - wyłączone.
        void SyncOnce() => _closeOnce.IsEnabled = _autoClose.IsChecked != true;
        _autoClose.IsCheckedChanged += (_, _) =>
        {
            _cfg.TransferAutoClose = _autoClose.IsChecked == true;
            _save();
            SyncOnce();
        };
        SyncOnce();
        var checks = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        checks.Children.Add(_autoClose);
        checks.Children.Add(_closeOnce);
        Body.Children.Add(checks);

        _button = AddButton(L.T("Przerwij"), () => { });
        _button.Click += (_, _) =>
        {
            if (!_running)
            {
                Close();
                return;
            }
            _button.IsEnabled = false;
            _button.Content = L.T("Przerywanie…");
            _cts.Cancel();
        };
        // Zamknięcie okna (też Esc) w trakcie = przerwanie; okno zamknie się po zatrzymaniu.
        Closing += (_, e) =>
        {
            if (!_running) return;
            e.Cancel = true;
            if (e.CloseReason == WindowCloseReason.OwnerWindowClosing) Avalonia.Threading.Dispatcher.UIThread.Post(() => OwnerClosing?.Invoke());
            else _cts.Cancel();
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

    /// <summary>
    /// Koniec. Bez błędów i z „zamykaj automatycznie” (stale albo jednorazowo) - okno znika; inaczej zostaje
    /// z podsumowaniem i „Zamknij”. Zwraca true, gdy okno zostaje (błędy są już w nim).
    /// </summary>
    public bool Done(string summary, bool ok, long bytes, int items, TimeSpan duration, IReadOnlyList<string> errors)
    {
        _running = false;
        // Ostatni raport postępu mógł przyjść już po zakończeniu - przy sukcesie paski wprost na komplet.
        if (ok) _progress.Report(new SyncProgress(bytes, bytes, items, items, ""));
        _progress.Finish(bytes, items, duration);
        if (!IsVisible) return false; // okno się nie pokazało (szybka operacja)
        if (ok && (_cfg.TransferAutoClose || _closeOnce.IsChecked == true))
        {
            // Pokazane okno zostaje co najmniej chwilę (z podsumowaniem) - przy „Zawsze” i małej kopii inaczej
            // znikało, zanim dało się je zobaczyć.
            _title.Text = summary;
            _info.Text = L.T("Gotowe.");
            _button.Content = L.T("Zamknij");
            _button.IsEnabled = true;
            var wait = MinVisible - _shown.Elapsed;
            if (wait <= TimeSpan.Zero) Close();
            else Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (IsVisible) Close();
            }, wait);
            return false;
        }
        _bar.IsVisible = false;
        _progress.IsVisible = true;
        _title.Text = summary;
        if (!ok) _title.Foreground = Look.Alert;
        _info.Text = errors.Count == 0 ? L.T("Gotowe.") : string.Join("\n", errors.Take(12)) + (errors.Count > 12 ? L.T($"\n… i {errors.Count - 12} więcej") : "");
        _button.Content = L.T("Zamknij");
        _button.IsEnabled = true;
        _button.IsDefault = true;
        _closeOnce.IsVisible = false;
        // Przy otwartym pytaniu o zamknięcie programu nie wychodzimy na wierzch: pytanie chowało się pod spodem.
        if (Owner is not MainWindow { IsAskingToClose: true }) Activate();
        return true;
    }
}
