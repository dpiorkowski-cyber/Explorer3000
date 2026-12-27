using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kopiowanie i przenoszenie w jednym oknie: trwające, czekające na swoją kolej i te, które skończyły się błędami. Okno
/// pojawia się, gdy operacja trwa dłużej niż chwilę (⚙ „Okno postępu kopiowania…”), a schowane zostawia w rogu
/// okna głównego kartę „Pokaż”. Zamknięcie go niczego nie przerywa.
/// </summary>
public sealed class OperationsPanel
{
    readonly MainWindow _main;
    readonly OperationQueue _queue;
    readonly StackPanel _list = new() { Spacing = 12 };
    readonly List<OperationRow> _rows = new();
    Window? _window;
    TextBlock? _empty;
    Button? _pauseAll, _close;
    Panel? _checks;
    CheckBox? _closeOnce;
    HiddenOperationsCard? _card;
    /// <summary>Najkrótszy czas widoczności przy automatycznym zamykaniu: inaczej okno tylko mrugnie.</summary>
    static readonly TimeSpan MinVisible = TimeSpan.FromSeconds(1.5);
    readonly System.Diagnostics.Stopwatch _shown = new();

    public OperationsPanel(MainWindow main, OperationQueue queue)
    {
        _main = main;
        _queue = queue;
        // Zmiana może przyjść z dowolnego wątku.
        queue.Changed += () => Dispatcher.UIThread.Post(Refresh);
    }

    static AppConfig Cfg => App.Config;

    public bool IsVisible => _window != null;

    public IReadOnlyList<OperationRow> Rows => _rows;

    public OperationRow Add(string noun, string what, string target, CancellationTokenSource? cancel = null)
    {
        // Udane z poprzedniego razu nie są już ciekawe; te z błędami zostają, dopóki ktoś ich nie zamknie.
        foreach (var old in _rows.Where(r => r is { IsFinished: true, HasProblem: false }).ToList()) Remove(old);
        var row = new OperationRow(noun, what, target, cancel ?? new CancellationTokenSource());
        row.Dismissed += () => Remove(row);
        row.MoveRequested += by =>
        {
            if (row.Operation is { } op) _queue.Move(op, by);
        };
        _rows.Add(row);
        _list.Children.Add(row);
        Refresh();
        return row;
    }

    /// <param name="keepWindow">Zaraz przyjdzie następna, więc okno zostaje.</param>
    public void Remove(OperationRow row, bool keepWindow = false)
    {
        _rows.Remove(row);
        _list.Children.Remove(row);
        if (_rows.Count == 0 && !keepWindow) _window?.Close();
        else Refresh();
    }

    /// <summary>Kolejność na liście: jak w kolejce, na końcu zakończone.</summary>
    public void Refresh()
    {
        var queued = _queue.Items;
        int Place(OperationRow r) => r.IsFinished ? int.MaxValue : r.Operation is { } op && queued.ToList().IndexOf(op) is >= 0 and var i ? i : int.MaxValue - 1;
        var order = _rows.OrderBy(Place).ToList();
        if (!order.SequenceEqual(_list.Children))
        {
            _list.Children.Clear();
            _list.Children.AddRange(order);
        }
        int left = _rows.Count(r => !r.IsFinished);
        foreach (var row in _rows) row.Refresh(alone: left < 2);
        if (_window != null)
        {
            _window.Title = _rows.Count == 1 ? _rows[0].Heading : left > 1 ? L.T($"Operacje na plikach ({left})") : L.T("Operacje na plikach");
            _empty!.IsVisible = _rows.Count == 0;
            var active = _rows.Where(r => r.Operation != null && !r.IsFinished).ToList();
            bool paused = active.Count > 0 && active.All(r => r.Operation!.State == OperationState.Paused || !r.Operation.CanPause);
            _pauseAll!.IsVisible = active.Count > 1;
            _pauseAll.Content = paused ? L.T("Wznów wszystkie") : L.T("Wstrzymaj wszystkie");
            _close!.Content = left > 0 ? L.T("Schowaj") : L.T("Zamknij");
            _closeOnce!.IsVisible = left > 0;
            _checks!.IsVisible = _rows.Any(r => !r.IsOffer);
        }
        UpdateCard();
    }

    /// <summary>Po każdym postępie: pasek na karcie, gdy okno jest schowane.</summary>
    public void Progressed() => _card?.Show(_rows);

