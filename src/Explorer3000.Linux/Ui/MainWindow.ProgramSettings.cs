using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// ⚙ → „Ustawienia programu…”: wygląd i motyw kolorów, język, integracja z pulpitem (domyślny menedżer plików, praca w tle, Super+E, terminal),
/// okna otwierania i zapisu, okno postępu kopiowania i własne akcje menu - w jednym oknie zamiast długiego menu
/// (jak w wersji Windows). Zmiany działają od razu, „Zamknij” tylko zamyka okno.
/// </summary>
public partial class MainWindow
{
    DialogWindow? _programSettings;

    void ShowProgramSettings()
    {
        if (_programSettings != null)
        {
            _programSettings.Activate();
            return;
        }
        var w = new DialogWindow(L.T("Ustawienia programu"), 600);
        _programSettings = w;
        w.Closed += (_, _) => _programSettings = null;

        // --- Wygląd ---
        w.Body.Children.Add(Section(L.T("Wygląd")));
        var themes = new[] { ("System", L.T("Jak w systemie")), ("Light", L.T("Jasny")), ("Dark", L.T("Ciemny")) };
        var theme = new ComboBox { ItemsSource = themes.Select(t => t.Item2).ToList(), MinWidth = 220 };
        theme.SelectedIndex = Math.Max(0, Array.FindIndex(themes, t => t.Item1 == Cfg.ThemeMode));
        theme.SelectionChanged += (_, _) =>
        {
            var mode = themes[Math.Max(0, theme.SelectedIndex)].Item1;
            if (mode == Cfg.ThemeMode) return;
            Cfg.ThemeMode = mode;
            App.ApplyTheme(mode);
            ScheduleSave();
        };
        w.Body.Children.Add(Row(L.T("Tryb"), theme));
        var colors = new ComboBox { MinWidth = 220 };
        bool filling = false;
        void FillColors()
        {
            filling = true;
            var all = ThemeColors.All(Cfg);
            colors.ItemsSource = all.Select(ThemeColors.NameOf).ToList();
            colors.SelectedIndex = Math.Max(0, all.FindIndex(t => t.Id == Cfg.ColorTheme));
            filling = false;
        }
        FillColors();
        colors.SelectionChanged += (_, _) =>
        {
            if (filling || colors.SelectedIndex < 0) return;
            var id = ThemeColors.All(Cfg)[colors.SelectedIndex].Id;
            if (id == Cfg.ColorTheme) return;
            Cfg.ColorTheme = id;
            App.ApplyColors();
            ScheduleSave();
        };
        var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        colorRow.Children.Add(colors);
        colorRow.Children.Add(Look.Button(L.T("Zmień kolory…"), async () =>
        {
            var window = new ColorThemeWindow(Cfg);
            await window.ShowDialog<bool>(w);
            if (!window.Saved) return;
            FillColors();
            ScheduleSave();
        }));
        w.Body.Children.Add(Row(L.T("Motyw kolorów"), colorRow));
        AddBackground(w);
        var languages = LanguageChoices();
        var language = new ComboBox { ItemsSource = languages.Select(l => l.Label).ToList(), MinWidth = 220 };
        language.SelectedIndex = Math.Max(0, Array.FindIndex(languages, l => l.Setting == Cfg.Language));
        language.SelectionChanged += (_, _) =>
        {
            var setting = languages[Math.Max(0, language.SelectedIndex)].Setting;
            if (setting != Cfg.Language) _ = SetLanguageAsync(setting, ask: true);
        };
        w.Body.Children.Add(Row("Język / Language", language)); // i18n: bez tłumaczenia

        // --- Integracja z pulpitem ---
        w.Body.Children.Add(Section(L.T("Integracja z pulpitem")));
        CheckBox? hotkey = null;
        var asDefault = Option(w, L.T("Ustaw jako domyślny menedżer plików"), DefaultFileManager.IsEnabled,
            L.T("Foldery otwierane z pulpitu, menu i innych programów (xdg-open) będą otwierać się w Explorer3000."));
        asDefault.Click += async (_, _) =>
        {
            await ToggleDefaultFileManager();
            asDefault.IsChecked = DefaultFileManager.IsEnabled;
            hotkey!.IsChecked = Hotkey.IsSupported && Hotkey.IsEnabled; // włączenie menedżera ustawia też Super+E
        };
        var background = Option(w, L.T("Działaj w tle (start z systemem, ikona w zasobniku)"), Cfg.RunInBackground,
            L.T("Zamknięcie okna chowa je do ikony w zasobniku. Explorer3000 startuje razem z pulpitem, więc foldery i Super+E otwierają się od razu.\nW GNOME ikona wymaga rozszerzenia AppIndicator."));
        background.Click += (_, _) =>
        {
            SetRunInBackground(background.IsChecked == true);
            background.IsChecked = Cfg.RunInBackground;
        };
        hotkey = Option(w, L.T("Super+E otwiera Explorer3000"), Hotkey.IsSupported && Hotkey.IsEnabled,
            Hotkey.IsSupported
                ? L.T("Skrót w ustawieniach pulpitu. Super+E przestaje otwierać folder domowy w poprzednim menedżerze; po wyłączeniu wraca.")
                : L.T("Skrót umiemy ustawić tylko w Cinnamonie, GNOME i KDE Plasma."));
        hotkey.IsEnabled = Hotkey.IsSupported;
        hotkey.Click += (_, _) =>
        {
            bool enable = hotkey.IsChecked == true;
            if (TrySetHotkey(enable) && !(enable && Hotkey.Kde.NeedsLogin)) // o ponownym zalogowaniu mówi już TrySetHotkey
                SetStatus(enable ? L.T("Super+E otwiera teraz Explorer3000") : L.T("Super+E wróciło do poprzedniej akcji"));
            hotkey.IsChecked = Hotkey.IsEnabled;
        };
        // Terminal dla „Otwórz terminal tutaj”, skryptów z ulubionych, własnych akcji i SSH.
        var terminals = Desktop.InstalledTerminals();
        if (Cfg.PreferredTerminal is { Length: > 0 } chosen && !terminals.Contains(chosen)) terminals.Add(chosen);
        var terminal = new ComboBox { ItemsSource = new[] { L.T("Automatycznie") }.Concat(terminals).ToList(), MinWidth = 220 };
        terminal.SelectedIndex = Cfg.PreferredTerminal is { Length: > 0 } pt ? terminals.IndexOf(pt) + 1 : 0;
        ToolTip.SetTip(terminal, L.T("Automatycznie: w KDE konsole, w innych pulpitach domyślny terminal systemu (x-terminal-emulator) albo pierwszy znaleziony."));
        terminal.SelectionChanged += (_, _) =>
        {
            var value = terminal.SelectedIndex > 0 ? terminals[terminal.SelectedIndex - 1] : null;
            if (value == Cfg.PreferredTerminal) return;
            Cfg.PreferredTerminal = value;
            ScheduleSave();
        };
        w.Body.Children.Add(Row(L.T("Terminal"), terminal));
        // --- Klawiatura ---
        w.Body.Children.Add(Section(L.T("Klawiatura")));
        var tc = Option(w, L.T("Skróty w stylu Total Commandera"), Cfg.TotalCommanderKeys,
            L.T("F3 podgląd, F4 edycja, F5 kopiuj i F6 przenieś do drugiego panelu (ostatnio aktywnego), Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń. Odświeżanie wtedy Ctrl+R."));
        tc.Click += (_, _) =>
        {
            Cfg.TotalCommanderKeys = tc.IsChecked == true;
            ScheduleSave();
        };
        // --- Edytory („Edytuj” w menu pliku) ---
        w.Body.Children.Add(Section(L.T("Edytory")));
        var editors = Editors.Installed;
        var systemDefault = Editors.SystemDefault;
        var editorNames = new List<string> { systemDefault == null ? L.T("Domyślny systemu") : L.T($"Domyślny systemu ({systemDefault.Name})") };
        editorNames.AddRange(editors.Select(e => e.Name));
        var defaultEditor = new ComboBox { ItemsSource = editorNames, MinWidth = 220 };
        defaultEditor.SelectedIndex = Math.Max(0, editors.FindIndex(e => e.Id == Cfg.DefaultEditor) + 1);
        defaultEditor.SelectionChanged += (_, _) =>
        {
            int i = defaultEditor.SelectedIndex;
            Cfg.DefaultEditor = i <= 0 ? null : editors[i - 1].Id;
            ScheduleSave();
        };
        w.Body.Children.Add(Row(L.T("Edytor tekstu"), defaultEditor));
        var assignments = new StackPanel { Spacing = 4 };
        void FillAssignments()
        {
            assignments.Children.Clear();
            if (Cfg.Editors.Count == 0)
            {
                var none = Look.Text(L.T("Brak przypisań. Prawy klik na pliku → „Edytuj w” → „Zawsze edytuj pliki … w…”."), 12, muted: true);
                none.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                assignments.Children.Add(none);
                return;
            }
            foreach (var (key, id) in Cfg.Editors.OrderBy(p => p.Key, StringComparer.Ordinal).ToList())
            {
                var name = Editors.ById(id)?.Name ?? L.T($"{id} (nie zainstalowany)");
                var line = new DockPanel();
                var remove = Look.Button(L.T("Usuń"), () =>
                {
                    Cfg.Editors.Remove(key);
                    ScheduleSave();
                    FillAssignments();
                });
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                var text = Look.Text($"{key}  →  {name}", 13);
                text.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(text);
                assignments.Children.Add(line);
            }
        }
        FillAssignments();
        w.Body.Children.Add(assignments);

        // --- Okna i menu ---
        w.Body.Children.Add(Section(L.T("Okna i menu kontekstowe")));
        var more = new WrapPanel();
        void Action(string text, Action click)
        {
            var b = Look.Button(text, click);
            b.Margin = new Thickness(0, 0, 8, 6);
            more.Children.Add(b);
        }
        Action(L.T("Okna otwierania i zapisu…"), ShowFileDialogSettings);
        Action(L.T("Okno postępu kopiowania…"), async () =>
        {
            if (await new TransferProgressSettingsWindow(Cfg).ShowDialog<bool>(w)) ScheduleSave();
        });
        Action(L.T("Własne akcje menu…"), EditCustomActions);
        w.Body.Children.Add(more);

        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        w.Show(this);
    }

