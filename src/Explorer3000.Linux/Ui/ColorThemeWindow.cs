using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Kolory programu”: wybór motywu i podmiana każdego koloru. Zmiany widać od razu w całym programie, ale zapisuje je
/// dopiero „Zapisz”; „Anuluj” i zamknięcie okna wracają do poprzednich.
/// </summary>
public sealed class ColorThemeWindow : DialogWindow
{
    readonly AppConfig _cfg;
    readonly ThemeDraft _draft;
    readonly ComboBox _themes = new() { MinWidth = 260 };
    readonly Button _rename, _remove, _export;
    readonly StackPanel _slots = new() { Spacing = 4 };
    readonly List<Action> _refresh = new();
    readonly DispatcherTimer _apply = new() { Interval = TimeSpan.FromMilliseconds(60) };
    bool _dark, _filling, _saved;

    public ColorThemeWindow(AppConfig cfg) : base(L.T("Kolory programu"), 760)
    {
        _cfg = cfg;
        _draft = new ThemeDraft(cfg);
        _dark = App.IsDark;

        _rename = Look.Button(L.T("Zmień nazwę…"), async () =>
        {
            if (await Dialogs.Input(this, L.T("Nazwa motywu"), L.T("Nazwa:"), ThemeColors.NameOf(_draft.Current)) is not { } name) return;
            _draft.Rename(name);
            FillThemes();
        });
        _remove = Look.Button(L.T("Usuń"), async () =>
        {
            if (!await Dialogs.Confirm(this, L.T("Usuń motyw"), L.T($"Usunąć motyw „{ThemeColors.NameOf(_draft.Current)}”?"), L.T("Usuń"), L.T("Anuluj"))) return;
            _draft.Remove();
            FillThemes();
            Changed();
        });
        var saveAs = Look.Button(L.T("Zapisz jako nowy…"), async () =>
        {
            var name = L.T($"{ThemeColors.NameOf(_draft.Current)} (własny)");
            if (await Dialogs.Input(this, L.T("Nowy motyw"), L.T("Nazwa:"), _draft.IsOwn ? ThemeColors.NameOf(_draft.Current) : name) is not { } chosen) return;
            _draft.SaveAs(chosen);
            FillThemes();
            Changed();
        }, L.T("Obecne kolory jako nowy motyw na liście"));
        _export = Look.Button(L.T("Eksportuj…"), () => _ = ExportAsync(this, _draft.Current, _draft.Background(App.UnreadablePicture)), L.T("Zapisuje motyw do pliku, żeby przenieść go na inny komputer albo komuś wysłać"));
        var import = Look.Button(L.T("Importuj…"), async () =>
        {
            if (await ImportAsync(this) is not { } theme) return;
            _draft.Import(theme);
            FillThemes();
            Changed();
        }, L.T("Dodaje motyw z pliku. Obecne motywy zostają."));
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(Look.Text(L.T("Motyw"), 13));
        top.Children.Add(_themes);
        Body.Children.Add(top);
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var button in new[] { saveAs, _rename, _remove, _export, import }) actions.Children.Add(button);
        Body.Children.Add(actions);
        _themes.SelectionChanged += (_, _) =>
        {
            if (_filling || _themes.SelectedIndex < 0) return;
            _draft.Select(_draft.Themes[_themes.SelectedIndex].Id);
            UpdateButtons();
            Changed();
        };

        var look = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        look.Children.Add(Look.Text(L.T("Kolory dla wyglądu:"), 13));
        foreach (var (dark, label) in new[] { (true, L.T("Ciemny")), (false, L.T("Jasny")) })
        {
            var radio = new RadioButton { Content = label, GroupName = "e3look", IsChecked = _dark == dark };
            radio.IsCheckedChanged += (_, _) =>
            {
                if (radio.IsChecked != true || _dark == dark) return;
                _dark = dark;
                App.ApplyTheme(dark ? "Dark" : "Light"); // podgląd; zapisany wygląd wraca przy zamknięciu
                Changed();
            };
            look.Children.Add(radio);
        }
        Body.Children.Add(look);
        Body.Children.Add(Look.Text(L.T("Kliknij kolor, żeby go zmienić. Zmiany widać od razu w całym programie. Gotowy motyw zostaje bez zmian: pierwsza zmiana tworzy z niego Twój własny."), 12, muted: true));

        if (App.StyleFile is { } used)
        {
            // Na górze, bo inaczej nie wiadomo, czemu wybrany kolor się nie zmienia.
            var state = Look.Text("", 12);
            Body.Children.Add(state);
            _refresh.Add(() => (state.IsVisible, state.Text) = (used.Exists, StyleState(used)));
        }

        foreach (var (title, slots) in ThemeColors.Groups()) AddGroup(title, slots);
        Body.Children.Add(_slots);
        if (App.StyleFile is { } style) AddStyleFile(style);

