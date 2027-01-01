using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Kolory programu”: wybór motywu i podmiana każdego koloru. Zmiany widać od razu w całym programie, ale zapisuje je
/// dopiero „Zapisz”; „Anuluj” i zamknięcie okna wracają do poprzednich.
/// </summary>
public sealed class ColorThemeDialog : DialogBase
{
    readonly AppConfig _cfg;
    readonly ThemeDraft _draft;
    readonly ComboBox _themes = new() { Width = 320, ItemTemplate = Pieces.ShortText(), Margin = new Thickness(10, 0, 0, 0) };
    readonly Button _rename, _remove, _export;
    readonly StackPanel _slots = new();
    readonly List<Action> _refresh = new();
    readonly DispatcherTimer _apply = new() { Interval = TimeSpan.FromMilliseconds(80) };
    bool _dark, _filling;

    public ColorThemeDialog(AppConfig cfg) : base(L.T("Kolory programu"), 780)
    {
        _cfg = cfg;
        _draft = new ThemeDraft(cfg);
        _dark = ThemeService.IsDark;
        MinWidth = 640;
        MinHeight = 420;
        Height = Math.Min(760, SystemParameters.WorkArea.Height - 40);
        ResizeMode = ResizeMode.CanResize;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 12) };
        _rename = Action(L.T("Zmień nazwę…"), null, () =>
        {
            var current = _draft.Current;
            if (Ask(L.T("Nazwa motywu"), ThemeColors.NameOf(current), L.T("Zmień nazwę"), current.Id) is not { } name) return;
            _draft.Rename(name);
            FillThemes();
        });
        _remove = Action(L.T("Usuń"), null, () =>
        {
            if (!Pieces.Confirm(this, L.T("Usuń motyw"), L.T($"Usunąć motyw „{ThemeColors.NameOf(_draft.Current)}”?"), L.T("Usuń"), L.T("Anuluj"), danger: true)) return;
            _draft.Remove();
            FillThemes();
            Changed();
        });
        var saveAs = Action(L.T("Zapisz jako nowy…"), L.T("Obecne kolory jako nowy motyw na liście"), () =>
        {
            var name = L.T($"{ThemeColors.NameOf(_draft.Current)} (własny)");
            var suggested = _draft.IsOwn ? Unused(ThemeColors.NameOf(_draft.Current)) : Unused(name);
            if (Ask(L.T("Nowy motyw"), suggested, L.T("Zapisz"), null) is not { } chosen) return;
            _draft.SaveAs(chosen);
            FillThemes();
            Changed();
        });
        _export = Action(L.T("Eksportuj…"), L.T("Zapisuje motyw do pliku, żeby przenieść go na inny komputer albo komuś wysłać"), () => Export(this, _draft.Current, _draft.Background(ThemeService.UnreadablePicture)));
        var import = Action(L.T("Importuj…"), L.T("Dodaje motyw z pliku. Obecne motywy zostają."), () =>
        {
            if (Import(this) is not { } theme) return;
            _draft.Import(theme);
            FillThemes();
            Changed();
        });
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        var label = Label(L.T("Motyw"), size: 13);
        label.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(label);
        top.Children.Add(_themes);
        body.Children.Add(top);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        foreach (var button in new[] { saveAs, _rename, _remove, _export, import }) actions.Children.Add(button);
        body.Children.Add(actions);
        _themes.SelectionChanged += (_, _) =>
        {
            if (_filling || _themes.SelectedIndex < 0) return;
            _draft.Select(_draft.Themes[_themes.SelectedIndex].Id);
            UpdateButtons();
            Changed();
        };

        var look = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        var lookLabel = Label(L.T("Kolory dla wyglądu:"), size: 13);
        lookLabel.VerticalAlignment = VerticalAlignment.Center;
        look.Children.Add(lookLabel);
        foreach (var (dark, text) in new[] { (true, L.T("Ciemny")), (false, L.T("Jasny")) })
        {
            var radio = new RadioButton { Content = text, GroupName = "e3look", IsChecked = _dark == dark, Margin = new Thickness(14, 0, 0, 0) };
            radio.Checked += (_, _) =>
            {
                if (_dark == dark) return;
                _dark = dark;
                ThemeService.Apply(dark ? "Dark" : "Light"); // podgląd; zapisany wygląd wraca przy zamknięciu
                Changed();
            };
            look.Children.Add(radio);
        }
        body.Children.Add(look);
        body.Children.Add(Label(L.T("Kliknij kolor, żeby go zmienić. Zmiany widać od razu w całym programie. Gotowy motyw zostaje bez zmian: pierwsza zmiana tworzy z niego Twój własny."), secondary: true, size: 12));
        if (ThemeService.StyleFile is { } used)
        {
            // Na górze, bo inaczej nie wiadomo, czemu wybrany kolor się nie zmienia.
            var state = Steady.Lines(Label("", size: 12), 2);
            state.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(state);
            _refresh.Add(() => state.Text = used.Exists ? StyleState(used) : L.T("Pliku style.css nie ma: kolory bierze wybrany motyw."));
        }

        foreach (var (title, slots) in ThemeColors.Groups()) AddGroup(title, slots);
        body.Children.Add(_slots);
        if (ThemeService.StyleFile is { } style) AddStyleFile(body, style);

        var save = Primary(L.T("Zapisz"), () =>
        {
            if (Save(this, _draft, _cfg)) DialogResult = true;
        });
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true };
        var footer = Buttons(save, cancel);
        footer.Margin = new Thickness(20, 8, 20, 16);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        SetBody(root);

        _apply.Tick += (_, _) =>
        {
            _apply.Stop();
            ThemeService.ApplyColors(_draft.Current, _draft.Background(ThemeService.UnreadablePicture));
        };
        void Refresh()
        {
            foreach (var refresh in _refresh) refresh();
        }
        ThemeService.ColorsChanging += Refresh;
        Closed += (_, _) =>
        {
            ThemeService.ColorsChanging -= Refresh;
            _apply.Stop();
            ThemeService.Apply(_cfg);
        };
        FillThemes();
        Changed();
    }

    static Button Action(string text, string? tip, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(12, 5, 12, 5), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    string? Ask(string title, string initial, string ok, string? except)
    {
        var dialog = new InputDialog(title, L.T("Nazwa:"), initial, ok: ok, check: n => NameProblem(n, except)) { Owner = this };
        return dialog.ShowDialog() == true ? dialog.Value.Trim() : null;
    }

    /// <summary>Dlaczego tej nazwy motywu nie da się przyjąć; null = jest dobra.</summary>
    string? NameProblem(string name, string? except) =>
        name.Length == 0 ? L.T("Wpisz nazwę motywu.")
        : _draft.Themes.Any(t => t.Id != except && string.Equals(ThemeColors.NameOf(t), name, StringComparison.CurrentCultureIgnoreCase))
            ? L.T("Motyw o tej nazwie już jest na liście. Wpisz inną.")
            : null;

    /// <summary>Nazwa, której jeszcze nie ma na liście: podpowiedź w oknie nowego motywu ma dać się przyjąć od razu.</summary>
    string Unused(string name)
    {
        var free = name;
        for (int i = 2; NameProblem(free, null) != null && i < 100; i++) free = $"{name} {i}";
        return free;
    }

    void FillThemes()
    {
        _filling = true;
        var themes = _draft.Themes;
        _themes.ItemsSource = themes.Select(ThemeColors.NameOf).ToList();
        _themes.SelectedIndex = themes.FindIndex(t => t.Id == _draft.Current.Id);
        _filling = false;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var builtIn = L.T("Gotowego motywu nie można zmienić ani usunąć. Najpierw „Zapisz jako nowy…”.");
        Pieces.Enable(_rename, _draft.IsOwn, builtIn);
        Pieces.Enable(_remove, _draft.IsOwn, builtIn);
        // Domyślny nie ma własnych kolorów: bez obrazka w tle plik byłby pusty.
        Pieces.Enable(_export, _draft.Current.Id.Length > 0 || _draft.Background(ThemeService.UnreadablePicture).IsOwn,
            L.T("Motyw domyślny nie ma własnych kolorów. Wybierz inny motyw albo ustaw obrazek w tle."));
    }

    static string Filter => L.T("Motyw Explorer3000") + "|*" + ThemeFile.Extension;

    /// <summary>Zapisuje zmiany w motywach. Gdy się nie uda, mówi dlaczego i zwraca fałsz.</summary>
    internal static bool Save(Window owner, ThemeDraft draft, AppConfig cfg)
    {
        while (true)
        {
            try
            {
                draft.SaveTo(cfg);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!ChoiceDialog.Retry(owner, L.T("Kolory programu"), L.T($"Nie udało się zapisać motywu:\n{SystemMessages.Explain(ex.Message)}"))) return false;
            }
        }
    }

    /// <summary>
    /// Pyta o miejsce i zapisuje motyw do pliku razem z tym, co widać w tle okna. O własny obrazek użytkownika pyta: może
    /// go nie chcieć nikomu wysyłać.
    /// </summary>
    internal static void Export(Window owner, ColorTheme theme, WindowBackground background)
    {
        if (background.IsOwn)
        {
            // Domyślny motyw nie ma własnych kolorów: bez obrazka plik byłby pusty.
            string[] options = theme.Id.Length > 0 ? [L.T("Dołącz"), L.T("Bez obrazka"), L.T("Anuluj")] : [L.T("Dołącz"), L.T("Anuluj")];
            int answer = ChoiceDialog.Ask(owner, L.T("Eksportuj motyw"), L.T($"Dołączyć do motywu obrazek z tła okna ({Path.GetFileName(background.Path)})?\n\nKto zaimportuje ten plik, zobaczy ten sam obrazek."), options);
            if (answer == options.Length - 1) return;
            if (answer == 1) background = WindowBackground.Of(theme);
        }
        try { theme = ThemeFile.WithBackground(theme, background); }
        catch (Exception ex)
        {
            MessageBox.Show(owner, L.T($"Nie udało się dołączyć obrazka:\n{SystemMessages.Explain(ex.Message)}\nWybierz w „Ustawieniach programu” inny obrazek albo eksportuj bez niego."), L.T("Eksportuj motyw"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dialog = new SaveFileDialog { Title = L.T("Eksportuj motyw"), FileName = ThemeFile.FileName(theme), DefaultExt = ThemeFile.Extension, Filter = Filter };
        if (dialog.ShowDialog(owner) != true) return;
        try { SafeFile.Write(dialog.FileName, ThemeFile.Export(theme)); }
        catch (Exception ex)
        {
            if (ChoiceDialog.Retry(owner, L.T("Eksportuj motyw"), L.T($"Nie udało się zapisać pliku. Wybierz inny folder.\n{SystemMessages.Explain(ex.Message)}")))
                Export(owner, theme, background);
        }
    }

    /// <summary>Motyw z pliku wybranego przez użytkownika. Null, gdy zrezygnował albo pliku nie da się odczytać (wtedy z komunikatem).</summary>
    internal static ColorTheme? Import(Window owner)
    {
        while (true)
        {
            var dialog = new OpenFileDialog { Title = L.T("Importuj motyw"), Filter = Filter + "|" + L.T("Wszystkie pliki") + "|*.*" };
            if (dialog.ShowDialog(owner) != true) return null;
            try { return ThemeFile.Read(dialog.FileName); }
            catch (Exception ex)
            {
                if (!Pieces.Confirm(owner, L.T("Importuj motyw"), L.T($"Nie udało się wczytać motywu:\n{SystemMessages.Explain(ex.Message)}"), L.T("Wybierz inny plik"), L.T("Zamknij"))) return null;
            }
        }
    }

    /// <summary>Odświeża próbki i (z krótką zwłoką, bo przeciąganie po polu koloru daje wiele zmian) cały program.</summary>
    void Changed()
    {
        foreach (var refresh in _refresh) refresh();
        if (!_apply.IsEnabled) _apply.Start();
    }

    /// <summary>style.css: kolory z pliku mają pierwszeństwo, więc okno mówi, które to i skąd się biorą.</summary>
    void AddStyleFile(StackPanel body, UserStyleFile file)
    {
        body.Children.Add(Heading(L.T("Plik style.css")));
        body.Children.Add(Label(L.T("Kolory z tego pliku mają pierwszeństwo przed motywem i zmieniają się od razu po jego zapisaniu. Może go tworzyć inny program, na przykład matugen albo pywal, żeby Explorer3000 pasował do reszty systemu."), secondary: true, size: 12));
        var button = Action("", null, () =>
        {
            try
            {
                if (!file.Exists) file.CreateExample(_draft.Current);
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file.Path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.T($"Nie udało się otworzyć folderu z plikiem. Otwórz go w panelu: {file.Path}\n{SystemMessages.Explain(ex.Message)}"), L.T("Plik style.css"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            Changed();
        });
        Steady.Captions(button, L.T("Pokaż w folderze"), L.T("Utwórz przykładowy plik"));
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(button);
        _refresh.Add(() => button.Content = file.Exists ? L.T("Pokaż w folderze") : L.T("Utwórz przykładowy plik"));
    }

    static string StyleState(UserStyleFile file)
    {
        var text = L.T($"Kolory podmienione przez plik style.css: {file.Style.Count}");
        return file.Style.Skipped.Count == 0 ? text : text + "\n" + L.T($"Pominięte, bo to nie jest zapis koloru: {string.Join(", ", file.Style.Skipped)}");
    }

    static TextBlock Heading(string text)
    {
        var head = Label(text);
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(0, 14, 0, 4);
        return head;
    }

    void AddGroup(string title, List<ThemeSlot> slots)
    {
        _slots.Children.Add(Heading(title));
        var grid = new UniformGrid { Columns = 2 };
        foreach (var slot in slots) grid.Children.Add(SlotRow(slot));
        _slots.Children.Add(grid);
    }

    UIElement SlotRow(ThemeSlot slot)
    {
        // Kratka pod próbką: widać, że kolor jest częściowo przezroczysty.
        var color = new Border { CornerRadius = new CornerRadius(3) };
        var sample = new Border
        {
            Width = 34, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = Look.Muted,
            Background = Checkers, Child = color, VerticalAlignment = VerticalAlignment.Center,
        };
        var hex = Label("", secondary: true, size: 12);
        hex.FontFamily = new FontFamily("Consolas");
        hex.VerticalAlignment = VerticalAlignment.Center;
        Steady.Room(hex, "#DD000000", UserStyle.FileName);
        var line = new DockPanel();
        DockPanel.SetDock(sample, Dock.Left);
        line.Children.Add(sample);
        DockPanel.SetDock(hex, Dock.Right);
        line.Children.Add(hex);
        var name = Label(ThemeColors.Label(slot), size: 13);
        name.Margin = new Thickness(8, 0, 8, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(name);

        var pick = new Button
        {
            Content = line, Padding = new Thickness(6, 4, 6, 4), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(pick, ThemeColors.Label(slot));
        pick.Click += (_, _) =>
        {
            var panel = new ColorPickerPanel(_draft.Palette(_dark)[slot], ThemeColors.Opaque(slot));
            panel.Changed += value =>
            {
                bool wasOwn = _draft.IsOwn;
                _draft.Set(slot, _dark, value);
                if (_draft.IsOwn != wasOwn) FillThemes();
                Changed();
            };
            var card = new Border { Child = panel, Padding = new Thickness(14), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
            card.SetResourceReference(Border.BackgroundProperty, "FlyoutBackground");
            card.SetResourceReference(Border.BorderBrushProperty, "FlyoutBorderBrush");
            var popup = new Popup { Child = card, PlacementTarget = pick, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            popup.IsOpen = true;
        };
        var reset = new Button { Content = "↺", ToolTip = L.T("Wróć do koloru z motywu"), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(2, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(reset, L.T($"Wróć do koloru z motywu: {ThemeColors.Label(slot)}"));
        reset.Click += (_, _) =>
        {
            _draft.Reset(slot, _dark);
            Changed();
        };
        var resetSlot = new Slot(reset); // schowany trzyma miejsce, więc kolumna z zapisem koloru nie przeskakuje
        _refresh.Add(() =>
        {
            var value = _draft.Palette(_dark)[slot];
            color.Background = new SolidColorBrush(Look.ToColor(value));
            hex.Text = ThemeService.StyleFile?.Style.Colors(_dark).ContainsKey(slot) == true ? UserStyle.FileName : value.ToString();
            resetSlot.Shown = _draft.IsChanged(slot, _dark);
        });
        var row = new DockPanel();
        DockPanel.SetDock(resetSlot, Dock.Right);
        row.Children.Add(resetSlot);
        row.Children.Add(pick);
        return row;
    }

    static readonly Brush Checkers = new DrawingBrush
    {
        TileMode = TileMode.Tile,
        Viewport = new Rect(0, 0, 10, 10),
        ViewportUnits = BrushMappingMode.Absolute,
        Drawing = new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing(Brushes.White, null, Geometry.Parse("M0,0 H10 V10 H0 Z")),
                new GeometryDrawing(Brushes.LightGray, null, Geometry.Parse("M0,0 H5 V5 H0 Z M5,5 H10 V10 H5 Z")),
            },
        },
    };
}
