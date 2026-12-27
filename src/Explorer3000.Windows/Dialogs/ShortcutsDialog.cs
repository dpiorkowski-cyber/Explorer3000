using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Explorer3000.Models;
using Explorer3000.Services;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Skróty klawiszowe: polecenia ze spisu, zmiana, dodanie i odebranie skrótu z ostrzeżeniem o konflikcie, powrót do domyślnych
/// i gotowy zestaw Total Commandera. Zmiany działają od razu. To samo co w wersji dla Linuksa.
/// </summary>
public sealed class ShortcutsDialog : DialogBase
{
    static ShortcutsDialog? _open;

    readonly TextBox _search = new();
    readonly ComboBox _set = new() { MinWidth = 220 };
    readonly StackPanel _rows = new() { Margin = new Thickness(0, 0, 14, 0) };
    readonly TextBlock _nothing = new() { Text = L.T("Nic nie pasuje"), Opacity = 0.7, Margin = new Thickness(16, 8, 16, 0), Visibility = Visibility.Collapsed };
    readonly Button _resetAll = new() { Content = L.T("Przywróć wszystkie domyślne"), Padding = new Thickness(12, 5, 12, 5) };
    readonly Action _save;
    static AppConfig Cfg => App.Config;

    public static void ShowFor(Window owner, Action save)
    {
        if (_open != null)
        {
            _open.Activate();
            return;
        }
        _open = new ShortcutsDialog(save) { Owner = owner };
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    ShortcutsDialog(Action save) : base(L.T("Skróty klawiszowe"), 760)
    {
        _save = save;
        Height = Math.Min(680, SystemParameters.WorkArea.Height - 20);
        MinWidth = 560;
        MinHeight = 360;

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

        var top = new DockPanel { Margin = new Thickness(16, 6, 16, 8) };
        var setLabel = new TextBlock { Text = L.T("Zestaw"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        DockPanel.SetDock(_set, Dock.Right);
        DockPanel.SetDock(setLabel, Dock.Right);
        top.Children.Add(_set);
        top.Children.Add(setLabel);
        var searchLabel = new TextBlock { Text = L.T("Szukaj polecenia albo skrótu, np. F5"), FontSize = 11, Opacity = 0.6 };
        var searchColumn = new StackPanel { Children = { searchLabel, _search } };
        top.Children.Add(searchColumn);

        _resetAll.Click += (_, _) => ResetAll();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, Padding = new Thickness(12, 5, 12, 5) };
        close.Click += (_, _) => Close();
        var bottom = new DockPanel { Margin = new Thickness(16, 8, 16, 14), LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(_resetAll);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(_nothing, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_nothing);
        root.Children.Add(new ScrollViewer { Content = _rows, Margin = new Thickness(16, 0, 2, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        SetBody(root);

        // Zestaw da się też przełączyć w „Ustawieniach programu”.
        Keys.Changed += Refresh;
        Closed += (_, _) => Keys.Changed -= Refresh;
        Fill();
        Loaded += (_, _) => _search.Focus();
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
        _rows.Children.Clear();
        var words = PaletteSearch.Fold(_search.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Fits(AppCommand c)
        {
            var text = PaletteSearch.Fold($"{c.Name} {c.Words} {Keys.Map.Text(c.Id)}");
            return words.All(w => text.Contains(w, StringComparison.Ordinal));
        }
        foreach (var group in AppCommands.All.Where(c => Keys.Available(c.Id) && Fits(c)).GroupBy(c => c.Group))
        {
            _rows.Children.Add(new TextBlock { Text = AppCommands.GroupName(group.Key), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
            foreach (var c in group) _rows.Children.Add(Row(c));
        }
        _nothing.Visibility = _rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _resetAll.IsEnabled = Cfg.KeyShortcuts.Count > 0;
    }

    FrameworkElement Row(AppCommand c)
    {
        var name = new TextBlock { Text = c.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var keys = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var chord in Keys.Map.KeysOf(c.Id)) keys.Children.Add(Chip(c, chord));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (KeyChanges.Changed(Cfg.KeyShortcuts, c.Id))
            buttons.Children.Add(Small(L.T("Domyślny"), L.T($"Przywróć domyślny skrót: {c.Name}"), () =>
            {
                KeyChanges.Reset(Cfg.KeyShortcuts, c.Id);
                Apply();
            }));
        buttons.Children.Add(Small(L.T("Dodaj skrót…"), L.T($"Dodaj skrót: {c.Name}"), () => Assign(c)));

        var grid = new Grid { MinHeight = 34 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(keys, 1);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(name);
        grid.Children.Add(keys);
        grid.Children.Add(buttons);
        return grid;
    }

    static Button Small(string text, string automationName, Action click)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetName(b, automationName);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Skrót z krzyżykiem, który go odbiera.</summary>
    FrameworkElement Chip(AppCommand c, KeyChord chord)
    {
        var text = new TextBlock { Text = chord.Label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var cross = new SymbolIcon { Symbol = SymbolRegular.Dismiss24, FontSize = 11 };
        cross.SetResourceReference(SymbolIcon.ForegroundProperty, "TextFillColorSecondaryBrush");
        var remove = new Button
        {
            Content = cross,
            Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(4, 0, 0, 0), BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent, ToolTip = L.T("Usuń ten skrót"),
        };
        AutomationProperties.SetName(remove, L.T($"Usuń skrót {chord.Label}: {c.Name}"));
        remove.Click += (_, _) =>
        {
            KeyChanges.Remove(Cfg.KeyShortcuts, Cfg.TotalCommanderKeys, c.Id, chord);
            Apply();
        };
        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 1, 2, 1),
            Margin = new Thickness(0, 2, 6, 2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, remove } },
        };
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        return border;
    }

    void Assign(AppCommand c)
    {
        var capture = new CaptureDialog(c) { Owner = this };
        capture.ShowDialog();
        if (capture.Result is not { } chord) return;
        KeyChanges.Add(Cfg.KeyShortcuts, Cfg.TotalCommanderKeys, c.Id, chord);
        Apply();
    }

    void ResetAll()
    {
        if (System.Windows.MessageBox.Show(this, L.T("Usunąć wszystkie własne skróty i wrócić do domyślnych z wybranego zestawu?"), L.T("Skróty klawiszowe"),
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
            return;
        Cfg.KeyShortcuts.Clear();
        Apply();
    }

    /// <summary>„Naciśnij nowy skrót”: pokazuje naciśnięte klawisze, kto ich teraz używa i czego użyć nie można.</summary>
    sealed class CaptureDialog : DialogBase
    {
        public KeyChord? Result { get; private set; }

        readonly TextBlock _pressed = new() { Text = L.T("Naciśnij klawisze…"), FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 10) };
        readonly TextBlock _note = new() { Text = " ", TextWrapping = TextWrapping.Wrap, MinHeight = 40 };
        readonly Button _ok = new() { Content = L.T("Przypisz"), MinWidth = 90, IsEnabled = false, Focusable = false, Padding = new Thickness(12, 5, 12, 5) };
        readonly AppCommand _command;
        KeyChord? _chord;

        public CaptureDialog(AppCommand command) : base(L.T("Nowy skrót"), 440)
        {
            _command = command;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), Focusable = false, Padding = new Thickness(12, 5, 12, 5) };
            cancel.Click += (_, _) => Close();
            _ok.Click += (_, _) =>
            {
                Result = _chord;
                Close();
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { cancel, _ok } };
            var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { new TextBlock { Text = command.Name, TextWrapping = TextWrapping.Wrap }, _pressed, _note, buttons } };
            SetBody(body);
            PreviewKeyDown += OnKey;
        }

        void OnKey(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                Close();
                e.Handled = true;
                return;
            }
            e.Handled = true; // klawisze są dla skrótu, także Tab, Spacja i Enter
            if (Keys.From(e) is not { } chord)
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return; // sam modyfikator
                Show(null, L.T("Tego klawisza nie da się użyć w skrócie."), error: true);
                return;
            }
            if (chord.WhyNot(windows: true) is { } why)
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
            if (error) _note.Foreground = Look.Error;
            else if (warning) _note.Foreground = Look.Warning;
            else _note.ClearValue(TextBlock.ForegroundProperty);
            _chord = error ? null : chord;
            _ok.IsEnabled = _chord != null;
        }
    }
}