    public void Show()
    {
        if (_window != null)
        {
            _window.Activate();
            return;
        }
        if (!_main.IsVisible) return; // schowane w tle: okno z takim właścicielem rzuca wyjątek
        var w = new DialogWindow(L.T("Operacje na plikach"), 900) { ShowInTaskbar = true };
        _empty = Look.Text(L.T("Nic się teraz nie kopiuje ani nie przenosi."), 13, muted: true);
        w.Body.Children.Add(_empty);
        w.Body.Children.Add(_list);

        var auto = new CheckBox { Content = L.T("Zamykaj okno postępu automatycznie po zakończeniu"), IsChecked = Cfg.TransferAutoClose };
        _closeOnce = new CheckBox { Content = L.T("Zamknij to okno po zakończeniu (tylko teraz)"), IsEnabled = !Cfg.TransferAutoClose };
        ToolTip.SetTip(auto, L.T("To samo ustawienie jest w ⚙ Ustawieniach"));
        ToolTip.SetTip(_closeOnce, L.T("Tylko ta operacja - ustawienie się nie zmienia"));
        auto.IsCheckedChanged += (_, _) =>
        {
            Cfg.TransferAutoClose = auto.IsChecked == true;
            _main.ScheduleSave();
            if (_closeOnce != null) _closeOnce.IsEnabled = !Cfg.TransferAutoClose; // przy stałym „zamykaj” zbędne
        };
        _checks = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 0) };
        _checks.Children.Add(auto);
        _checks.Children.Add(_closeOnce);
        w.Body.Children.Add(_checks);

        _pauseAll = w.AddButton(L.T("Wstrzymaj wszystkie"), () => { });
        _pauseAll.Click += (_, _) =>
        {
            if (_rows.Where(r => r.Operation != null && !r.IsFinished).All(r => r.Operation!.State == OperationState.Paused || !r.Operation.CanPause)) _queue.ResumeAll();
            else _queue.PauseAll();
        };
        _close = w.AddButton(L.T("Schowaj"), w.Close);
        _window = w;
        w.Closing += (_, e) =>
        {
            // Zamykane jest okno główne: o trwającej operacji decyduje ono.
            if (e.CloseReason != WindowCloseReason.OwnerWindowClosing || !App.Ops.IsBusy || _main.ClosesAnyway) return;
            e.Cancel = true;
            Dispatcher.UIThread.Post(_main.OnCloseBlockedByProgress);
        };
        w.Closed += (_, _) =>
        {
            w.Body.Children.Remove(_list); // wiersze żyją dłużej niż okno
            _window = null;
            _closeOnce = null;
            // Niedokończone z poprzedniego razu czekają dalej: tu, i po następnym uruchomieniu.
            foreach (var row in _rows.Where(r => r is { IsFinished: true, IsOffer: false }).ToList()) row.Dismiss();
            Refresh();
        };
        _shown.Restart();
        Refresh(); // przed otwarciem: z niego wysokość okna
        w.Body.MinHeight = 370; // jedna operacja z postępem, także dołożona do otwartego okna
        w.Reserve(_rows.Where(r => !r.IsFinished).Select(r => r.ProgressArea).ToArray());
        w.Show(_main);
    }

    /// <summary>Operacja się skończyła: zostawić okno z podsumowaniem czy zamknąć.</summary>
    /// <returns>True, gdy okno zostaje, więc błędy są już widoczne.</returns>
    public bool Finished(OperationRow row)
    {
        Refresh();
        if (_window is not { } window)
        {
            if (row.Errors.Count == 0) Remove(row);
            return false;
        }
        if (_rows.Any(r => !r.IsFinished || r.HasProblem))
        {
            // Przy otwartym pytaniu o zamknięcie programu nie wychodzimy na wierzch: pytanie chowało się pod spodem.
            if (row.HasProblem && !_main.IsAskingToClose) window.Activate();
            return true;
        }
        if (Cfg.TransferAutoClose || _closeOnce?.IsChecked == true)
        {
            var wait = MinVisible - _shown.Elapsed;
            void CloseIfDone()
            {
                if (_window == window && _rows.All(r => r is { IsFinished: true, HasProblem: false })) window.Close();
            }
            if (wait <= TimeSpan.Zero) CloseIfDone();
            else DispatcherTimer.RunOnce(CloseIfDone, wait);
            return true;
        }
        _close!.IsDefault = true;
        if (!_main.IsAskingToClose) window.Activate();
        return true;
    }

    void UpdateCard()
    {
        bool wanted = _window == null && _rows.Any(r => r is { IsFinished: false, WasShown: true } or { IsFinished: false, AlwaysOnCard: true });
        if (!wanted)
        {
            _card?.Close();
            _card = null;
            return;
        }
        _card ??= new HiddenOperationsCard(_main.ProgressHost, Show);
        _card.Show(_rows);
    }

    /// <summary>Operacja trwa już na tyle długo, że warto ją pokazać (według ustawień okna postępu).</summary>
    public void ShowFor(OperationRow row)
    {
        if (row.IsFinished || row.WasShown) return; // raz schowanego nie wyciągamy z powrotem
        row.WasShown = true;
        if (_window == null) Show();
    }
}

