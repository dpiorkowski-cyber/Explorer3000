using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Kopiowanie i przenoszenie w jednym oknie: trwające, czekające na swoją kolej i te, które skończyły się błędami. Okno
/// pojawia się, gdy operacja trwa dłużej niż chwilę (⚙ „Okno postępu kopiowania…”), a schowane zostawia w rogu
/// okna głównego kartę „Pokaż”. Zamknięcie go niczego nie przerywa.
/// </summary>
public sealed class OperationsPanel
{
    readonly MainWindow _main;
    readonly OperationQueue _queue;
    readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 0, -OperationRow.Spacing) };
    /// <summary>W kolejności widocznej na liście.</summary>
    List<OperationRow> _rows = new();
    OperationsDialog? _window;
    HiddenOperationsCard? _card;
    /// <summary>Najkrótszy czas widoczności przy automatycznym zamykaniu: inaczej okno tylko mrugnie.</summary>
    static readonly TimeSpan MinVisible = TimeSpan.FromSeconds(1.5);
    readonly System.Diagnostics.Stopwatch _shown = new();

    public OperationsPanel(MainWindow main, OperationQueue queue)
    {
        _main = main;
        _queue = queue;
        // Zmiana może przyjść z dowolnego wątku.
        queue.Changed += () => main.Dispatcher.BeginInvoke(Refresh);
    }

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
        if (!_rows.SequenceEqual(_list.Children.Cast<OperationRow>()))
        {
            // układ: nowa kolejność po „Wcześniej” / „Później”, wszystkie wiersze w toku mają tę samą wysokość
            _list.Children.Clear();
            foreach (var row in _rows) _list.Children.Add(row); // układ: jak wyżej
        }
        int left = _rows.Count(r => !r.IsFinished);
        foreach (var row in _rows) row.Refresh(alone: left < 2);
        if (_window is { } w)
        {
            w.Title = _rows.Count == 1 ? _rows[0].Heading : left > 1 ? L.T($"Operacje na plikach ({left})") : L.T("Operacje na plikach");
            w.ShowList(_rows.Count > 0);
            w.PauseAllPlace.Shown = Active.Count > 1;
            w.PauseAll.Content = AllPaused ? L.T("Wznów wszystkie") : L.T("Wstrzymaj wszystkie");
            w.CloseButton.Content = left > 0 ? L.T("Schowaj") : L.T("Zamknij");
            w.ShowClosing(App.Config.TransferAutoClose, left > 0);
        }
        UpdateCard();
    }

    List<OperationRow> Active => _rows.Where(r => r.Operation != null && !r.IsFinished).ToList();
    bool AllPaused => Active is { Count: > 0 } active && active.All(r => r.Operation!.State == OperationState.Paused || !r.Operation.CanPause);

    /// <summary>Po każdym postępie: pasek na karcie, gdy okno jest schowane.</summary>
    public void Progressed() => _card?.Show(_rows);

    public void Show()
    {
        if (_window != null)
        {
            _window.Activate();
            return;
        }
        if (!_main.IsVisible) return; // schowane w tle: okno wróciłoby bez okna głównego
        // Widać całą operację i początek następnej, a przy otwarciu z kilkoma dwie. Reszta się przewija, okno nie rośnie.
        double all = _rows.Sum(r => r.Height + OperationRow.Spacing) - OperationRow.Spacing;
        var w = _window = new OperationsDialog(_list, Math.Clamp(all, OperationRow.FullHeight + 40, OperationRow.FullHeight * 2 + OperationRow.Spacing)) { Owner = _main };
        w.Settings.Click += (_, _) =>
        {
            // Ustawienie na stałe jest w jednym miejscu, stąd tylko odnośnik.
            if (new TransferProgressSettingsDialog(App.Config) { Owner = w }.ShowDialog() != true) return;
            _main.ScheduleSave();
            Refresh();
        };
        w.PauseAll.Click += (_, _) =>
        {
            if (AllPaused) _queue.ResumeAll();
            else _queue.PauseAll();
        };
        w.Closed += (_, _) =>
        {
            w.Release(); // wiersze żyją dłużej niż okno
            _window = null;
            // Niedokończone z poprzedniego razu czekają dalej: tu, i po następnym uruchomieniu.
            foreach (var row in _rows.Where(r => r is { IsFinished: true, IsOffer: false }).ToList()) row.Dismiss();
            Refresh();
        };
        _shown.Restart();
        Refresh();
        w.Show();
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
        if (App.Config.TransferAutoClose || window.CloseOnce.IsChecked == true)
        {
            var wait = MinVisible - _shown.Elapsed;
            void CloseIfDone()
            {
                if (_window == window && _rows.All(r => r is { IsFinished: true, HasProblem: false })) window.Close();
            }
            if (wait <= TimeSpan.Zero) CloseIfDone();
            else
            {
                var timer = new DispatcherTimer { Interval = wait };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    CloseIfDone();
                };
                timer.Start();
            }
            return true;
        }
        window.CloseButton.IsDefault = true;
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

