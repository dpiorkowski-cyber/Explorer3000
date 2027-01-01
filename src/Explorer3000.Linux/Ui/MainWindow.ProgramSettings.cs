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
/// (jak w wersji Windows). Kategorie są po lewej jak w Pomocy. Zmiany działają od razu, „Zamknij” tylko zamyka okno.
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
        var w = new DialogWindow(L.T("Ustawienia programu"), 820);
        _programSettings = w;
        w.Closed += (_, _) => _programSettings = null;

        var pages = new List<(string Title, StackPanel Body)>();
        StackPanel Page(string title)
        {
            var body = new StackPanel { Spacing = 12, Margin = new Thickness(20, 4, 0, 4) };
            pages.Add((title, body));
            return body;
        }

        // --- Wygląd ---
        var page = Page(L.T("Wygląd"));
        var themes = new[] { ("System", L.T("Jak w systemie")), ("Light", L.T("Jasny")), ("Dark", L.T("Ciemny")) };
        var theme = Steady.Choice(new ComboBox { ItemsSource = themes.Select(t => t.Item2).ToList(), MinWidth = 220 });
        theme.SelectedIndex = Math.Max(0, Array.FindIndex(themes, t => t.Item1 == Cfg.ThemeMode));
        theme.SelectionChanged += (_, _) =>
        {
            var mode = themes[Math.Max(0, theme.SelectedIndex)].Item1;
            if (mode == Cfg.ThemeMode) return;
            Cfg.ThemeMode = mode;
            App.ApplyTheme(mode);
            ScheduleSave();
        };
        page.Children.Add(Row(L.T("Tryb"), theme));
        var colors = new ComboBox { Width = 220, ItemTemplate = Pieces.ShortText };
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
        void UpdateExport() => Pieces.Enable(export, Cfg.ColorTheme.Length > 0 || App.Background.IsOwn,
            L.T("Motyw domyślny nie ma własnych kolorów. Wybierz inny motyw albo ustaw obrazek w tle."));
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
        page.Children.Add(Row(L.T("Motyw kolorów"), colorRow));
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
        page.Children.Add(Row(L.T("Motyw w pliku"), fileRow));
        AddBackground(w, page);
        var languages = LanguageChoices();
        var language = Steady.Choice(new ComboBox { ItemsSource = languages.Select(l => l.Label).ToList(), MinWidth = 220 });
        language.SelectedIndex = Math.Max(0, Array.FindIndex(languages, l => l.Setting == Cfg.Language));
        language.SelectionChanged += (_, _) =>
        {
            var setting = languages[Math.Max(0, language.SelectedIndex)].Setting;
            if (setting != Cfg.Language) _ = SetLanguageAsync(setting, ask: true);
        };
        page.Children.Add(Row("Język / Language", language)); // i18n: bez tłumaczenia

        // --- Integracja z pulpitem ---
        page = Page(L.T("Pulpit i działanie w tle"));
        CheckBox? hotkey = null;
        var asDefault = Option(page, L.T("Ustaw jako domyślny menedżer plików"), DefaultFileManager.IsEnabled,
            L.T("Foldery otwierane z pulpitu, menu i innych programów będą otwierać się w Explorer3000."));
        asDefault.Click += async (_, _) =>
        {
            await ToggleDefaultFileManager();
            asDefault.IsChecked = DefaultFileManager.IsEnabled;
            hotkey!.IsChecked = Hotkey.IsSupported && Hotkey.IsEnabled; // włączenie menedżera ustawia też Super+E
        };
        AddFileManagerHolder(page);
        var background = Option(page, L.T("Działaj w tle (start z systemem, ikona w zasobniku)"), Cfg.RunInBackground,
            L.T("Zamknięcie okna chowa je do ikony w zasobniku. Explorer3000 startuje razem z pulpitem, więc foldery i Super+E otwierają się od razu.\nW GNOME ikona wymaga rozszerzenia AppIndicator."));
        background.Click += (_, _) =>
        {
            SetRunInBackground(background.IsChecked == true);
            background.IsChecked = Cfg.RunInBackground;
        };
        var driveHelp = L.T("Przycisk w powiadomieniu montuje dysk albo pendrive i go otwiera. Działa, gdy program jest otwarty albo działa w tle.");
        if (Hotkey.Kde.Active)
            driveHelp += "\n" + L.T("Plasma pokazuje przy tym też własne okienko „Dyski i urządzenia”. Wyłączysz je w jego menu ☰: „Wysuń okno, po podłączeniu nowego urządzenia”.");
        var newDrives = Option(page, L.T("Powiadamiaj o podłączonym dysku USB"), Cfg.NotifyNewDrives, driveHelp);
        newDrives.Click += (_, _) =>
        {
            Cfg.NotifyNewDrives = newDrives.IsChecked == true;
            ApplyDriveNotifications();
            ScheduleSave();
        };
        hotkey = Option(page, L.T("Super+E otwiera Explorer3000"), Hotkey.IsSupported && Hotkey.IsEnabled,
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
        var terminal = Steady.Choice(new ComboBox { ItemsSource = new[] { L.T("Automatycznie") }.Concat(terminals).ToList(), MinWidth = 220 });
        terminal.SelectedIndex = Cfg.PreferredTerminal is { Length: > 0 } pt ? terminals.IndexOf(pt) + 1 : 0;
        ToolTip.SetTip(terminal, L.T("Automatycznie: w KDE konsole, w innych pulpitach domyślny terminal systemu (x-terminal-emulator) albo pierwszy znaleziony."));
        terminal.SelectionChanged += (_, _) =>
        {
            var value = terminal.SelectedIndex > 0 ? terminals[terminal.SelectedIndex - 1] : null;
            if (value == Cfg.PreferredTerminal) return;
            Cfg.PreferredTerminal = value;
            ScheduleSave();
        };
        page.Children.Add(Row(L.T("Terminal"), terminal));
        AddNativeWayland(w, page);
        // --- Klawiatura ---
        page = Page(L.T("Klawiatura"));
        var tc = Option(page, L.T("Skróty w stylu Total Commandera"), Cfg.TotalCommanderKeys,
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
        page.Children.Add(Row(L.T("Własne skróty"), Look.Button(L.T("Skróty klawiszowe…"), () => ShortcutsWindow.ShowFor(w, ScheduleSave))));
        // --- Pliki i edytory („Edytuj” w menu pliku) ---
        page = Page(L.T("Pliki i edytory"));
        var replaced = Steady.Choice(new ComboBox
        {
            ItemsSource = new[] { L.T("Do kosza, da się je odzyskać"), L.T("Usuwaj od razu, oszczędza miejsce") }, SelectedIndex = Cfg.KeepReplaced ? 0 : 1, MinWidth = 220,
        });
        ToolTip.SetTip(replaced, L.T("Dotyczy pliku, w którego miejsce wchodzi inny o tej samej nazwie. Przy każdym pytaniu „Pliki już istnieją” możesz wybrać inaczej. Gdy na dysku jest mało miejsca, okno samo zaproponuje usuwanie od razu."));
        replaced.SelectionChanged += (_, _) =>
        {
            Cfg.KeepReplaced = replaced.SelectedIndex != 1;
            ScheduleSave();
        };
        page.Children.Add(Row(L.T("Zastąpione pliki"), replaced));
        var editors = Editors.Installed;
        var systemDefault = Editors.SystemDefault;
        var editorNames = new List<string> { systemDefault == null ? L.T("Domyślny systemu") : L.T($"Domyślny systemu ({systemDefault.Name})") };
        editorNames.AddRange(editors.Select(e => e.Name));
        var defaultEditor = Steady.Choice(new ComboBox { ItemsSource = editorNames, MinWidth = 220 });
        defaultEditor.SelectedIndex = Math.Max(0, editors.FindIndex(e => e.Id == Cfg.DefaultEditor) + 1);
        defaultEditor.SelectionChanged += (_, _) =>
        {
            int i = defaultEditor.SelectedIndex;
            Cfg.DefaultEditor = i <= 0 ? null : editors[i - 1].Id;
            ScheduleSave();
        };
        page.Children.Add(Row(L.T("Edytor tekstu"), defaultEditor));
        // Stała wysokość: usunięte przypisanie nie przesuwa tego, co pod listą.
        var assignments = Pieces.Rows(200);
        var none = Pieces.Empty(L.T("Brak przypisań. Prawy klik na pliku → „Edytuj w” → „Zawsze edytuj pliki … w…”."));
        none.TextWrapping = TextWrapping.Wrap;
        var assigned = new Variants(assignments, none);
        void FillAssignments()
        {
            assigned.Show(Cfg.Editors.Count == 0 ? none : assignments);
            assignments.Items.Clear(); // układ: lista ma stałą wysokość i przewija się w środku
            foreach (var (key, id) in Cfg.Editors.OrderBy(p => p.Key, StringComparer.Ordinal).ToList())
            {
                var name = Editors.ById(id)?.Name ?? L.T($"{id} (nie zainstalowany)");
                var line = new DockPanel();
                var remove = Look.Button(L.T("Usuń"), async () =>
                {
                    if (!await Dialogs.Confirm(w, L.T("Edytory"), L.T($"Usunąć przypisanie „{key} → {name}”? Pliki tego typu będzie otwierać edytor domyślny."), L.T("Usuń"), L.T("Anuluj"))) return;
                    Cfg.Editors.Remove(key);
                    ScheduleSave();
                    FillAssignments();
                });
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                var text = Pieces.Line($"{key}  →  {name}", 13);
                text.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(text);
                assignments.Items.Add(line);
            }
        }
        FillAssignments();
        page.Children.Add(Look.Text(L.T("Typy plików z własnym edytorem"), 13));
        page.Children.Add(assigned);

        // --- Okna i menu ---
        page = Page(L.T("Okna i menu"));
        void Opens(string text, string help, Action click)
        {
            var b = Look.Button(text, click);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            var note = Look.Text(help, 12, muted: true);
            note.TextWrapping = TextWrapping.Wrap;
            page.Children.Add(new StackPanel { Spacing = 4, Children = { b, note } });
        }
        Opens(L.T("Okna otwierania i zapisu…"), L.T("„Prześlij plik” w przeglądarce i podobne okna innych programów mogą otwierać się w Explorer3000."), ShowFileDialogSettings);
        Opens(L.T("Okno postępu kopiowania…"), L.T("Kiedy się pokazuje i czy zamyka się samo."), async () =>
        {
            if (await new TransferProgressSettingsWindow(Cfg).ShowDialog<bool>(w)) ScheduleSave();
        });
        Opens(L.T("Własne akcje menu…"), L.T("Twoje polecenia w menu prawego przycisku, na przykład zmniejszenie zdjęć."), EditCustomActions);

        // --- Kilka komputerów ---
        page = Page(L.T("Kilka komputerów"));
        Opens(L.T("Wspólne ustawienia…"), L.T("Hosty, ulubione, motywy, skróty i wyszukiwania takie same na kilku komputerach: przez zaszyfrowany plik w folderze, który sam wybierzesz."),
            () => _ = new SharedSettingsWindow().ShowDialog<bool>(w));

        // Wszystkie kategorie stoją w jednym miejscu tak wysokim, jak najdłuższa z nich: okno się nie zmienia.
        var shown = new Variants([.. pages.Select(p => p.Body)]);
        var list = new ListBox { ItemsSource = pages.Select(p => p.Title).ToList(), ItemTemplate = Pieces.ShortText, Width = 220, Height = 300, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent };
        list.SelectionChanged += (_, _) => shown.Show(pages[Math.Max(0, list.SelectedIndex)].Body);
        list.SelectedIndex = 0;
        var side = new Border { Child = list, BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(0, 0, 12, 0) };
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(shown, 1);
        columns.Children.Add(side);
        columns.Children.Add(shown);
        w.Body.Children.Add(columns);

        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        w.Show(this);
    }

    /// <summary>„Natywny Wayland (próba)”: tylko w sesji Waylanda, z informacją, którędy okno działa teraz.</summary>
    void AddNativeWayland(DialogWindow w, Panel page)
    {
        if (!Xlib.IsWaylandSession && !Cfg.NativeWayland) return;
        var now = TryGetPlatformHandle()?.HandleDescriptor == "XID" ? L.T("Teraz okno działa przez X11 (XWayland).") : L.T("Teraz okno działa przez natywny Wayland.");
        var wayland = Option(page, L.T("Natywny Wayland (próba)"), Cfg.NativeWayland,
            L.T("Okno rysowane bezpośrednio przez Waylanda, ostrzejsze przy skalowaniu ekranu. To próba: gdy program się tak nie uruchomi, sam wraca do X11 i wyłącza tę opcję. Poza KDE okno może po Super+E nie wyjść samo na wierzch, a czytniki ekranu go nie widzą. Jednorazowy start przez X11: explorer3000 --x11.") + "\n" + now);
        wayland.Click += async (_, _) =>
        {
            Cfg.NativeWayland = wayland.IsChecked == true;
            ConfigService.Save(Cfg);
            if (await Dialogs.Confirm(w, "Explorer3000", L.T("Zmiana zadziała po ponownym uruchomieniu programu. Uruchomić ponownie teraz?"), L.T("Uruchom ponownie"), L.T("Później")))
                RestartApplication();
        };
    }

    /// <summary>Tło okna: z motywu, własny obrazek albo żadne, do tego układ i przyciemnienie. Działa od razu, jak reszta tego okna.</summary>
    void AddBackground(DialogWindow w, Panel page)
    {
        var source = new ComboBox { Width = 220, ItemTemplate = Pieces.ShortText };
        var sources = new List<string>();
        var percent = Steady.Room(Look.Text("", 13), "100%");
        percent.VerticalAlignment = VerticalAlignment.Center;
        var dim = new Slider { Minimum = 0, Maximum = BackgroundPicture.MaxDim, Width = 220, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(dim, L.T("Przyciemnienie"));
        var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        dimRow.Children.Add(dim);
        dimRow.Children.Add(percent);
        var dimLine = Row(L.T("Przyciemnienie"), dimRow);
        var layout = Steady.Choice(new ComboBox { ItemsSource = new[] { L.T("Jeden na całe okno"), L.T("Powtarzany w kafelkach") }, SelectedIndex = Cfg.BackgroundTiled ? 1 : 0, MinWidth = 220 });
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
            Pieces.Enable(layoutLine, own, L.T("Układ można wybrać tylko dla własnego obrazka."));
            Pieces.Enable(dimLine, own || App.Background.HasPicture, L.T("Bez obrazka w tle nie ma czego przyciemniać."));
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
        page.Children.Add(Row(L.T("Obrazek w tle okna"), line));
        page.Children.Add(layoutLine);
        page.Children.Add(dimLine);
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
    static CheckBox Option(Panel page, string text, bool isChecked, string help)
    {
        var box = new CheckBox { Content = text, IsChecked = isChecked };
        var h = Look.Text(help, 12, muted: true);
        h.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        h.Margin = new Thickness(28, 0, 0, 0);
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(h);
        page.Children.Add(panel);
        return box;
    }
}
