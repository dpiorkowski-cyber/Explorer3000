using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Postęp kopiowania / przenoszenia (Ctrl+V, przeciąganie) - wygląda jak okno synchronizacji: dane i elementy
/// z prędkością i wykresem, czas do końca, bieżący plik „Z / Do”, „Przerwij”. Pojawia się dopiero, gdy operacja
/// trwa dłużej niż chwilę (szybkie kopie nie mrugają oknem). Po zakończeniu zostaje z podsumowaniem, chyba że
/// włączono „Zamykaj okno postępu automatycznie” (tu albo w ustawieniach; <see cref="AppConfig.TransferAutoClose"/>).
/// </summary>
public sealed class TransferProgressDialog : DialogBase
{
    readonly AppConfig _cfg;
    readonly Action _save;
    readonly TextBlock _title;
    readonly TextBlock _info;
    readonly ProgressBar _bar = new() { Height = 6, Margin = new Thickness(0, 10, 0, 0), IsIndeterminate = true };
    readonly Controls.SyncProgressPanel _progress = new() { Visibility = Visibility.Collapsed };
    readonly Button _button = new() { Content = L.T("Przerwij"), MinWidth = 110 };
    readonly CheckBox _autoClose = new() { Content = L.T("Zamykaj okno postępu automatycznie po zakończeniu"), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _closeOnce = new() { Content = L.T("Zamknij to okno po zakończeniu (tylko teraz)"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    readonly CancellationTokenSource _cts = new();
    readonly string _noun;
    bool _running = true;

    public CancellationToken Token => _cts.Token;

    public void Cancel() => _cts.Cancel();

    /// <summary>Najkrótszy czas widoczności przy automatycznym zamykaniu.</summary>
    static readonly TimeSpan MinVisible = TimeSpan.FromSeconds(1.5);
    readonly System.Diagnostics.Stopwatch _shown = new();

    public TransferProgressDialog(string noun, string what, string target, AppConfig cfg, Action save) : base($"{noun}: {what} → {target}", 900)
    {
        _noun = noun;
        _cfg = cfg;
        _save = save;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _title = Label(L.T($"{noun}: liczenie danych…"));
        _title.FontWeight = FontWeights.SemiBold;
        _title.FontSize = 15;
        _info = Label($"{what} → {target}", secondary: true, size: 13);
        _info.Margin = new Thickness(0, 6, 0, 0);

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
        _autoClose.IsChecked = cfg.TransferAutoClose;
        _autoClose.ToolTip = L.T("To samo ustawienie jest w ⚙ Ustawieniach");
        _autoClose.Click += (_, _) =>
        {
            _cfg.TransferAutoClose = _autoClose.IsChecked == true;
            _save();
        };

        // Jednorazowo: tylko ta operacja, bez zmiany ustawienia (przy stałym „zamykaj” zbędne - wyłączone).
        _closeOnce.ToolTip = L.T("Tylko ta operacja - ustawienie się nie zmienia");
        void SyncOnce() => _closeOnce.IsEnabled = _autoClose.IsChecked != true;
        _autoClose.Click += (_, _) => SyncOnce();
        SyncOnce();
        var checks = new StackPanel();
        checks.Children.Add(_autoClose);
        checks.Children.Add(_closeOnce);
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(checks, Dock.Left);
        DockPanel.SetDock(_button, Dock.Right);
        footer.Children.Add(checks);
        footer.Children.Add(_button);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(_title);
        body.Children.Add(_info);
        body.Children.Add(_bar);
        body.Children.Add(_progress);
        body.Children.Add(footer);
        SetBody(body);

        // Zamknięcie okna w trakcie = przerwanie (zamknie się po zatrzymaniu).
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue && !_shown.IsRunning) _shown.Start();
        };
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

    /// <summary>
    /// Koniec. Bez błędów i z „zamykaj automatycznie” - okno znika; inaczej zostaje z podsumowaniem i „Zamknij”.
    /// Zwraca true, gdy okno zostaje (wtedy błędy są już w nim, osobne okno z błędami niepotrzebne).
    /// </summary>
    public bool Done(string summary, bool ok, long bytes, int items, TimeSpan duration, IReadOnlyList<string> errors)
    {
        _running = false;
        // Ostatni raport postępu mógł przyjść już po zakończeniu - przy sukcesie paski wprost na komplet.
        if (ok) _progress.Report(new SyncProgress(bytes, bytes, items, items, ""));
        _progress.Finish(bytes, items, duration);
        // Okno się nie pokazało (szybka operacja). IsVisible, nie IsLoaded: okno w trakcie pokazywania nie jest
        // jeszcze załadowane, a zostałoby otwarte na zawsze.
        if (!IsVisible) return false;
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
            else
            {
                var t = new System.Windows.Threading.DispatcherTimer { Interval = wait };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    if (IsVisible) Close();
                };
                t.Start();
            }
            return false;
        }
        _bar.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _title.Text = summary;
        if (!ok) _title.Foreground = Look.Alert;
        _info.Text = errors.Count == 0 ? L.T("Gotowe.") : string.Join("\n", errors.Take(12)) + (errors.Count > 12 ? L.T($"\n… i {errors.Count - 12} więcej") : "");
        _button.Content = L.T("Zamknij");
        _button.IsEnabled = true;
        _button.IsDefault = true;
        _closeOnce.Visibility = Visibility.Collapsed;
        // Przy otwartym pytaniu o zamknięcie programu nie wychodzimy na wierzch: pytanie chowało się pod spodem.
        if (Owner is not MainWindow { IsAskingToClose: true }) Activate();
        return true;
    }
}