/// <summary>Okno z listą operacji. Czym się zajmuje i kiedy znika, decyduje <see cref="OperationsPanel"/>.</summary>
public sealed class OperationsDialog : DialogBase
{
    public readonly Button PauseAll = Steady.Captions(new Button { MinWidth = 110, Content = L.T("Wstrzymaj wszystkie") }, L.T("Wstrzymaj wszystkie"), L.T("Wznów wszystkie"));
    public readonly Slot PauseAllPlace;
    public readonly Button CloseButton = Steady.Captions(new Button { MinWidth = 110, IsCancel = true, Content = L.T("Schowaj") }, L.T("Schowaj"), L.T("Zamknij"));
    public readonly CheckBox CloseOnce = new() { Content = L.T("Zamknij to okno po zakończeniu (tylko teraz)"), VerticalAlignment = VerticalAlignment.Center };
    public readonly Button Settings = new() { Content = L.T("Ustawienia tego okna…"), ToolTip = L.T("Kiedy ma się pokazywać i czy ma się samo zamykać") };
    readonly TextBlock _closesItself = Pieces.Text(L.T("Okno zamknie się samo po zakończeniu. Przy błędach zostanie."), 13, muted: true);
    readonly TextBlock _empty = Pieces.Empty(L.T("Nic się teraz nie kopiuje ani nie przenosi."));
    readonly ScrollViewer _scroll;
    /// <summary>Lista albo „nic się teraz nie kopiuje”.</summary>
    readonly Variants _content;
    readonly Variants _closing;
    readonly Slot _closingPlace;

    public OperationsDialog(UIElement list, double height) : base(L.T("Operacje na plikach"), 900)
    {
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = true;

        _scroll = new ScrollViewer { Content = list, Height = height, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _content = new Variants(_empty, _scroll);
        CloseOnce.ToolTip = L.T("Dotyczy tylko tego, co teraz trwa. Przy błędach okno zostaje.");
        _closesItself.VerticalAlignment = VerticalAlignment.Center;
        _closing = new Variants(CloseOnce, _closesItself);
        _closingPlace = new Slot(_closing);
        var options = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(Settings, Dock.Right);
        options.Children.Add(Settings);
        options.Children.Add(_closingPlace);
        PauseAllPlace = new Slot(PauseAll);

        CloseButton.Click += (_, _) => Close();
        SetBody(new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { _content, options, Buttons(PauseAllPlace, CloseButton) } });
    }

    public void ShowList(bool any) => _content.Show(any ? _scroll : _empty);

    /// <param name="always">Zamyka się samo według ustawień, więc nie ma o co pytać.</param>
    public void ShowClosing(bool always, bool going)
    {
        _closing.Show(always ? _closesItself : CloseOnce);
        _closingPlace.Shown = going;
    }

    public void Release() => _scroll.Content = null;
}

/// <summary>
/// Jedna operacja: tytuł, postęp z wykresami, przyciski, a po zakończeniu podsumowanie i błędy. Od początku do końca tej samej
/// wysokości: błędy z przyciskami stają w miejscu wykresów.
/// </summary>
public sealed class OperationRow : Border
{
    /// <summary>Wysokość wiersza z postępem.</summary>
    public const double FullHeight = 320;
    /// <summary>Sama propozycja dokończenia: opis i przyciski, bez wykresów.</summary>
    const double OfferHeight = 140;
    /// <summary>Odstęp między wierszami listy.</summary>
    public const double Spacing = 12;

    readonly TextBlock _title = Steady.Line(Pieces.Text("", 15, bold: true));
    readonly WorkPlace _info = new() { Margin = new Thickness(0, 6, 0, 10) };
    readonly SyncProgressPanel _progress = new();
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    readonly Slot _buttonsPlace;
    readonly ErrorList _errors = new();
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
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
        cancel.Token.Register(() => Dispatcher.BeginInvoke(() =>
        {
            _cancel!.IsEnabled = false;
            _cancel.Content = L.T("Przerywanie…");
        }));
        _what = $"{what} → {target}";
        Heading = $"{noun}: {_what}";
        _title.Text = L.T($"{noun}: liczenie danych…");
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
        foreach (var c in new FrameworkElement[] { _now, _earlier, _later, _pausePlace, _cancel }) _buttons.Children.Add(c);
        _buttonsPlace = new Slot(_buttons, shown: true);
        DockPanel.SetDock(_actions, Dock.Bottom);
        _problem.Children.Add(_actions);
        _problem.Children.Add(_errors);
        _content = new Variants(_progress, _problem);
        var body = new DockPanel();
        DockPanel.SetDock(_title, Dock.Top);
        DockPanel.SetDock(_info, Dock.Top);
        body.Children.Add(_title);
        body.Children.Add(_info);
        // Przyciski w linii z czasem, na prawo od niego: tytuł ma całą szerokość.
        body.Children.Add(new Grid { Children = { _content, _buttonsPlace } });
        Height = FullHeight;
        Margin = new Thickness(0, 0, 0, Spacing);
        Padding = new Thickness(14, 10, 14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        SetResourceReference(BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        Child = body;
    }

    static Button Small(string text, string? tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
        if (tip != null && text.Length == 1) AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Tytuł okna, gdy jest tylko ta jedna.</summary>
    public string Heading { get; }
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
        if (!IsFinished) _cts.Cancel();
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
        foreach (var (label, run) in actions)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => run();
            _actions.Children.Add(b); // układ: jak wyżej
        }
    }

    /// <summary>Zamknięta przez użytkownika.</summary>
    public void Dismiss() => Dismissed?.Invoke();
}

/// <summary>Karta w rogu okna głównego, gdy okno operacji jest schowane, a coś jeszcze trwa.</summary>
sealed class HiddenOperationsCard : Border
{
    readonly Panel _host;
    readonly TextBlock _text = Steady.Line(Pieces.Text("", 14, bold: true));
    readonly ProgressBar _bar = new() { Height = 4, Minimum = 0, Maximum = 1000, Margin = new Thickness(0, 6, 0, 0) };

    public HiddenOperationsCard(Panel host, Action show)
    {
        _host = host;
        Width = 380;
        Height = CardStack.CardHeight;
        Margin = new Thickness(0, 8, 0, 0);
        Padding = new Thickness(14, 10, 14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "E3AccentTextBrush");
        var button = new Button { Content = L.T("Pokaż"), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => show();
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _text, _bar } });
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
