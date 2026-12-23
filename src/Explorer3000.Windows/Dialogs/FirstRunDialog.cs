using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Witaj w Explorer3000”: podstawowe ustawienia w jednym miejscu. Samo okno niczego nie zmienia - wybór stosuje
/// MainWindow (<c>ApplyFirstRun</c>) tymi samymi metodami co menu ustawień. Przy pierwszym starcie zaznaczone
/// są wartości domyślne; otwarte później z ⚙ pokazuje stan bieżący.
/// </summary>
public sealed class FirstRunDialog : DialogBase
{
    static readonly (string Mode, string Label)[] Themes = { ("Dark", L.T("Ciemny")), ("Light", L.T("Jasny")), ("System", L.T("Jak w systemie")) };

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

    public FirstRunDialog(bool firstRun) : base(firstRun ? L.T("Witaj w Explorer3000") : L.T("Podstawowe ustawienia"), 640)
    {
        SizeToContent = SizeToContent.Height;
        var cfg = App.Config;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        if (firstRun)
        {
            var hello = Label(L.T("Witaj w Explorer3000"), size: 20);
            hello.FontWeight = FontWeights.SemiBold;
            body.Children.Add(hello);
        }
        var intro = Label(L.T("Wybierz podstawowe ustawienia. Wszystko zmienisz później w ⚙ Ustawienia (także to okno: „Kreator pierwszego uruchomienia…”)."), secondary: true, size: 13);
        intro.Margin = new Thickness(0, 4, 0, 4);
        body.Children.Add(intro);

        // Język na samej górze i w obu językach: ktoś, kto nie zna bieżącego, musi go znaleźć.
        body.Children.Add(Section("Język / Language")); // i18n: bez tłumaczenia
        _language = new ComboBox { Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (_, label) in _languages) _language.Items.Add(label);
        _language.SelectedIndex = Math.Max(0, Array.FindIndex(_languages, x => x.Setting == cfg.Language));
        body.Children.Add(_language);
        var langHelp = Label(L.T("Zmiana języka uruchamia program ponownie."), secondary: true, size: 12);
        langHelp.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(langHelp);

        body.Children.Add(Section(L.T("Wygląd")));
        var themes = new StackPanel { Orientation = Orientation.Horizontal };
        _themes = Themes.Select(t => new RadioButton
        {
            Content = t.Label,
            GroupName = "e3theme",
            IsChecked = cfg.ThemeMode == t.Mode,
            Margin = new Thickness(0, 0, 18, 0),
        }).ToArray();
        foreach (var r in _themes) themes.Children.Add(r);
        body.Children.Add(themes);

        body.Children.Add(Section(L.T("Integracja z Windows")));
        _defaultExplorer = Option(body, L.T("Ustaw Explorer3000 jako domyślny eksplorator (z Win+E)"),
            L.T("Foldery otwierane z pulpitu i innych programów oraz Win+E otwierają się w Explorer3000. Pulpit, pasek zadań i okna „Otwórz / Zapisz” zostają windowsowe. Wyłączysz to w ustawieniach albo skrótem „Przywróć Eksplorator Windows” w menu Start."),
            DefaultExplorer.IsEnabled);
        _background = Option(body, L.T("Działaj w tle (start z Windows, ikona przy zegarze)"),
            L.T("Zamknięcie okna chowa je do ikony przy zegarze, więc Win+E i foldery otwierają się od razu."),
            cfg.RunInBackground);
        _fileDialogBar = Option(body, L.T("Pasek z folderami przy systemowych oknach otwierania i zapisu"),
            L.T("Gdy inny program otworzy okno wyboru pliku, obok pojawia się pasek z folderami otwartymi w Explorer3000 i przypiętymi."),
            cfg.FileDialogBar);

        body.Children.Add(Section(L.T("Kopiowanie")));
        _transferAutoClose = Option(body, L.T("Zamykaj okno postępu kopiowania automatycznie po zakończeniu"),
            L.T("Bez tego okno zostaje z podsumowaniem i przyciskiem „Zamknij”. Przy błędach zostaje zawsze. Kiedy okno się pokazuje (rozmiar, liczba plików, zawsze, nigdy): ⚙ → „Ustawienia programu…” → „Okno postępu kopiowania…”."),
            cfg.TransferAutoClose);

        body.Children.Add(Section(L.T("Aktualizacje")));
        _updates = Option(body, L.T("Sprawdzaj aktualizacje przy uruchomieniu"),
            L.T("Najwyżej raz na dobę, w GitHub Releases. Nic nie instaluje się bez Twojej zgody."),
            cfg.CheckUpdatesOnStartup);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var apply = new Button { Content = L.T("Zastosuj"), MinWidth = 100, IsDefault = true };
        apply.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        apply.Foreground = Look.OnAccent;
        apply.Click += (_, _) => DialogResult = true;
        var skip = new Button { Content = firstRun ? L.T("Pomiń") : L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(apply);
        buttons.Children.Add(skip);
        body.Children.Add(buttons);
        SetBody(body);
    }

    static TextBlock Section(string text)
    {
        var t = Label(text, size: 15);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 14, 0, 6);
        return t;
    }

    static CheckBox Option(Panel parent, string title, string help, bool isChecked)
    {
        var content = new StackPanel();
        content.Children.Add(Label(title));
        content.Children.Add(Label(help, secondary: true, size: 12));
        var box = new CheckBox { Content = content, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 8), VerticalContentAlignment = VerticalAlignment.Top };
        parent.Children.Add(box);
        return box;
    }
}