/// <summary>Jedna operacja: tytuł, postęp z wykresami, przyciski, a po zakończeniu podsumowanie i błędy.</summary>
public sealed class OperationRow : Border
{
    readonly TextBlock _title;
    readonly TextBlock _info = Look.Text("", 13, muted: true);
    readonly SyncProgressPanel _progress = new() { IsVisible = false };
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    readonly Button _earlier, _later, _now, _pause, _cancel;
    readonly CancellationTokenSource _cts;
    readonly string _noun;
    double _done;
    OperationState? _state;

    public OperationRow(string noun, string what, string target, CancellationTokenSource cancel)
    {
        _noun = noun;
        _cts = cancel;
        // Przerwać może też zamykanie programu, nie tylko przycisk.
        cancel.Token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            _cancel!.IsEnabled = false;
            _cancel.Content = L.T("Przerywanie…");
        }));
        Heading = $"{noun}: {what} → {target}";
        _title = Look.Text(L.T($"{noun}: liczenie danych…"), 15, bold: true);
        _title.TextWrapping = TextWrapping.Wrap;
        _info.Text = $"{what} → {target}";
        Look.TwoLines(_info, on: true);
        _earlier = Small("▲", L.T("Wcześniej"), () => MoveRequested?.Invoke(-1));
        _later = Small("▼", L.T("Później"), () => MoveRequested?.Invoke(1));
        _now = Small(L.T("Uruchom teraz"), L.T("Nie czekaj, aż skończy się operacja na tym samym dysku"), () => Operation?.StartNow());
        _pause = Small(L.T("Wstrzymaj"), null, () =>
        {
            if (Operation is not { } op) return;
            if (op.State == OperationState.Paused) op.Resume();
            else op.Pause();
        });
        _cancel = Small(L.T("Przerwij"), null, Cancel);
        var head = new DockPanel();
        DockPanel.SetDock(_buttons, Dock.Right);
        head.Children.Add(_buttons);
        head.Children.Add(_title);
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(head);
        body.Children.Add(_info);
        body.Children.Add(_progress);
        body.Children.Add(_actions);
        Child = body;
    }

    Button Small(string text, string? tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3), VerticalAlignment = VerticalAlignment.Top };
        if (tip != null)
        {
            ToolTip.SetTip(b, tip);
            if (text.Length == 1) AutomationProperties.SetName(b, tip);
        }
        b.Click += (_, _) => click();
        _buttons.Children.Add(b);
        return b;
    }

    /// <summary>Tytuł okna, gdy jest tylko ta jedna.</summary>
    public string Heading { get; }
    public CancellationToken Token => _cts.Token;
    public QueuedOperation? Operation { get; private set; }
    /// <summary>Dziennik, dzięki któremu można ją dokończyć po ponownym uruchomieniu programu.</summary>
    public TransferJournal? Journal { get; set; }
    public bool IsFinished { get; private set; }
    /// <summary>Zakończona błędami albo przerwana: zostaje na liście, dopóki użytkownik jej nie zamknie.</summary>
    public bool HasProblem { get; private set; }
    public IReadOnlyList<string> Errors { get; private set; } = [];
    /// <summary>Część widoczna dopiero po policzeniu danych.</summary>
    public Control ProgressArea => _progress;
    /// <summary>Niedokończona przy poprzednim uruchomieniu programu: czeka na decyzję.</summary>
    public bool IsOffer { get; private set; }
    /// <summary>Karta w rogu okna głównego od razu, bez czekania na okno operacji (serwer).</summary>
    public bool AlwaysOnCard { get; set; }
    /// <summary>Okno zostało już dla niej pokazane.</summary>
    public bool WasShown { get; set; }
    public double Done => _done;

    public event Action? Dismissed;
    public event Action<int>? MoveRequested;

    public void Cancel()
    {
        if (IsFinished) return;
        _cts.Cancel();
    }

    public void Queued(QueuedOperation operation)
    {
        Operation = operation;
        Refresh(alone: false);
    }

    /// <summary>Policzone dane i wolny dysk: start właściwego postępu.</summary>
    public void Started()
    {
        _progress.IsVisible = true;
        _progress.Start();
        _title.Text = $"{_noun}…";
    }

    /// <param name="alone">Jedyna trwająca: nie ma czego przestawiać.</param>
    public void Refresh(bool alone)
    {
        if (IsFinished) return;
        var state = Operation?.State;
        bool waiting = state == OperationState.Waiting;
        _earlier.IsVisible = _later.IsVisible = !alone && (waiting || state == OperationState.Paused);
        _now.IsVisible = waiting;
        _pause.IsVisible = Operation is { CanPause: true };
        _pause.Content = state == OperationState.Paused ? L.T("Wznów") : L.T("Wstrzymaj");
        if (state == _state) return;
        _state = state;
        if (state is OperationState.Running) _progress.Resume();
        else _progress.Pause();
        ShowTitle();
    }

    void ShowTitle()
    {
        if (IsFinished || Operation == null) return;
        var percent = Operation.HasStarted ? $" {_done:P0}" : "";
        _title.Text = _state switch
        {
            OperationState.Paused => L.T($"{_noun}: wstrzymane{percent}"),
            OperationState.Waiting => L.T($"{_noun}: czeka, aż zwolni się dysk{percent}"),
            _ => $"{_noun}…{percent}",
        };
    }

    public void Report(SyncProgress p)
    {
        if (IsFinished) return;
        double frac = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal : 0;
        _done = Math.Clamp(frac, 0, 1);
        ShowTitle();
        _progress.Report(p);
        if (p.Current.Length > 0) _info.Text = p.Describe();
    }

    /// <summary>Koniec z podsumowaniem; <paramref name="actions"/> to przyciski pod błędami.</summary>
    public void Finish(string summary, bool ok, long bytes, int items, TimeSpan duration, IReadOnlyList<string> errors,
        params (string Label, Action Run)[] actions)
    {
        IsFinished = true;
        HasProblem = !ok;
        Errors = errors;
        // Ostatni raport postępu mógł przyjść już po zakończeniu - przy sukcesie paski wprost na komplet.
        if (ok) _progress.Report(new SyncProgress(bytes, bytes, items, items, ""));
        _progress.Finish(bytes, items, duration);
        _progress.IsVisible = items > 0 || bytes > 0;
        _title.Text = summary;
        if (!ok) _title.Foreground = Look.Alert;
        Look.TwoLines(_info, on: false);
        _info.Text = errors.Count == 0 ? L.T("Gotowe.") : string.Join("\n", errors.Take(12)) + (errors.Count > 12 ? L.T($"\n… i {errors.Count - 12} więcej") : "");
        if (!ok && errors.Count == 0) _info.IsVisible = false;
        _buttons.IsVisible = false;
        SetActions(actions);
    }

    /// <summary>Wiersz bez pracy w toku, np. operacja niedokończona przy poprzednim uruchomieniu.</summary>
    public void Offer(string title, string info, params (string Label, Action Run)[] actions)
    {
        IsFinished = HasProblem = IsOffer = true;
        _title.Text = title;
        Look.TwoLines(_info, on: false);
        _info.Text = info;
        _buttons.IsVisible = false;
        SetActions(actions);
    }

    void SetActions((string Label, Action Run)[] actions)
    {
        _actions.Children.Clear();
        foreach (var (label, run) in actions)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 4) };
            b.Click += (_, _) => run();
            _actions.Children.Add(b);
        }
        _actions.IsVisible = actions.Length > 0;
    }

    /// <summary>Zamknięta przez użytkownika.</summary>
    public void Dismiss() => Dismissed?.Invoke();
}

