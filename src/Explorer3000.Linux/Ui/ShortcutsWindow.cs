using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Skróty klawiszowe: wszystkie polecenia ze spisu, zmiana, dodanie i odebranie skrótu z ostrzeżeniem o konflikcie,
/// powrót do domyślnych i gotowy zestaw Total Commandera. Zmiany działają od razu.
/// </summary>
sealed class ShortcutsWindow : Window
{
    static ShortcutsWindow? _open;

    readonly TextBox _search = new() { PlaceholderText = L.T("Szukaj polecenia albo skrótu, np. F5") };
    readonly ComboBox _set = Steady.Choice(new() { MinWidth = 220 });
    readonly StackPanel _rows = new() { Margin = new Thickness(0, 0, 14, 0) };
    readonly Variants _list;
    readonly Control _scroll, _none;
    readonly Button _resetAll;
    readonly Action _save;
    static AppConfig Cfg => App.Config;

    public static void ShowFor(Window owner, Action save)
    {
        if (_open != null)
        {
            _open.Activate();
            return;
        }
        _open = new ShortcutsWindow(save);
        _open.Closed += (_, _) => _open = null;
        _open.Show(owner);
    }

    ShortcutsWindow(Action save)
    {
        _save = save;
        Title = L.T("Skróty klawiszowe");
        Width = 760;
        Height = 680;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Topmost = Cfg.AlwaysOnTop;

        _set.ItemsSource = new[] { L.T("Standardowy"), "Total Commander" };
        _set.SelectedIndex = Cfg.TotalCommanderKeys ? 1 : 0;
        AutomationProperties.SetName(_set, L.T("Zestaw skrótów"));
        _set.SelectionChanged += (_, _) =>
        {
            bool commander = _set.SelectedIndex == 1;
            if (commander == Cfg.TotalCommanderKeys) return;
            Cfg.TotalCommanderKeys = commander;
            Apply();
        };
        _search.TextChanged += (_, _) => Fill();
        AutomationProperties.SetName(_search, L.T("Szukaj skrótu"));

        var setLabel = Look.Text(L.T("Zestaw"));
        setLabel.VerticalAlignment = VerticalAlignment.Center;
        setLabel.Margin = new Thickness(14, 0, 8, 0);
        var top = new DockPanel { Margin = new Thickness(16, 14, 16, 8) };
        DockPanel.SetDock(_set, Dock.Right);
        DockPanel.SetDock(setLabel, Dock.Right);
        top.Children.Add(_set);
        top.Children.Add(setLabel);
        top.Children.Add(_search);

        _resetAll = Look.Button(L.T("Przywróć wszystkie domyślne"), () => _ = ResetAllAsync());
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        var bottom = new DockPanel { Margin = new Thickness(16, 8, 16, 14), LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(_resetAll);

        var scroll = new ScrollViewer { Content = _rows };
        var clear = Look.Button(L.T("Wyczyść szukanie"), () => _search.Text = "");
        clear.HorizontalAlignment = HorizontalAlignment.Center;
        var nothing = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 14, 0), Children = { Pieces.Empty(L.T("Żadne polecenie nie pasuje do wpisanego tekstu.")), clear } };
        (_scroll, _none) = (scroll, nothing);
        _list = new Variants(scroll, nothing) { Margin = new Thickness(16, 0, 2, 0) };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_list);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        // Zestaw da się też przełączyć w „Ustawieniach programu”.
        Keys.Changed += Refresh;
        Closed += (_, _) => Keys.Changed -= Refresh;
        Fill();
        Opened += (_, _) => _search.Focus();
    }

    void Refresh()
    {
        _set.SelectedIndex = Cfg.TotalCommanderKeys ? 1 : 0;
        Fill();
    }

    void Apply()
    {
        _save();
        Keys.Reload();
    }

    void Fill()
    {
        _rows.Children.Clear(); // układ: lista w przewijanym polu o stałym miejscu
        var words = PaletteSearch.Fold(_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Fits(AppCommand c)
        {
            var text = PaletteSearch.Fold($"{c.Name} {c.Words} {Keys.Map.Text(c.Id)}");
            return words.All(w => text.Contains(w, StringComparison.Ordinal));
        }
        foreach (var group in AppCommands.All.Where(Fits).GroupBy(c => c.Group))
        {
            var header = Look.Text(AppCommands.GroupName(group.Key), 14, bold: true);
            header.Margin = new Thickness(0, 12, 0, 4);
            _rows.Children.Add(header);
            foreach (var c in group) _rows.Children.Add(Row(c));
        }
        _list.Show(_rows.Children.Count == 0 ? _none : _scroll);
        Pieces.Enable(_resetAll, Cfg.KeyShortcuts.Count > 0, L.T("Wszystkie skróty są już domyślne."));
    }

    Control Row(AppCommand c)
    {
        var name = Look.Text(c.Name, 13);
        // Wszystko od góry wiersza: druga linia skrótów nie przesuwa pierwszej (np. po zmianie zestawu).
        name.VerticalAlignment = VerticalAlignment.Top;
        name.Margin = new Thickness(0, 7, 0, 0);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var keys = new WrapPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var chord in Keys.Map.KeysOf(c.Id)) keys.Children.Add(Chip(c, chord));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        // Miejsce na „Domyślny” jest w każdym wierszu, więc pierwsza zmiana skrótu nie przesuwa kolumn.
        buttons.Children.Add(new Slot(Small(L.T("Domyślny"), L.T($"Przywróć domyślny skrót: {c.Name}"), () =>
        {
            KeyChanges.Reset(Cfg.KeyShortcuts, c.Id);
            Apply();
        }), KeyChanges.Changed(Cfg.KeyShortcuts, c.Id)));
        buttons.Children.Add(Small(L.T("Dodaj skrót…"), L.T($"Dodaj skrót: {c.Name}"), () => _ = AssignAsync(c)));

        // Wszystkie wiersze jednej wysokości: dwie linie skrótów, a gdyby było ich więcej, przewijają się w kratce.
        var chips = new ScrollViewer { Content = keys, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("5*,4*,Auto"), Height = 56 };
        Grid.SetColumn(chips, 1);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(name);
        grid.Children.Add(chips);
        grid.Children.Add(buttons);
        return grid;
    }

    static Button Small(string text, string automationName, Action click)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(8, 3), Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetName(b, automationName);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Skrót z krzyżykiem, który go odbiera.</summary>
    Control Chip(AppCommand c, KeyChord chord)
    {
        var text = Look.Text(chord.Label, 12);
        text.VerticalAlignment = VerticalAlignment.Center;
        var remove = new Button { Content = Look.Symbol(Look.Sym.Dismiss, 10), Padding = new Thickness(4, 2), Margin = new Thickness(4, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(remove, L.T("Usuń ten skrót"));
        AutomationProperties.SetName(remove, L.T($"Usuń skrót {chord.Label}: {c.Name}"));
        remove.Click += (_, _) =>
        {
            KeyChanges.Remove(Cfg.KeyShortcuts, Cfg.TotalCommanderKeys, c.Id, chord);
            Apply();
        };
        return new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Stroke,
            Background = Look.Card,
            Padding = new Thickness(8, 1, 2, 1),
            Margin = new Thickness(0, 2, 6, 2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, remove } },
        };
    }

    async Task AssignAsync(AppCommand c)
    {
        var capture = new CaptureWindow(c);
        await capture.ShowDialog<bool>(this);
        if (capture.Result is not { } chord) return;
        KeyChanges.Add(Cfg.KeyShortcuts, Cfg.TotalCommanderKeys, c.Id, chord);
        Apply();
    }

    async Task ResetAllAsync()
    {
        if (!await Dialogs.Confirm(this, L.T("Skróty klawiszowe"), L.T("Usunąć wszystkie własne skróty i wrócić do domyślnych z wybranego zestawu?"), L.T("Przywróć"), L.T("Anuluj"))) return;
        Cfg.KeyShortcuts.Clear();
        Apply();
    }

    /// <summary>„Naciśnij nowy skrót”: pokazuje naciśnięte klawisze, kto ich teraz używa i czego użyć nie można.</summary>
    sealed class CaptureWindow : DialogWindow
    {
        public KeyChord? Result { get; private set; }

        readonly TextBlock _pressed = Steady.Line(Look.Text(L.T("Naciśnij klawisze…"), 20, bold: true));
        readonly TextBlock _note = Steady.Lines(Look.Text("", 13), 3);
        readonly Button _ok;
        readonly AppCommand _command;
        KeyChord? _chord;

        public CaptureWindow(AppCommand command) : base(L.T("Nowy skrót"), 440)
        {
            _command = command;
            Body.Children.Add(Look.Text(command.Name));
            _pressed.TextAlignment = TextAlignment.Center;
            _pressed.Margin = new Thickness(0, 10);
            // Klawiatura na tym polu, a nie na samym oknie: okno gubiło pierwszy naciśnięty klawisz.
            var zone = new Border { Focusable = true, FocusAdorner = null, Background = Brushes.Transparent, Child = _pressed };
            Body.Children.Add(zone);
            Body.Children.Add(_note);
            AddButton(L.T("Anuluj"), () => Close(false)).Focusable = false;
            _ok = AddButton(L.T("Przypisz"), () =>
            {
                Result = _chord;
                Close(true);
            });
            // Klawisze idą do okna, nie do przycisków: Enter i Spacja też mogą być skrótem.
            _ok.Classes.Add("accent");
            _ok.Focusable = false;
            Pieces.Enable(_ok, false, L.T("Najpierw naciśnij nowy skrót."));
            Opened += (_, _) => zone.Focus();
            AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        }

        void OnKey(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) return; // zamyka okno
            e.Handled = true;
            if (Keys.From(e) is not { } chord)
            {
                if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return; // sam modyfikator
                Show(null, L.T("Tego klawisza nie da się użyć w skrócie."), error: true);
                return;
            }
            if (chord.WhyNot(windows: false) is { } why)
            {
                Show(chord, why, error: true);
                return;
            }
            var owner = Keys.Map.Owner(chord);
            if (owner == null) Show(chord, L.T("Ten skrót jest wolny."), error: false);
            else if (owner.Id == _command.Id) Show(chord, L.T("To polecenie ma już ten skrót."), error: true);
            else Show(chord, L.T($"Uwaga: ten skrót ma teraz „{owner.Name}”. Po przypisaniu tamto polecenie go straci."), error: false, warning: true);
        }

        void Show(KeyChord? chord, string note, bool error, bool warning = false)
        {
            _pressed.Text = chord?.Label ?? L.T("Naciśnij klawisze…");
            _note.Text = note;
            _note.Foreground = error ? Look.Error : warning ? Look.Warning : Look.Muted;
            _chord = error ? null : chord;
            Pieces.Enable(_ok, _chord != null, note);
        }
    }
}