    static TextBlock Section(string text)
    {
        var t = Look.Text(text, 14, bold: true);
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    /// <summary>Obrazek w tle okna: plik i przyciemnienie. Działa od razu, jak reszta tego okna.</summary>
    void AddBackground(DialogWindow w)
    {
        var name = Look.Text("", 13);
        name.VerticalAlignment = VerticalAlignment.Center;
        name.MaxWidth = 210;
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var percent = Look.Text("", 13);
        percent.VerticalAlignment = VerticalAlignment.Center;
        var dim = new Slider { Minimum = 0, Maximum = BackgroundPicture.MaxDim, Value = Cfg.BackgroundDim, Width = 220 };
        Avalonia.Automation.AutomationProperties.SetName(dim, L.T("Przyciemnienie"));
        var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dimRow.Children.Add(dim);
        dimRow.Children.Add(percent);
        var dimLine = Row(L.T("Przyciemnienie"), dimRow);
        var layout = new ComboBox { ItemsSource = new[] { L.T("Jeden na całe okno"), L.T("Powtarzany w kafelkach") }, SelectedIndex = Cfg.BackgroundTiled ? 1 : 0, MinWidth = 220 };
        layout.SelectionChanged += (_, _) =>
        {
            _background.Tiled = Cfg.BackgroundTiled = layout.SelectedIndex == 1;
            ScheduleSave();
        };
        var layoutLine = Row(L.T("Układ obrazka"), layout);
        Button remove = null!;
        remove = Look.Button(L.T("Usuń"), () => _ = SetAsync(""), L.T("Okno bez obrazka. Plik zostaje na dysku."));
        async Task SetAsync(string path)
        {
            Cfg.BackgroundPicture = path;
            ScheduleSave();
            Describe(await _background.ShowAsync(path));
        }
        void Describe(bool loaded)
        {
            bool any = Cfg.BackgroundPicture.Length > 0;
            name.Text = !any ? L.T("Brak") : loaded ? Path.GetFileName(Cfg.BackgroundPicture) : L.T($"{Path.GetFileName(Cfg.BackgroundPicture)}: nie da się wczytać");
            ToolTip.SetTip(name, any ? Cfg.BackgroundPicture : null);
            percent.Text = $"{Cfg.BackgroundDim}%";
            remove.IsVisible = layoutLine.IsVisible = dimLine.IsVisible = any;
        }
        dim.ValueChanged += (_, e) =>
        {
            int value = (int)Math.Round(e.NewValue);
            if (value == Cfg.BackgroundDim) return;
            _background.Dim = Cfg.BackgroundDim = value;
            percent.Text = $"{value}%";
            ScheduleSave();
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(name);
        line.Children.Add(Look.Button(L.T("Wybierz obrazek…"), async () =>
        {
            var files = await w.StorageProvider.OpenAsync(new FilePickerOpenOptions
            {
                Title = L.T("Obrazek w tle okna"),
                FileTypeFilter = [new FilePickerFileType(L.T("Obrazki")) { Patterns = BackgroundPicture.Extensions.SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() }).ToList() }, FilePickerFileTypes.All],
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await SetAsync(path);
        }));
        line.Children.Add(remove);
        w.Body.Children.Add(Row(L.T("Obrazek w tle okna"), line));
        w.Body.Children.Add(layoutLine);
        w.Body.Children.Add(dimLine);
        Describe(Cfg.BackgroundPicture.Length == 0 || _background.HasPicture);
    }

    static Control Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        var l = Look.Text(label, 13);
        l.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(control, 1);
        grid.Children.Add(l);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>Pole z opisem pod spodem.</summary>
    static CheckBox Option(DialogWindow w, string text, bool isChecked, string help)
    {
        var box = new CheckBox { Content = text, IsChecked = isChecked };
        var h = Look.Text(help, 12, muted: true);
        h.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        h.Margin = new Thickness(28, 0, 0, 0);
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(h);
        w.Body.Children.Add(panel);
        return box;
    }
}
