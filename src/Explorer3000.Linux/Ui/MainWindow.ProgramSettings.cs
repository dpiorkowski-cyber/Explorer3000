using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Services.X11;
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
        var export = Look.Button(L.T("Eksportuj…"), () => _ = ColorThemeWindow.ExportAsync(w, ThemeColors.Find(Cfg, Cfg.ColorTheme) ?? BuiltInThemes.All[0], App.Background), L.T("Zapisuje motyw do pliku, żeby przenieść go na inny komputer albo komuś wysłać"));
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
        // Domyślny nie ma własnych kolorów: bez obrazka w tle plik byłby pusty.
        void UpdateExport() => export.IsEnabled = Cfg.ColorTheme.Length > 0 || App.Background.IsOwn;
        UpdateExport();
        Look.Changed += UpdateExport;
        w.Closed += (_, _) => Look.Changed -= UpdateExport;
        colors.SelectionChanged += (_, _) =>
        {
            if (filling || colors.SelectedIndex < 0) return;
            var chosen = ThemeColors.All(Cfg)[colors.SelectedIndex];
            if (chosen.Id == Cfg.ColorTheme) return;
            Cfg.ColorTheme = chosen.Id;
            WindowBackground.ThemeChosen(Cfg, chosen);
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
        var fileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fileRow.Children.Add(Look.Button(L.T("Importuj…"), async () =>
        {
            if (await ColorThemeWindow.ImportAsync(w) is not { } theme) return;
            var draft = new ThemeDraft(Cfg);
            draft.Import(theme);
            if (!await ColorThemeWindow.SaveAsync(w, draft, Cfg)) return;
            FillColors();
            App.ApplyColors();
            ScheduleSave();
        }, L.T("Dodaje motyw z pliku. Obecne motywy zostają.")));
        fileRow.Children.Add(export);
        w.Body.Children.Add(Row(L.T("Motyw w pliku"), fileRow));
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
        AddFileManagerHolder(w);
        var background = Option(w, L.T("Działaj w tle (start z systemem, ikona w zasobniku)"), Cfg.RunInBackground,
            L.T("Zamknięcie okna chowa je do ikony w zasobniku. Explorer3000 startuje razem z pulpitem, więc foldery i Super+E otwierają się od razu.\nW GNOME ikona wymaga rozszerzenia AppIndicator."));
        background.Click += (_, _) =>
        {
            SetRunInBackground(background.IsChecked == true);
            background.IsChecked = Cfg.RunInBackground;
        };
        var driveHelp = L.T("Przycisk w powiadomieniu montuje dysk albo pendrive i go otwiera. Działa, gdy program jest otwarty albo działa w tle.");
        if (Hotkey.Kde.Active)
            driveHelp += "\n" + L.T("Plasma pokazuje przy tym też własne okienko „Dyski i urządzenia”. Wyłączysz je w jego menu ☰: „Wysuń okno, po podłączeniu nowego urządzenia”.");
        var newDrives = Option(w, L.T("Powiadamiaj o podłączonym dysku USB"), Cfg.NotifyNewDrives, driveHelp);
        newDrives.Click += (_, _) =>
        {
            Cfg.NotifyNewDrives = newDrives.IsChecked == true;
            ApplyDriveNotifications();
            ScheduleSave();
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
        AddNativeWayland(w);
        // --- Klawiatura ---
        w.Body.Children.Add(Section(L.T("Klawiatura")));
        var tc = Option(w, L.T("Skróty w stylu Total Commandera"), Cfg.TotalCommanderKeys,
            L.T("F3 podgląd, F4 edycja, F5 kopiuj i F6 przenieś do drugiego panelu (ostatnio aktywnego), Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń, Tab następny panel, Num + i Num - zaznaczanie po wzorcu. Odświeżanie wtedy Ctrl+R."));
        tc.Click += (_, _) =>
        {
            Cfg.TotalCommanderKeys = tc.IsChecked == true;
            Keys.Reload();
            ScheduleSave();
        };
        // To samo da się przełączyć w oknie skrótów.
        void SyncCommander() => tc.IsChecked = Cfg.TotalCommanderKeys;
        Keys.Changed += SyncCommander;
        w.Closed += (_, _) => Keys.Changed -= SyncCommander;
        w.Body.Children.Add(Row(L.T("Własne skróty"), Look.Button(L.T("Skróty klawiszowe…"), () => ShortcutsWindow.ShowFor(w, ScheduleSave))));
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

    /// <summary>„Natywny Wayland (próba)”: tylko w sesji Waylanda, z informacją, którędy okno działa teraz.</summary>
    void AddNativeWayland(DialogWindow w)
    {
        if (!Xlib.IsWaylandSession && !Cfg.NativeWayland) return;
        var now = TryGetPlatformHandle()?.HandleDescriptor == "XID" ? L.T("Teraz okno działa przez X11 (XWayland).") : L.T("Teraz okno działa przez natywny Wayland.");
        var wayland = Option(w, L.T("Natywny Wayland (próba)"), Cfg.NativeWayland,
            L.T("Okno bez XWayland, ostrzejsze przy skalowaniu ekranu. To próba: gdy program się tak nie uruchomi, sam wraca do X11 i wyłącza tę opcję. Poza KDE okno może po Super+E nie wyjść samo na wierzch, a czytniki ekranu go nie widzą. Jednorazowy start przez X11: explorer3000 --x11.") + "\n" + now);
        wayland.Click += async (_, _) =>
        {
            Cfg.NativeWayland = wayland.IsChecked == true;
            ConfigService.Save(Cfg);
            if (await Dialogs.Confirm(w, "Explorer3000", L.T("Zmiana zadziała po ponownym uruchomieniu programu. Uruchomić ponownie teraz?"), L.T("Uruchom ponownie"), L.T("Później")))
                RestartApplication();
        };
    }

    static TextBlock Section(string text)
    {
        var t = Look.Text(text, 14, bold: true);
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    /// <summary>Tło okna: z motywu, własny obrazek albo żadne, do tego układ i przyciemnienie. Działa od razu, jak reszta tego okna.</summary>
    void AddBackground(DialogWindow w)
    {
        var source = new ComboBox { MinWidth = 220, MaxWidth = 260 };
        var sources = new List<string>();
        var percent = Look.Text("", 13);
        percent.VerticalAlignment = VerticalAlignment.Center;
        var dim = new Slider { Minimum = 0, Maximum = BackgroundPicture.MaxDim, Width = 220, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(dim, L.T("Przyciemnienie"));
        var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dimRow.Children.Add(dim);
        dimRow.Children.Add(percent);
        var dimLine = Row(L.T("Przyciemnienie"), dimRow);
        var layout = new ComboBox { ItemsSource = new[] { L.T("Jeden na całe okno"), L.T("Powtarzany w kafelkach") }, SelectedIndex = Cfg.BackgroundTiled ? 1 : 0, MinWidth = 220 };
        var layoutLine = Row(L.T("Układ obrazka"), layout);
        bool filling = false;

        void Refresh()
        {
            filling = true;
            var theme = ThemeColors.Find(Cfg, Cfg.ColorTheme);
            bool own = WindowBackground.UsesOwn(Cfg), themed = WindowBackground.HasOwn(theme);
            var labels = new List<string>();
            sources.Clear();
            void Add(string value, string label)
            {
                sources.Add(value);
                labels.Add(label);
            }
            if (themed) Add(WindowBackground.FromTheme, L.T("Z motywu"));
            if (Cfg.BackgroundPicture.Length > 0)
            {
                var file = Path.GetFileName(Cfg.BackgroundPicture);
                Add("", App.UnreadablePicture == Cfg.BackgroundPicture ? L.T($"{file}: nie da się wczytać") : file);
            }
            Add(WindowBackground.Off, L.T("Bez obrazka"));
            source.ItemsSource = labels;
            source.SelectedIndex = sources.IndexOf(own ? "" : themed && Cfg.BackgroundSource != WindowBackground.Off ? WindowBackground.FromTheme : WindowBackground.Off);
            ToolTip.SetTip(source, own ? Cfg.BackgroundPicture : null);
            layoutLine.IsVisible = own;
            dimLine.IsVisible = own || App.Background.HasPicture;
            dim.Value = own ? Cfg.BackgroundDim : App.Background.Dim;
            percent.Text = $"{(int)dim.Value}%";
            filling = false;
        }
        source.SelectionChanged += (_, _) =>
        {
            if (filling || source.SelectedIndex < 0) return;
            Cfg.BackgroundSource = sources[source.SelectedIndex];
            App.ApplyColors();
            ScheduleSave();
        };
        layout.SelectionChanged += (_, _) =>
        {
            Cfg.BackgroundTiled = layout.SelectedIndex == 1;
            App.UpdateBackground();
            _background.Refresh();
            ScheduleSave();
        };
        dim.ValueChanged += (_, e) =>
        {
            if (filling) return;
            int value = (int)Math.Round(e.NewValue);
            if (WindowBackground.UsesOwn(Cfg)) Cfg.BackgroundDim = value;
            else Cfg.ThemeBackgroundDim = value;
            App.UpdateBackground();
            _background.Refresh();
            percent.Text = $"{value}%";
            ScheduleSave();
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(source);
        line.Children.Add(Look.Button(L.T("Wybierz obrazek…"), async () =>
        {
            var files = await w.StorageProvider.OpenAsync(new FilePickerOpenOptions
            {
                Title = L.T("Obrazek w tle okna"),
                FileTypeFilter = [new FilePickerFileType(L.T("Obrazki")) { Patterns = BackgroundPicture.Extensions.SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() }).ToList() }, FilePickerFileTypes.All],
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            (Cfg.BackgroundPicture, Cfg.BackgroundSource) = (path, "");
            App.SetUnreadablePicture(null);
            App.ApplyColors();
            _background.Reload(); // ten sam plik mógł się od ostatniego razu zmienić
            ScheduleSave();
        }));
        w.Body.Children.Add(Row(L.T("Obrazek w tle okna"), line));
        w.Body.Children.Add(layoutLine);
        w.Body.Children.Add(dimLine);
        Look.Changed += Refresh; // inny motyw może mieć własne tło, a pliku może nie dać się wczytać
        w.Closed += (_, _) => Look.Changed -= Refresh;
        Refresh();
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