        AddButton(L.T("Anuluj"), () => Close(false));
        AddButton(L.T("Zapisz"), async () =>
        {
            if (!await SaveAsync(this, _draft, _cfg)) return;
            _saved = true;
            Close(true);
        }, primary: true);

        _apply.Tick += (_, _) =>
        {
            _apply.Stop();
            App.ApplyColors(_draft.Current, _draft.Background(App.UnreadablePicture));
        };
        void Refresh()
        {
            foreach (var refresh in _refresh) refresh();
        }
        App.ColorsChanging += Refresh;
        Closed += (_, _) =>
        {
            App.ColorsChanging -= Refresh;
            _apply.Stop();
            App.ApplyTheme(_cfg.ThemeMode);
            App.ApplyColors();
        };
        FillThemes();
        Changed();
    }

    /// <summary>Czy zapisano (wynik okna przy zamknięciu krzyżykiem jest fałszem).</summary>
    public bool Saved => _saved;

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
        _rename.IsEnabled = _remove.IsEnabled = _draft.IsOwn;
        // Domyślny nie ma własnych kolorów: bez obrazka w tle plik byłby pusty.
        _export.IsEnabled = _draft.Current.Id.Length > 0 || _draft.Background(App.UnreadablePicture).IsOwn;
    }

    /// <summary>Zapisuje zmiany w motywach. Gdy się nie uda, mówi dlaczego i zwraca fałsz.</summary>
    internal static async Task<bool> SaveAsync(Window owner, ThemeDraft draft, AppConfig cfg)
    {
        try
        {
            draft.SaveTo(cfg);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(owner, L.T("Kolory programu"), L.T($"Nie udało się zapisać motywu:\n{ex.Message}"));
            return false;
        }
    }

    /// <summary>
    /// Pyta o miejsce i zapisuje motyw do pliku razem z tym, co widać w tle okna. O własny obrazek użytkownika pyta: może
    /// go nie chcieć nikomu wysyłać.
    /// </summary>
    internal static async Task ExportAsync(Window owner, ColorTheme theme, WindowBackground background)
    {
        if (background.IsOwn)
        {
            // Domyślny motyw nie ma własnych kolorów: bez obrazka plik byłby pusty.
            string[] options = theme.Id.Length > 0 ? [L.T("Dołącz"), L.T("Anuluj"), L.T("Bez obrazka")] : [L.T("Dołącz"), L.T("Anuluj")];
            int answer = await Dialogs.Choose(owner, L.T("Eksportuj motyw"), L.T($"Dołączyć do motywu obrazek z tła okna ({Path.GetFileName(background.Path)})?\n\nKto zaimportuje ten plik, zobaczy ten sam obrazek."), options);
            if (answer == 2) background = WindowBackground.Of(theme);
            else if (answer != 0) return;
        }
        try { theme = ThemeFile.WithBackground(theme, background); }
        catch (Exception ex)
        {
            await Dialogs.Info(owner, L.T("Eksportuj motyw"), ex.Message);
            return;
        }
        var file = await owner.StorageProvider.SaveAsync(new FilePickerSaveOptions
        {
            Title = L.T("Eksportuj motyw"), SuggestedFileName = ThemeFile.FileName(theme), DefaultExtension = ThemeFile.Extension[1..],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try { SafeFile.Write(path, ThemeFile.Export(theme)); }
        catch (Exception ex) { await Dialogs.Info(owner, L.T("Eksportuj motyw"), L.T($"Nie udało się zapisać pliku:\n{ex.Message}")); }
    }

    /// <summary>Motyw z pliku wybranego przez użytkownika. Null, gdy zrezygnował albo pliku nie da się odczytać (wtedy z komunikatem).</summary>
    internal static async Task<ColorTheme?> ImportAsync(Window owner)
    {
        var files = await owner.StorageProvider.OpenAsync(new FilePickerOpenOptions
        {
            Title = L.T("Importuj motyw"),
            FileTypeFilter = [new FilePickerFileType(L.T("Motyw Explorer3000")) { Patterns = ["*" + ThemeFile.Extension] }, FilePickerFileTypes.All],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return null;
        try { return ThemeFile.Read(path); }
        catch (Exception ex)
        {
            await Dialogs.Info(owner, L.T("Importuj motyw"), L.T($"Nie udało się wczytać motywu:\n{ex.Message}"));
            return null;
        }
    }

    /// <summary>Odświeża próbki i (z krótką zwłoką, bo przeciąganie po polu koloru daje wiele zmian) cały program.</summary>
    void Changed()
    {
        foreach (var refresh in _refresh) refresh();
        if (!_apply.IsEnabled) _apply.Start();
    }

    /// <summary>style.css: kolory z pliku mają pierwszeństwo, więc okno mówi, które to i skąd się biorą.</summary>
    void AddStyleFile(UserStyleFile file)
    {
        var head = Look.Text(L.T("Plik style.css"), 14, bold: true);
        head.Margin = new Thickness(0, 8, 0, 0);
        Body.Children.Add(head);
        Body.Children.Add(Look.Text(L.T("Kolory z tego pliku mają pierwszeństwo przed motywem i zmieniają się od razu po jego zapisaniu. Może go tworzyć inny program, na przykład matugen albo pywal, żeby Explorer3000 pasował do reszty systemu."), 12, muted: true));
        Button button = null!;
        button = Look.Button("", async () =>
        {
            try
            {
                if (!file.Exists) file.CreateExample(_draft.Current);
                Desktop.Open(Path.GetDirectoryName(file.Path)!);
            }
            catch (Exception ex) { await Dialogs.Info(this, L.T("Plik style.css"), ex.Message); }
            Changed();
        });
        Body.Children.Add(button);
        _refresh.Add(() => button.Content = file.Exists ? L.T("Pokaż w folderze") : L.T("Utwórz przykładowy plik"));
    }

    static string StyleState(UserStyleFile file)
    {
        var text = L.T($"Kolory podmienione przez plik style.css: {file.Style.Count}");
        return file.Style.Skipped.Count == 0 ? text : text + "\n" + L.T($"Pominięte, bo to nie jest zapis koloru: {string.Join(", ", file.Style.Skipped)}");
    }

    void AddGroup(string title, List<ThemeSlot> slots)
    {
        var head = Look.Text(title, 14, bold: true);
        head.Margin = new Thickness(0, 8, 0, 0);
        _slots.Children.Add(head);
        var grid = new UniformGrid { Columns = 2 };
        foreach (var slot in slots) grid.Children.Add(SlotRow(slot));
        _slots.Children.Add(grid);
    }

    Control SlotRow(ThemeSlot slot)
    {
        // Kratka pod próbką: widać, że kolor jest częściowo przezroczysty.
        var color = new Border { CornerRadius = new CornerRadius(3) };
        var sample = new Border
        {
            Width = 34, Height = 20, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = Look.Muted,
            Background = Checkers, Child = color, VerticalAlignment = VerticalAlignment.Center,
        };
        var hex = Look.Text("", 12, muted: true);
        hex.FontFamily = new FontFamily("monospace");
        var line = new DockPanel();
        DockPanel.SetDock(sample, Dock.Left);
        line.Children.Add(sample);
        DockPanel.SetDock(hex, Dock.Right);
        line.Children.Add(hex);
        var name = Look.Text(ThemeColors.Label(slot), 13);
        name.Margin = new Thickness(8, 0, 8, 0);
        line.Children.Add(name);

        var pick = new Button
        {
            Content = line, Padding = new Thickness(6, 4), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        };
        Avalonia.Automation.AutomationProperties.SetName(pick, ThemeColors.Label(slot));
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
            new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft }.ShowAt(pick);
        };
        var reset = Look.Button("↺", () =>
        {
            _draft.Reset(slot, _dark);
            Changed();
        }, L.T("Wróć do koloru z motywu"));
        Avalonia.Automation.AutomationProperties.SetName(reset, L.T($"Wróć do koloru z motywu: {ThemeColors.Label(slot)}"));
        reset.Padding = new Thickness(7, 2);
        reset.Margin = new Thickness(2, 0, 10, 0);
        _refresh.Add(() =>
        {
            var value = _draft.Palette(_dark)[slot];
            color.Background = new SolidColorBrush(Look.ToColor(value));
            hex.Text = App.StyleFile?.Style.Colors(_dark).ContainsKey(slot) == true ? UserStyle.FileName : value.ToString();
            // Opacity zamiast IsVisible: kolumna z zapisem koloru nie przeskakuje.
            reset.Opacity = _draft.IsChanged(slot, _dark) ? 1 : 0;
            reset.IsHitTestVisible = reset.IsEnabled = _draft.IsChanged(slot, _dark);
        });
        var row = new DockPanel();
        DockPanel.SetDock(reset, Dock.Right);
        row.Children.Add(reset);
        row.Children.Add(pick);
        return row;
    }

    static readonly IBrush Checkers = new DrawingBrush
    {
        TileMode = TileMode.Tile,
        DestinationRect = new RelativeRect(0, 0, 10, 10, RelativeUnit.Absolute),
        Drawing = new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing { Brush = Brushes.White, Geometry = Geometry.Parse("M0,0 H10 V10 H0 Z") },
                new GeometryDrawing { Brush = Brushes.LightGray, Geometry = Geometry.Parse("M0,0 H5 V5 H0 Z M5,5 H10 V10 H5 Z") },
            },
        },
    };
}
