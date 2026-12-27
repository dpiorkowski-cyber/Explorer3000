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
    readonly StackPanel _list = new();
    readonly List<OperationRow> _rows = new();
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
        _list.Children.Remove(row);
        if (_rows.Count == 0 && !keepWindow) _window?.Close();
        else Refresh();
    }

    /// <summary>Kolejność na liście: jak w kolejce, na końcu zakończone.</summary>
    public void Refresh()
    {
        var queued = _queue.Items.ToList();
        int Place(OperationRow r) => r.IsFinished ? int.MaxValue : r.Operation is { } op && queued.IndexOf(op) is >= 0 and var i ? i : int.MaxValue - 1;
        var order = _rows.OrderBy(Place).ToList();
        if (!order.SequenceEqual(_list.Children.Cast<OperationRow>()))
        {
            _list.Children.Clear();
            foreach (var row in order) _list.Children.Add(row);
        }
        int left = _rows.Count(r => !r.IsFinished);
        foreach (var row in _rows) row.Refresh(alone: left < 2);
        if (_window is { } w)
        {
            w.Title = _rows.Count == 1 ? _rows[0].Heading : left > 1 ? L.T($"Operacje na plikach ({left})") : L.T("Operacje na plikach");
            w.Empty.Visibility = Shown(_rows.Count == 0);
            w.PauseAll.Visibility = Shown(Active.Count > 1);
            w.PauseAll.Content = AllPaused ? L.T("Wznów wszystkie") : L.T("Wstrzymaj wszystkie");
            w.CloseButton.Content = left > 0 ? L.T("Schowaj") : L.T("Zamknij");
            w.CloseOnce.Visibility = Shown(left > 0);
            w.Checks.Visibility = Shown(_rows.Any(r => !r.IsOffer));
        }
        UpdateCard();
    }

    internal static Visibility Shown(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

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
        var later = _rows.Where(r => !r.IsFinished).Select(r => r.ProgressArea).ToArray();
        var w = _window = new OperationsDialog(_list, later, _main.ScheduleSave) { Owner = _main };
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
    public readonly TextBlock Empty = Label(L.T("Nic się teraz nie kopiuje ani nie przenosi."), secondary: true, size: 13);
    public readonly Button PauseAll = new() { MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
    public readonly Button CloseButton = new() { MinWidth = 110, IsCancel = true };
    public readonly CheckBox CloseOnce = new() { Content = L.T("Zamknij to okno po zakończeniu (tylko teraz)"), Margin = new Thickness(0, 6, 0, 0) };
    public readonly StackPanel Checks = new();
    // Najmniej tyle, ile jedna operacja z postępem, także dołożona do otwartego okna.
    readonly StackPanel _body = new() { Margin = new Thickness(20, 4, 20, 20), MinHeight = 370 };
    readonly UIElement _list;

    /// <param name="later">Postęp trwających operacji: pokazuje się dopiero po policzeniu danych.</param>
    public OperationsDialog(UIElement list, UIElement[] later, Action save) : base(L.T("Operacje na plikach"), 900)
    {
        _list = list;
        Reserve(later);
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = true;

        var auto = new CheckBox { Content = L.T("Zamykaj okno postępu automatycznie po zakończeniu"), IsChecked = App.Config.TransferAutoClose, ToolTip = L.T("To samo ustawienie jest w ⚙ Ustawieniach") };
        CloseOnce.ToolTip = L.T("Tylko ta operacja - ustawienie się nie zmienia");
        CloseOnce.IsEnabled = !App.Config.TransferAutoClose; // przy stałym „zamykaj” zbędne
        auto.Click += (_, _) =>
        {
            App.Config.TransferAutoClose = auto.IsChecked == true;
            CloseOnce.IsEnabled = !App.Config.TransferAutoClose;
            save();
        };
        Checks.Children.Add(auto);
        Checks.Children.Add(CloseOnce);

        CloseButton.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Children = { PauseAll, CloseButton } };
        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(Checks, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(Checks);
        footer.Children.Add(buttons);

        _body.Children.Add(Empty);
        _body.Children.Add(list);
        _body.Children.Add(footer);
        SetBody(_body);
    }

    public void Release() => _body.Children.Remove(_list);
}

/// <summary>Jedna operacja: tytuł, postęp z wykresami, przyciski, a po zakończeniu podsumowanie i błędy.</summary>
public sealed class OperationRow : Border
{
    readonly TextBlock _title = Text(15, bold: true);
    readonly TextBlock _info = Text(13, secondary: true);
    readonly SyncProgressPanel _progress = new() { Visibility = Visibility.Collapsed };
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    readonly Button _earlier, _later, _now, _pause, _cancel;
    readonly CancellationTokenSource _cts;
    readonly string _noun;
    double _done;
    OperationState? _state;

    public OperationRow(string noun, string what, string target, CancellationTokenSource cancel)
    {
        _noun = noun;
        _cts = cancel;
        Margin = new Thickness(0, 0, 0, 12);
        // Przerwać może też zamykanie programu, nie tylko przycisk.
        cancel.Token.Register(() => Dispatcher.BeginInvoke(() =>
        {
            _cancel!.IsEnabled = false;
            _cancel.Content = L.T("Przerywanie…");
        }));
        Heading = $"{noun}: {what} → {target}";
        _title.Text = L.T($"{noun}: liczenie danych…");
        _info.Text = $"{what} → {target}";
        Look.TwoLines(_info, on: true);
        _info.Margin = new Thickness(0, 6, 0, 0);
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
        Child = new StackPanel { Children = { head, _info, _progress, _actions } };
    }

    static TextBlock Text(double size, bool secondary = false, bool bold = false)
    {
        var t = new TextBlock { FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextFillColorSecondaryBrush" : "TextFillColorPrimaryBrush");
        return t;
    }

    Button Small(string text, string? tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, ToolTip = tip };
        if (tip != null && text.Length == 1) AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        _buttons.Children.Add(b);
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
    /// <summary>Część widoczna dopiero po policzeniu danych.</summary>
    public UIElement ProgressArea => _progress;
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
        _progress.Visibility = Visibility.Visible;
        _progress.Start();
        _title.Text = $"{_noun}…";
    }

    /// <param name="alone">Jedyna trwająca: nie ma czego przestawiać.</param>
    public void Refresh(bool alone)
    {
        if (IsFinished) return;
        var state = Operation?.State;
        bool waiting = state == OperationState.Waiting;
        _earlier.Visibility = _later.Visibility = OperationsPanel.Shown(!alone && (waiting || state == OperationState.Paused));
        _now.Visibility = OperationsPanel.Shown(waiting);
        _pause.Visibility = OperationsPanel.Shown(Operation is { CanPause: true });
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
        _progress.Visibility = OperationsPanel.Shown(items > 0 || bytes > 0);
        _title.Text = summary;
        if (!ok) _title.Foreground = Look.Alert;
        Look.TwoLines(_info, on: false);
        _info.Text = errors.Count == 0 ? L.T("Gotowe.") : string.Join("\n", errors.Take(12)) + (errors.Count > 12 ? L.T($"\n… i {errors.Count - 12} więcej") : "");
        _info.Visibility = OperationsPanel.Shown(ok || errors.Count > 0);
        _buttons.Visibility = Visibility.Collapsed;
        SetActions(actions);
    }

    /// <summary>Wiersz bez pracy w toku, np. operacja niedokończona przy poprzednim uruchomieniu.</summary>
    public void Offer(string title, string info, params (string Label, Action Run)[] actions)
    {
        IsFinished = HasProblem = IsOffer = true;
        _title.Text = title;
        Look.TwoLines(_info, on: false);
        _info.Text = info;
        _buttons.Visibility = Visibility.Collapsed;
        SetActions(actions);
    }

    void SetActions((string Label, Action Run)[] actions)
    {
        _actions.Children.Clear();
        foreach (var (label, run) in actions)
        {
            var b = new Button { Content = label, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => run();
            _actions.Children.Add(b);
        }
        _actions.Visibility = OperationsPanel.Shown(actions.Length > 0);
    }

    /// <summary>Zamknięta przez użytkownika.</summary>
    public void Dismiss() => Dismissed?.Invoke();
}

/// <summary>Karta w rogu okna głównego, gdy okno operacji jest schowane, a coś jeszcze trwa.</summary>
sealed class HiddenOperationsCard : Border
{
    readonly Panel _host;
    readonly TextBlock _text = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly ProgressBar _bar = new() { Height = 4, Minimum = 0, Maximum = 1000, Margin = new Thickness(0, 6, 0, 0) };

    public HiddenOperationsCard(Panel host, Action show)
    {
        _host = host;
        Width = 380;
        Margin = new Thickness(0, 8, 0, 0);
        Padding = new Thickness(14, 10, 14, 10);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
        SetResourceReference(BorderBrushProperty, "E3AccentBrush");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var button = new Button { Content = L.T("Pokaż"), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => show();
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(new StackPanel { Children = { _text, _bar } });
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