/// <summary>Karta w rogu okna głównego, gdy okno operacji jest schowane, a coś jeszcze trwa.</summary>
sealed class HiddenOperationsCard : Border
{
    readonly Panel _host;
    readonly TextBlock _text = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Minimum = 0, Maximum = 1000, Margin = new Thickness(0, 6, 0, 0) };

    public HiddenOperationsCard(Panel host, Action show)
    {
        _host = host;
        Width = 380;
        Margin = new Thickness(0, 8, 0, 0);
        Padding = new Thickness(14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        BorderBrush = Look.Accent;
        this.Bind(BackgroundProperty, host.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        var button = new Button { Content = L.T("Pokaż"), Padding = new Thickness(12, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => show();
        var text = new StackPanel();
        text.Children.Add(_text);
        text.Children.Add(_bar);
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(text);
        Child = row;
        host.Children.Add(this);
    }

    public void Show(IReadOnlyList<OperationRow> rows)
    {
        var active = rows.Where(r => !r.IsFinished).ToList();
        _text.Text = active.Count switch
        {
            0 => "",
            1 => active[0].Heading,
            _ => L.T($"Operacje na plikach: {active.Count}"),
        };
        if (active.Count > 0) _bar.Value = active.Average(r => r.Done) * 1000;
    }

    public void Close() => _host.Children.Remove(this);
}
