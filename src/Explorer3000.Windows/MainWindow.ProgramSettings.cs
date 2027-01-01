using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000;

/// <summary>
/// ⚙ → „Ustawienia programu…”: motyw kolorów, język, integracja z Windows (domyślny eksplorator, praca w tle, pasek folderów)
/// i okna ustawień postępu kopiowania oraz menu kontekstowego - w jednym oknie zamiast długiego menu. Kategorie są po lewej
/// jak w Pomocy. Zmiany działają od razu, „Zamknij” tylko zamyka okno.
/// </summary>
public partial class MainWindow
{
    ProgramSettingsDialog? _programSettings;

    void ShowProgramSettings()
    {
        if (_programSettings is { IsLoaded: true })
        {
            _programSettings.Activate();
            return;
        }
        _programSettings = new ProgramSettingsDialog(this) { Owner = this };
        _programSettings.Closed += (_, _) => _programSettings = null;
        _programSettings.Show();
    }

    /// <summary>Włączenie pyta (co się zmieni i jak wrócić); wyłączenie bez pytania. Zwraca stan po zmianie.</summary>
    bool AskToggleDefaultExplorer(Window owner)
    {
        if (!DefaultExplorer.IsEnabled)
        {
            var msg = L.T("Foldery otwierane z pulpitu i innych programów oraz Win+E będą otwierać się w Explorer3000.\n\nOkna „Otwórz / Zapisz jako”, pulpit i pasek zadań zostają windowsowe.\n\nWyłączysz to tutaj albo skrótem „Przywróć Eksplorator Windows” w menu Start (działa nawet, gdy Explorer3000 się nie uruchamia).\n\nWłączyć?");
            if (!Pieces.Confirm(owner, L.T("Domyślny eksplorator"), msg, L.T("Włącz"), L.T("Anuluj")))
                return false;
        }
        SetDefaultExplorer(!DefaultExplorer.IsEnabled);
        return DefaultExplorer.IsEnabled;
    }

    sealed class ProgramSettingsDialog : DialogBase
    {
        readonly MainWindow _main;

