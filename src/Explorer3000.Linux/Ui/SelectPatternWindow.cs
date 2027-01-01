using Avalonia.Automation;
using Avalonia.Controls;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>„Zaznacz po wzorcu”: wzorzec z liczbą pasujących na żywo. Wynik w <see cref="Result"/>.</summary>
sealed class SelectPatternWindow : DialogWindow
{
    public sealed record Choice(Func<FileItem, bool> Matches, bool Keep, bool Unselect);

    /// <summary>Null = anulowane.</summary>
    public Choice? Result { get; private set; }

    /// <summary>Ostatni wzorzec w tej sesji programu: proponowany, gdy nic nie jest zaznaczone.</summary>
    static string _last = "";

    readonly TextBox _pattern;
    readonly CheckBox _folders = new() { Content = L.T("Także foldery") };
    readonly CheckBox _keep = new() { Content = L.T("Zachowaj obecne zaznaczenie") };
    readonly TextBlock _count = Steady.Line(Look.Text("", muted: true));
    readonly Button _select, _unselect;
    readonly FilePane _pane;

    public SelectPatternWindow(FilePane pane, string suggested, bool select) : base(select ? L.T("Zaznacz po wzorcu") : L.T("Odznacz po wzorcu"), 460)
    {
        _pane = pane;
        _keep.IsChecked = App.Config.TotalCommanderKeys; // tam Num + dokłada do zaznaczenia
        _pattern = new TextBox { Text = suggested == "*" && _last.Length > 0 ? _last : suggested };
        AutomationProperties.SetName(_pattern, L.T("Wzorzec"));
        var hint = Look.Text(L.T("Gwiazdka zastępuje dowolny tekst, znak zapytania jeden znak. Kilka wzorców rozdziel średnikiem, a po znaku | wpisz wyjątki, np. *.jpg;*.png|*kopia*. Tekst bez gwiazdki szuka fragmentu nazwy."), 12, muted: true);
        hint.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        Body.Children.Add(_pattern);
        Body.Children.Add(hint);
        Body.Children.Add(_folders);
        Body.Children.Add(_keep);
        Body.Children.Add(_count);
        AddButton(L.T("Anuluj"), () => Close(false));
        // Enter robi to, po co okno otwarto; drugie działanie jest obok.
        _unselect = AddButton(L.T("Odznacz"), () => Finish(unselect: true), primary: !select);
        _select = AddButton(L.T("Zaznacz"), () => Finish(unselect: false), primary: select);
        _pattern.TextChanged += (_, _) => Update();
        _folders.IsCheckedChanged += (_, _) => Update();
        // „*.jpg”: zaznaczone samo „jpg”, żeby od razu wpisać inne rozszerzenie. Przed otwarciem, bo później trafiałoby w to, co już wpisano.
        var text = _pattern.Text ?? "";
        _pattern.SelectionStart = text.StartsWith("*.", StringComparison.Ordinal) && !text.Contains(';') ? 2 : 0;
        _pattern.SelectionEnd = text.Length;
        Opened += (_, _) => _pattern.Focus();
        Update();
    }

    Func<FileItem, bool>? Matcher()
    {
        if (NamePattern.Parse(_pattern.Text) is not { } pattern) return null;
        bool folders = _folders.IsChecked == true;
        return i => (folders || !i.IsDirectory) && pattern.Matches(i.Name);
    }

    void Update()
    {
        var match = Matcher();
        int count = match == null ? 0 : _pane.ShownItems.Count(match);
        _count.Text = match == null ? L.T("Wpisz wzorzec, żeby zobaczyć, ile elementów pasuje") : count == 0 ? L.T("Nic w tym folderze nie pasuje do wzorca") : L.T($"Pasuje: {Fmt.Count(count)}");
        _select.IsEnabled = _unselect.IsEnabled = count > 0;
    }

    void Finish(bool unselect)
    {
        if (Matcher() is not { } match) return;
        _last = (_pattern.Text ?? "").Trim();
        Result = new Choice(match, _keep.IsChecked == true, unselect);
        Close(true);
    }
}
