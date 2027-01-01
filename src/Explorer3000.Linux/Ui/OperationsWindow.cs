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
    /// <summary>W kolejności widocznej na liście.</summary>
    List<OperationRow> _rows = new();
    Window? _window;
    /// <summary>Lista albo „nic się teraz nie kopiuje”.</summary>
    Variants? _content;
    TextBlock? _empty;
    ScrollViewer? _scroll;
    Button? _pauseAll, _close;
    Slot? _pauseAllPlace, _closingPlace;
    Variants? _closing;
    CheckBox? _closeOnce;
    TextBlock? _closesItself;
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
        // układ: znika wiersz z przewijanej listy, po kliknięciu w nim albo po rozpoczęciu nowej operacji
        _list.Children.Remove(row);
        if (_rows.Count == 0 && !keepWindow) _window?.Close();
        else Refresh();
    }

    /// <summary>
    /// Kolejność na liście: jak w kolejce. Zakończona zostaje tam, gdzie była: gdyby sama schodziła na koniec, przyciski
    /// następnej uciekałyby spod kursora.
    /// </summary>
    public void Refresh()
    {
        var queued = _queue.Items.ToList();
        int Place(OperationRow r) => r.Operation is { } op && queued.IndexOf(op) is >= 0 and var i ? i : int.MaxValue;
        var going = new Queue<OperationRow>(_rows.Where(r => !r.IsFinished).OrderBy(Place));
        _rows = _rows.Select(r => r.IsFinished ? r : going.Dequeue()).ToList();
        if (!_rows.SequenceEqual(_list.Children))
        {
            // układ: nowa kolejność po „Wcześniej” / „Później”, wszystkie wiersze w toku mają tę samą wysokość
            _list.Children.Clear();
            _list.Children.AddRange(_rows);
        }
        int left = _rows.Count(r => !r.IsFinished);
        foreach (var row in _rows) row.Refresh(alone: left < 2);
        if (_window != null)
        {
            _window.Title = _rows.Count == 1 ? _rows[0].Heading : left > 1 ? L.T($"Operacje na plikach ({left})") : L.T("Operacje na plikach");
            _content!.Show(_rows.Count == 0 ? _empty : _scroll);
            var active = _rows.Where(r => r.Operation != null && !r.IsFinished).ToList();
            bool paused = active.Count > 0 && active.All(r => r.Operation!.State == OperationState.Paused || !r.Operation.CanPause);
            _pauseAllPlace!.Shown = active.Count > 1;
            _pauseAll!.Content = paused ? L.T("Wznów wszystkie") : L.T("Wstrzymaj wszystkie");
            _close!.Content = left > 0 ? L.T("Schowaj") : L.T("Zamknij");
            _closing!.Show(Cfg.TransferAutoClose ? _closesItself : _closeOnce);
            _closingPlace!.Shown = left > 0;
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
        // Widać całą operację i początek następnej, a przy otwarciu z kilkoma dwie. Reszta się przewija, okno nie rośnie.
        _scroll = new ScrollViewer { Content = _list, Height = Math.Clamp(_rows.Sum(r => r.Height + _list.Spacing) - _list.Spacing, OperationRow.FullHeight + 40, OperationRow.FullHeight * 2 + _list.Spacing) };
        _empty = Look.Text(L.T("Nic się teraz nie kopiuje ani nie przenosi."), 14, muted: true);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _content = new Variants(_empty, _scroll);
        w.Body.Children.Add(_content);

        _closeOnce = new CheckBox { Content = L.T("Zamknij to okno po zakończeniu (tylko teraz)") };
        ToolTip.SetTip(_closeOnce, L.T("Dotyczy tylko tego, co teraz trwa. Przy błędach okno zostaje."));
        _closesItself = Look.Text(L.T("Okno zamknie się samo po zakończeniu. Przy błędach zostanie."), 13, muted: true);
        _closing = new Variants(_closeOnce, _closesItself);
        _closingPlace = new Slot(_closing);
        // Ustawienie na stałe jest w jednym miejscu, stąd tylko odnośnik.
        var settings = Look.Button(L.T("Ustawienia tego okna…"), () => _ = ChangeSettingsAsync(w), L.T("Kiedy ma się pokazywać i czy ma się samo zamykać"));
        var options = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        DockPanel.SetDock(settings, Dock.Right);
        options.Children.Add(settings);
        options.Children.Add(_closingPlace);
        w.Body.Children.Add(options);

        _pauseAll = Steady.Captions(Look.Button(L.T("Wstrzymaj wszystkie"), () =>
        {
            if (_rows.Where(r => r.Operation != null && !r.IsFinished).All(r => r.Operation!.State == OperationState.Paused || !r.Operation.CanPause)) _queue.ResumeAll();
            else _queue.PauseAll();
        }), L.T("Wstrzymaj wszystkie"), L.T("Wznów wszystkie"));
        _pauseAllPlace = new Slot(_pauseAll);
        w.Footer.Children.Add(_pauseAllPlace);
        _close = Steady.Captions(w.AddButton(L.T("Schowaj"), w.Close), L.T("Schowaj"), L.T("Zamknij"));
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
            _scroll!.Content = null; // wiersze żyją dłużej niż okno
            _window = null;
            _closeOnce = null;
            // Niedokończone z poprzedniego razu czekają dalej: tu, i po następnym uruchomieniu.
            foreach (var row in _rows.Where(r => r is { IsFinished: true, IsOffer: false }).ToList()) row.Dismiss();
            Refresh();
        };
        _shown.Restart();
        Refresh();
        w.Show(_main);
    }

    async Task ChangeSettingsAsync(Window owner)
    {
        if (!await new TransferProgressSettingsWindow(Cfg).ShowDialog<bool>(owner)) return;
        _main.ScheduleSave();
        Refresh();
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

/// <summary>
/// Jedna operacja: tytuł, postęp z wykresami, przyciski, a po zakończeniu podsumowanie i błędy. Od początku do końca tej samej
/// wysokości: błędy z przyciskami stają w miejscu wykresów.
/// </summary>
public sealed class OperationRow : Border
{
    /// <summary>Wysokość wiersza z postępem.</summary>
    public const double FullHeight = 290;
    /// <summary>Sama propozycja dokończenia: opis i przyciski, bez wykresów.</summary>
    const double OfferHeight = 134;

    readonly TextBlock _title;
    readonly WorkPlace _info = new();
    readonly SyncProgressPanel _progress = new();
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    readonly Slot _buttonsPlace;
    readonly ErrorList _errors = new();
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
    readonly DockPanel _problem = new();
    readonly Variants _content;
    readonly Slot _earlier, _later, _now, _pausePlace;
    readonly Button _pause, _cancel;
    readonly CancellationTokenSource _cts;
    readonly string _noun, _what;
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
        _what = $"{what} → {target}";
        Heading = $"{noun}: {_what}";
        _title = Steady.Line(Look.Text(L.T($"{noun}: liczenie danych…"), 15, bold: true));
        _title.TextTrimming = TextTrimming.CharacterEllipsis; // zdanie, nie ścieżka: najważniejszy jest początek
        _info.Show(_what);
        // Od prawej te, które są zawsze: pojawienie się pozostałych nie zostawia dziur między przyciskami.
        _now = new Slot(Small(L.T("Uruchom teraz"), L.T("Nie czekaj, aż skończy się operacja na tym samym dysku"), () => Operation?.StartNow()));
        _earlier = new Slot(Small("▲", L.T("Wcześniej"), () => MoveRequested?.Invoke(-1)));
        _later = new Slot(Small("▼", L.T("Później"), () => MoveRequested?.Invoke(1)));
        _pause = Steady.Captions(Small(L.T("Wstrzymaj"), null, () =>
        {
            if (Operation is not { } op) return;
            if (op.State == OperationState.Paused) op.Resume();
            else op.Pause();
        }), L.T("Wstrzymaj"), L.T("Wznów"));
        _pausePlace = new Slot(_pause);
        _cancel = Steady.Captions(Small(L.T("Przerwij"), null, Cancel), L.T("Przerwij"), L.T("Przerywanie…"));
        foreach (var c in new Control[] { _now, _earlier, _later, _pausePlace, _cancel }) _buttons.Children.Add(c);
        _buttonsPlace = new Slot(_buttons, shown: true);
        DockPanel.SetDock(_actions, Dock.Bottom);
        _problem.Children.Add(_actions);
        _problem.Children.Add(_errors);
        _content = new Variants(_progress, _problem);
        var body = new DockPanel();
        DockPanel.SetDock(_title, Dock.Top);
        DockPanel.SetDock(_info, Dock.Top);
        _info.Margin = new Thickness(0, 6, 0, 10);
        body.Children.Add(_title);
        body.Children.Add(_info);
        // Przyciski w linii z czasem, na prawo od niego: tytuł ma całą szerokość.
        body.Children.Add(new Panel { Children = { _content, _buttonsPlace } });
        Height = FullHeight;
        Padding = new Thickness(14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        BorderBrush = Look.Stroke;
        Background = Look.Card;
        Child = body;
    }

    Button Small(string text, string? tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3) };
        if (tip != null)
        {
            ToolTip.SetTip(b, tip);
            if (text.Length == 1) AutomationProperties.SetName(b, tip);
        }
        b.Click += (_, _) => click();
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
        _progress.Start();
        _title.Text = $"{_noun}…";
    }

    /// <param name="alone">Jedyna trwająca: nie ma czego przestawiać.</param>
    public void Refresh(bool alone)
    {
        if (IsFinished) return;
        var state = Operation?.State;
        bool waiting = state == OperationState.Waiting;
        _earlier.Shown = _later.Shown = !alone && (waiting || state == OperationState.Paused);
        _now.Shown = waiting;
        _pausePlace.Shown = Operation is { CanPause: true };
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
        if (p.Current.Length > 0) _info.Show(p.Describe());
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
        _title.Text = summary;
        if (!ok) _title.Foreground = Look.Alert;
        _info.Show(_what);
        _buttonsPlace.Shown = false;
        SetActions(actions);
        if (errors.Count == 0) return;
        _errors.Show(errors);
        _content.Show(_problem);
    }

    /// <summary>Wiersz bez pracy w toku, np. operacja niedokończona przy poprzednim uruchomieniu.</summary>
    public void Offer(string title, string info, params (string Label, Action Run)[] actions)
    {
        IsFinished = HasProblem = IsOffer = true;
        _title.Text = title;
        _info.Show(info);
        _buttonsPlace.Shown = false;
        SetActions(actions);
        _content.Show(_problem);
        // układ: propozycja jest taka od początku, zanim pokaże się okno; po „Dokończ” zastępuje ją nowy wiersz
        Height = OfferHeight;
        _content.MaxHeight = 40; // układ: jak wyżej, bez miejsca na wykresy
    }

    void SetActions((string Label, Action Run)[] actions)
    {
        // układ: przyciski dochodzą raz, na końcu operacji, w miejscu wykresów, które ma stałą wysokość
        _actions.Children.Clear();
        foreach (var (label, run) in actions) _actions.Children.Add(Look.Button(label, run));
    }

    /// <summary>Zamknięta przez użytkownika.</summary>
    public void Dismiss() => Dismissed?.Invoke();
}

/// <summary>Karta w rogu okna głównego, gdy okno operacji jest schowane, a coś jeszcze trwa.</summary>
sealed class HiddenOperationsCard : Border
{
    readonly Panel _host;
    readonly TextBlock _text = Steady.Line(Look.Text("", 14, bold: true));
    readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Minimum = 0, Maximum = 1000, Margin = new Thickness(0, 6, 0, 0) };

    public HiddenOperationsCard(Panel host, Action show)
    {
        _host = host;
        _text.TextTrimming = TextTrimming.CharacterEllipsis;
        Width = 380;
        Margin = new Thickness(0, 8, 0, 0);
        Padding = new Thickness(14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        BorderBrush = Look.AccentText;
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

    // układ: karta leży nad panelami okna głównego i niczego nie spycha
    public void Close() => _host.Children.Remove(this);
}