        public ProgramSettingsDialog(MainWindow main) : base(L.T("Ustawienia programu"), 860)
        {
            _main = main;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            var pages = new List<(string Title, StackPanel Body)>();
            StackPanel Page(string title)
            {
                var page = new StackPanel { Margin = new Thickness(20, 0, 0, 0) };
                pages.Add((title, page));
                return page;
            }

            // --- Wygląd ---
            var body = Page(L.T("Wygląd"));
            var theme = Steady.Choice(new ComboBox { MinWidth = 220 });
            var themes = new[] { ("System", L.T("Jak w systemie")), ("Light", L.T("Jasny")), ("Dark", L.T("Ciemny")) };
            foreach (var (_, label) in themes) theme.Items.Add(label);
            theme.SelectedIndex = Math.Max(0, Array.FindIndex(themes, t => t.Item1 == Cfg.ThemeMode));
            theme.SelectionChanged += (_, _) =>
            {
                var mode = themes[Math.Max(0, theme.SelectedIndex)].Item1;
                if (mode == Cfg.ThemeMode) return;
                Cfg.ThemeMode = mode;
                ThemeService.Apply(mode);
                _main.RebuildTabs();
                _main.ScheduleSave();
            };
            body.Children.Add(Row(L.T("Tryb"), theme));

            var colors = new ComboBox { Width = 220, ItemTemplate = Pieces.ShortText() };
            var export = Action(L.T("Eksportuj…"), L.T("Zapisuje motyw do pliku, żeby przenieść go na inny komputer albo komuś wysłać"),
                () => ColorThemeDialog.Export(this, ThemeColors.Find(Cfg, Cfg.ColorTheme) ?? BuiltInThemes.All[0], ThemeService.Background));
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
            void UpdateExport() => Pieces.Enable(export, Cfg.ColorTheme.Length > 0 || ThemeService.Background.IsOwn,
                L.T("Motyw domyślny nie ma własnych kolorów. Wybierz inny motyw albo ustaw obrazek w tle."));
            UpdateExport();
            Look.Changed += UpdateExport;
            Closed += (_, _) => Look.Changed -= UpdateExport;
            colors.SelectionChanged += (_, _) =>
            {
                if (filling || colors.SelectedIndex < 0) return;
                var chosen = ThemeColors.All(Cfg)[colors.SelectedIndex];
                if (chosen.Id == Cfg.ColorTheme) return;
                Cfg.ColorTheme = chosen.Id;
                WindowBackground.ThemeChosen(Cfg, chosen);
                ThemeService.Apply(Cfg);
                _main.ScheduleSave();
            };
            var change = Action(L.T("Zmień kolory…"), null, () =>
            {
                if (new ColorThemeDialog(Cfg) { Owner = this }.ShowDialog() != true) return;
                FillColors();
                _main.ScheduleSave();
            });
            change.Margin = new Thickness(8, 0, 0, 0);
            var colorRow = new StackPanel { Orientation = Orientation.Horizontal };
            colorRow.Children.Add(colors);
            colorRow.Children.Add(change);
            body.Children.Add(Row(L.T("Motyw kolorów"), colorRow));
            var import = Action(L.T("Importuj…"), L.T("Dodaje motyw z pliku. Obecne motywy zostają."), () =>
            {
                if (ColorThemeDialog.Import(this) is not { } theme) return;
                var draft = new ThemeDraft(Cfg);
                draft.Import(theme);
                if (!ColorThemeDialog.Save(this, draft, Cfg)) return;
                FillColors();
                ThemeService.Apply(Cfg);
                _main.ScheduleSave();
            });
            import.Margin = export.Margin = new Thickness(0, 0, 8, 0);
            var fileRow = new StackPanel { Orientation = Orientation.Horizontal };
            fileRow.Children.Add(import);
            fileRow.Children.Add(export);
            body.Children.Add(Row(L.T("Motyw w pliku"), fileRow));
            AddBackground(body);

            var language = Steady.Choice(new ComboBox { MinWidth = 220 });
            var languages = LanguageChoices();
            foreach (var (_, label) in languages) language.Items.Add(label);
            language.SelectedIndex = Math.Max(0, Array.FindIndex(languages, l => l.Setting == Cfg.Language));
            language.SelectionChanged += (_, _) =>
            {
                var setting = languages[Math.Max(0, language.SelectedIndex)].Setting;
                if (setting != Cfg.Language) _main.SetLanguage(setting, ask: true);
            };
            body.Children.Add(Row("Język / Language", language)); // i18n: bez tłumaczenia

            // --- Integracja z Windows ---
            body = Page(L.T("Integracja z Windows"));
            var asDefault = Option(L.T("Ustaw jako domyślny eksplorator"), DefaultExplorer.IsEnabled,
                L.T("Foldery z pulpitu, innych programów i Win+E otwierają się w Explorer3000. Okna „Otwórz / Zapisz jako”, pulpit i pasek zadań zostają windowsowe."), body);
            asDefault.Click += (_, _) => asDefault.IsChecked = _main.AskToggleDefaultExplorer(this);
            var background = Option(L.T("Działaj w tle (start z Windows, Win+E)"), Cfg.RunInBackground,
                L.T("Zamknięcie okna chowa je do ikony przy zegarze. Explorer3000 startuje z Windows, więc Win+E i foldery otwierają się od razu."), body);
            background.Click += (_, _) =>
            {
                _main.SetRunInBackground(background.IsChecked == true);
                background.IsChecked = Cfg.RunInBackground;
            };
            var bar = Option(L.T("Pasek folderów przy oknach otwierania i zapisu"), Cfg.FileDialogBar,
                L.T("Gdy inny program (np. „Prześlij plik” w przeglądarce) otworzy okno wyboru pliku, obok pojawia się pasek z folderami otwartymi w Explorer3000 i przypiętymi. Działa, gdy Explorer3000 jest uruchomiony (także w tle)."), body);
            bar.Click += (_, _) => _main.SetFileDialogBar(bar.IsChecked == true);

            // --- Klawiatura ---
            body = Page(L.T("Klawiatura"));
            var tc = Option(L.T("Skróty w stylu Total Commandera"), Cfg.TotalCommanderKeys,
                L.T("F3 podgląd, F4 edycja, F5 kopiuj i F6 przenieś do drugiego panelu (ostatnio aktywnego), Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń. Odświeżanie wtedy Ctrl+R."), body);
            tc.Click += (_, _) =>
            {
                Cfg.TotalCommanderKeys = tc.IsChecked == true;
                _main.ScheduleSave();
                Keys.Reload();
            };
            // To samo da się przełączyć w oknie skrótów.
            void SyncCommander() => tc.IsChecked = Cfg.TotalCommanderKeys;
            Keys.Changed += SyncCommander;
            Closed += (_, _) => Keys.Changed -= SyncCommander;
            var shortcuts = Action(L.T("Skróty klawiszowe…"), null, () => ShortcutsDialog.ShowFor(this, _main.ScheduleSave));
            body.Children.Add(Row(L.T("Własne skróty"), shortcuts));

            // --- Pliki ---
            body = Page(L.T("Pliki"));
            var replaced = Steady.Choice(new ComboBox { MinWidth = 220 });
            replaced.Items.Add(L.T("Do kosza, da się je odzyskać"));
            replaced.Items.Add(L.T("Usuwaj od razu, oszczędza miejsce"));
            replaced.SelectedIndex = Cfg.KeepReplaced ? 0 : 1;
            replaced.SelectionChanged += (_, _) =>
            {
                Cfg.KeepReplaced = replaced.SelectedIndex != 1;
                _main.ScheduleSave();
            };
            body.Children.Add(Row(L.T("Zastąpione pliki"), replaced));
            body.Children.Add(Label(L.T("Dotyczy pliku, w którego miejsce wchodzi inny o tej samej nazwie. Przy każdym pytaniu „Pliki już istnieją” możesz wybrać inaczej. Gdy na dysku jest mało miejsca, okno samo zaproponuje usuwanie od razu."), secondary: true, size: 12));

            // --- Okna i menu ---
            body = Page(L.T("Okna i menu"));
            void Opens(string text, string help, System.Action click)
            {
                var b = Action(text, null, click);
                b.HorizontalAlignment = HorizontalAlignment.Left;
                body.Children.Add(b);
                var note = Label(help, secondary: true, size: 12);
                note.Margin = new Thickness(0, 0, 0, 14);
                body.Children.Add(note);
            }
            Opens(L.T("Okno postępu kopiowania…"), L.T("Kiedy się pokazuje i czy zamyka się samo."), () =>
            {
                if (new TransferProgressSettingsDialog(Cfg) { Owner = this }.ShowDialog() == true) _main.ScheduleSave();
            });
            Opens(L.T("Edytuj menu kontekstowe…"), L.T("Które polecenia są w menu prawego przycisku i w jakiej kolejności, także Twoje własne."), () => MenuActions.OpenMenuEditor(this));

            // --- Kilka komputerów ---
            body = Page(L.T("Kilka komputerów"));
            Opens(L.T("Wspólne ustawienia…"), L.T("Hosty, ulubione, motywy, skróty i wyszukiwania takie same na kilku komputerach: przez zaszyfrowany plik w folderze, który sam wybierzesz."),
                () => new SharedSettingsDialog { Owner = this }.ShowDialog());

            // Wszystkie kategorie stoją w jednym miejscu tak wysokim, jak najdłuższa z nich: okno się nie zmienia.
            var shown = new Variants([.. pages.Select(p => p.Body)]);
            var list = new ListBox { ItemsSource = pages.Select(p => p.Title).ToList(), ItemTemplate = Pieces.ShortText(), Width = 220, Height = 300, VerticalAlignment = VerticalAlignment.Top, Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
            System.Windows.Automation.AutomationProperties.SetName(list, L.T("Kategorie"));
            list.SelectionChanged += (_, _) => shown.Show(pages[Math.Max(0, list.SelectedIndex)].Body);
            list.SelectedIndex = 0;
            var side = new Border { Child = list, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(0, 0, 12, 0) };
            side.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(shown, 1);
            columns.Children.Add(side);
            columns.Children.Add(shown);
            var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            close.Click += (_, _) => Close();
            // Niski ekran (np. 768 punktów przy 150%): bez przewijania dół okna wychodził poza pulpit.
            SetBody(new ScrollViewer { Content = new StackPanel { Margin = new Thickness(20, 8, 20, 20), Children = { columns, close } }, MaxHeight = SystemParameters.WorkArea.Height - 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        /// <summary>Tło okna: z motywu, własny obrazek albo żadne, do tego układ i przyciemnienie. Działa od razu, jak reszta tego okna.</summary>
        void AddBackground(Panel body)
        {
            var layer = _main.BackgroundPictureLayer;
            var source = new ComboBox { Width = 260, ItemTemplate = Pieces.ShortText() };
            var sources = new List<string>();
            var percent = Steady.Room(Label("", size: 13), "100%");
            percent.VerticalAlignment = VerticalAlignment.Center;
            percent.Margin = new Thickness(8, 0, 0, 0);
            var dim = new Slider { Minimum = 0, Maximum = BackgroundPicture.MaxDim, Width = 220, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(dim, L.T("Przyciemnienie"));
            var dimRow = new StackPanel { Orientation = Orientation.Horizontal };
            dimRow.Children.Add(dim);
            dimRow.Children.Add(percent);
            var dimLine = Row(L.T("Przyciemnienie"), dimRow);
            var layout = Steady.Choice(new ComboBox { MinWidth = 220 });
            layout.Items.Add(new ComboBoxItem { Content = L.T("Jeden na całe okno") });
            layout.Items.Add(new ComboBoxItem { Content = L.T("Powtarzany w kafelkach") });
            layout.SelectedIndex = Cfg.BackgroundTiled ? 1 : 0;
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
                    Add("", ThemeService.UnreadablePicture == Cfg.BackgroundPicture ? L.T($"{file}: nie da się wczytać") : file);
                }
                Add(WindowBackground.Off, L.T("Bez obrazka"));
                source.ItemsSource = labels;
                source.SelectedIndex = sources.IndexOf(own ? "" : themed && Cfg.BackgroundSource != WindowBackground.Off ? WindowBackground.FromTheme : WindowBackground.Off);
                source.ToolTip = own ? Cfg.BackgroundPicture : null;
                Pieces.Enable(layoutLine, own, L.T("Układ można wybrać tylko dla własnego obrazka."));
                Pieces.Enable(dimLine, own || ThemeService.Background.HasPicture, L.T("Bez obrazka w tle nie ma czego przyciemniać."));
                dim.Value = own ? Cfg.BackgroundDim : ThemeService.Background.Dim;
                percent.Text = $"{(int)dim.Value}%"; // układ: miejsce na 100%
                filling = false;
            }
            source.SelectionChanged += (_, _) =>
            {
                if (filling || source.SelectedIndex < 0) return;
                Cfg.BackgroundSource = sources[source.SelectedIndex];
                ThemeService.Apply(Cfg);
                _main.ScheduleSave();
            };
            layout.SelectionChanged += (_, _) =>
            {
                Cfg.BackgroundTiled = layout.SelectedIndex == 1;
                ThemeService.UpdateBackground(Cfg);
                layer.Refresh();
                _main.ScheduleSave();
            };
            dim.ValueChanged += (_, e) =>
            {
                if (filling) return;
                int value = (int)Math.Round(e.NewValue);
                if (WindowBackground.UsesOwn(Cfg)) Cfg.BackgroundDim = value;
                else Cfg.ThemeBackgroundDim = value;
                ThemeService.UpdateBackground(Cfg);
                layer.Refresh();
                percent.Text = $"{value}%"; // układ: miejsce na 100%
                _main.ScheduleSave();
            };
            var choose = Action(L.T("Wybierz obrazek…"), null, () =>
            {
                var dialog = new OpenFileDialog
                {
                    Title = L.T("Obrazek w tle okna"),
                    Filter = L.T("Obrazki") + "|" + string.Join(";", BackgroundPicture.Extensions.Select(e => "*" + e)) + "|" + L.T("Wszystkie pliki") + "|*.*",
                };
                if (dialog.ShowDialog(this) != true) return;
                (Cfg.BackgroundPicture, Cfg.BackgroundSource) = (dialog.FileName, "");
                ThemeService.SetUnreadablePicture(Cfg, null);
                ThemeService.Apply(Cfg);
                layer.Reload(); // ten sam plik mógł się od ostatniego razu zmienić
                _main.ScheduleSave();
            });
            choose.Margin = new Thickness(8, 0, 0, 0);
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(source);
            line.Children.Add(choose);
            body.Children.Add(Row(L.T("Obrazek w tle okna"), line));
            body.Children.Add(layoutLine);
            body.Children.Add(dimLine);
            Look.Changed += Refresh; // inny motyw może mieć własne tło, a pliku może nie dać się wczytać
            Closed += (_, _) => Look.Changed -= Refresh;
            Refresh();
        }

        static FrameworkElement Row(string label, FrameworkElement control)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = Label(label, size: 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            control.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(control, 1);
            grid.Children.Add(l);
            grid.Children.Add(control);
            return grid;
        }

        static CheckBox Option(string text, bool isChecked, string help, Panel into)
        {
            var box = new CheckBox { Content = text, IsChecked = isChecked, Margin = new Thickness(0, 4, 0, 0) };
            into.Children.Add(box);
            var h = Label(help, secondary: true, size: 12);
            h.Margin = new Thickness(28, 0, 0, 6);
            into.Children.Add(h);
            return box;
        }

        static Button Action(string text, string? tip, System.Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(12, 5, 12, 5), ToolTip = tip };
            b.Click += (_, _) => click();
            return b;
        }
    }
}
