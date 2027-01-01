using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Witaj w Explorer3000”: podstawowe ustawienia w jednym miejscu. Samo okno niczego nie zmienia - wybór stosuje
/// MainWindow (<c>ApplyFirstRun</c>) tymi samymi metodami co menu ustawień. Przy pierwszym starcie zaznaczone
/// są wartości domyślne; otwarte później z ⚙ pokazuje stan bieżący.
/// Każda opcja ma jedno zdanie, a dłuższe wyjaśnienie jest pod „?”, więc całość widać bez przewijania. Linux: <c>FirstRunWindow</c>.
/// </summary>
public sealed class FirstRunDialog : DialogBase
{
    static readonly (string Mode, string Label)[] Themes = { ("Dark", L.T("Ciemne")), ("Light", L.T("Jasne")), ("System", L.T("Jak w systemie")) };

    readonly RadioButton[] _themes;
    readonly ComboBox _language;
    readonly (string Setting, string Label)[] _languages = MainWindow.LanguageChoices();
    readonly CheckBox _updates;
    readonly CheckBox _defaultExplorer;
    readonly CheckBox _background;
    readonly CheckBox _fileDialogBar;
    readonly CheckBox _transferAutoClose;

    public string ThemeMode => Themes[Math.Max(0, Array.FindIndex(_themes, r => r.IsChecked == true))].Mode;
    public new string Language => _languages[Math.Max(0, _language.SelectedIndex)].Setting;
    public bool CheckUpdates => _updates.IsChecked == true;
    public bool DefaultExplorerOn => _defaultExplorer.IsChecked == true;
    public bool RunInBackground => _background.IsChecked == true;
    public bool FileDialogBar => _fileDialogBar.IsChecked == true;
    public bool TransferAutoClose => _transferAutoClose.IsChecked == true;

    public FirstRunDialog(bool firstRun) : base(firstRun ? L.T("Witaj w Explorer3000") : L.T("Podstawowe ustawienia"), 960)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var cfg = App.Config;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        if (firstRun)
        {
            var welcome = Pieces.Text(L.T("Witaj w Explorer3000"), 20, bold: true);
            welcome.Margin = new Thickness(0, 0, 0, 4);
            body.Children.Add(welcome);
        }
        body.Children.Add(Label(L.T("Wszystko zmienisz później w ustawieniach (⚙)."), secondary: true, size: 13));
        StackPanel left = new(), right = new();
        var columns = new Grid { Margin = new Thickness(0, 14, 0, 4) };
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new GridLength(32), new GridLength(1, GridUnitType.Star) }) columns.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Grid.SetColumn(right, 2);
        columns.Children.Add(left);
        columns.Children.Add(right);
        body.Children.Add(columns);

        left.Children.Add(Pieces.Text(L.T("Wygląd"), 15, bold: true));
        // Język na samej górze i w obu językach: ktoś, kto nie zna bieżącego, musi go znaleźć.
        _language = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (_, label) in _languages) _language.Items.Add(label);
        _language.SelectedIndex = Math.Max(0, Array.FindIndex(_languages, x => x.Setting == cfg.Language));
        left.Children.Add(Pieces.FormRow("Język\nLanguage", 90, _language, new HelpMark("Język / Language", L.T("Zmiana języka uruchamia program ponownie.")))); // i18n: bez tłumaczenia
        var themes = new StackPanel { Orientation = Orientation.Horizontal };
        _themes = Themes.Select(t => new RadioButton { Content = t.Label, GroupName = "e3theme", IsChecked = cfg.ThemeMode == t.Mode, MinWidth = 0, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) }).ToArray();
        foreach (var r in _themes) themes.Children.Add(r);
        left.Children.Add(Pieces.FormRow(L.T("Kolory"), 90, themes));

        var section = Pieces.Text(L.T("Kopiowanie i aktualizacje"), 15, bold: true);
        section.Margin = new Thickness(0, 20, 0, 0);
        left.Children.Add(section);
        _transferAutoClose = Option(left, L.T("Zamykaj okno kopiowania, gdy skończy"), L.T("Przy błędach zostanie otwarte."),
            L.T("Bez tego okno zostaje z podsumowaniem i przyciskiem „Zamknij”. Kiedy w ogóle się pokazuje (rozmiar, liczba plików, zawsze, nigdy), ustawisz w ⚙ → „Ustawienia programu…” → „Okno postępu kopiowania…”."),
            cfg.TransferAutoClose);
        _updates = Option(left, L.T("Sprawdzaj aktualizacje"), L.T("Raz dziennie. Nic nie instaluje się samo."),
            L.T("Program zagląda najwyżej raz na dobę na swoją stronę w serwisie GitHub. O nowej wersji mówi pasek u góry okna, a instaluje ją dopiero Twoje kliknięcie."),
            cfg.CheckUpdatesOnStartup);

        right.Children.Add(Pieces.Text(L.T("Zamiast programu z systemu"), 15, bold: true));
        _defaultExplorer = Option(right, L.T("Otwieraj foldery w Explorer3000"), L.T("Także z pulpitu, z innych programów i przez Win+E."),
            L.T("Pulpit, pasek zadań i okna „Otwórz / Zapisz” zostają windowsowe. Wyłączysz to w ustawieniach albo skrótem „Przywróć Eksplorator Windows” w menu Start."),
            DefaultExplorer.IsEnabled);
        _background = Option(right, L.T("Działaj w tle"), L.T("Foldery otwierają się od razu."),
            L.T("Program startuje razem z Windows, a zamknięcie okna chowa je do ikony przy zegarze."),
            cfg.RunInBackground);
        _fileDialogBar = Option(right, L.T("Pasek folderów przy innych oknach"), L.T("Obok okna „Otwórz / Zapisz” w innych programach."),
            L.T("Gdy inny program otworzy okno wyboru pliku, obok pojawia się pasek z folderami otwartymi w Explorer3000 i przypiętymi."),
            cfg.FileDialogBar);

        body.Children.Add(Buttons(Primary(firstRun ? L.T("Zaczynamy") : L.T("Zapisz"), () => DialogResult = true), Cancel(firstRun ? L.T("Pomiń") : null)));
        SetBody(body);
    }

    /// <summary>Pole wyboru, jedno zdanie i „?”. Klika się także zdanie.</summary>
    static CheckBox Option(Panel column, string title, string sentence, string more, bool isChecked)
    {
        var box = new CheckBox { Content = title, IsChecked = isChecked, MinHeight = 0 };
        var line = Pieces.Line(sentence, 13, muted: true);
        line.Margin = new Thickness(28, 0, 0, 0);
        line.Background = System.Windows.Media.Brushes.Transparent;
        line.MouseLeftButtonUp += (_, _) => box.IsChecked = box.IsChecked != true;
        var help = new HelpMark(title, more) { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(help, Dock.Right);
        column.Children.Add(new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { help, new StackPanel { Children = { box, line } } } });
        return box;
    }
}
