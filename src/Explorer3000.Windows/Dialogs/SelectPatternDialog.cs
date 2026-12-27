using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>„Zaznacz po wzorcu”: wzorzec z liczbą pasujących na żywo. Wynik w <see cref="Result"/>.</summary>
public sealed class SelectPatternDialog : DialogBase
{
    public sealed record Choice(Func<FileItem, bool> Matches, bool Keep, bool Unselect);

    /// <summary>Null = anulowane.</summary>
    public Choice? Result { get; private set; }

    /// <summary>Ostatni wzorzec w tej sesji programu: proponowany, gdy nic nie jest zaznaczone.</summary>
    static string _last = "";

    readonly TextBox _pattern;
    readonly CheckBox _folders = new() { Content = L.T("Także foldery"), Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox _keep = new() { Content = L.T("Zachowaj obecne zaznaczenie") };
    readonly TextBlock _count = new() { Opacity = 0.7, Margin = new Thickness(0, 6, 0, 0) };
    readonly Button _select, _unselect;
    readonly FilePane _pane;

    public SelectPatternDialog(FilePane pane, string suggested, bool select) : base(select ? L.T("Zaznacz po wzorcu") : L.T("Odznacz po wzorcu"), 460)
    {
        _pane = pane;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        _keep.IsChecked = App.Config.TotalCommanderKeys; // tam Num + dokłada do zaznaczenia
        _pattern = new TextBox { Text = suggested == "*" && _last.Length > 0 ? _last : suggested };
        AutomationProperties.SetName(_pattern, L.T("Wzorzec"));
        var hint = new TextBlock
        {
            Text = L.T("Gwiazdka zastępuje dowolny tekst, znak zapytania jeden znak. Kilka wzorców rozdziel średnikiem, a po znaku | wpisz wyjątki, np. *.jpg;*.png|*kopia*. Tekst bez gwiazdki szuka fragmentu nazwy."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 0),
        };
        // Enter robi to, po co okno otwarto; drugie działanie jest obok.
        _unselect = Small(L.T("Odznacz"), !select, () => Finish(unselect: true));
        _select = Small(L.T("Zaznacz"), select, () => Finish(unselect: false));
        var cancel = Small(L.T("Anuluj"), false, Close);
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_unselect);
        buttons.Children.Add(_select);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        foreach (var child in new UIElement[] { _pattern, hint, _folders, _keep, _count, buttons }) body.Children.Add(child);
        SetBody(body);

        _pattern.TextChanged += (_, _) => Update();
        _folders.Checked += (_, _) => Update();
        _folders.Unchecked += (_, _) => Update();
        Loaded += (_, _) =>
        {
            // „*.jpg”: zaznaczone samo „jpg”, żeby od razu wpisać inne rozszerzenie.
            _pattern.Focus();
            var text = _pattern.Text;
            int from = text.StartsWith("*.", StringComparison.Ordinal) && !text.Contains(';') ? 2 : 0;
            _pattern.Select(from, text.Length - from);
        };
        Update();
    }

    static Button Small(string text, bool primary, Action click)
    {
        var button = new Button { Content = text, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsDefault = primary, Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary };
        button.Click += (_, _) => click();
        return button;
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
        _count.Text = match == null ? L.T("Wpisz wzorzec") : L.T($"Pasuje: {Fmt.Count(count)}");
        _select.IsEnabled = _unselect.IsEnabled = count > 0;
    }

    void Finish(bool unselect)
    {
        if (Matcher() is not { } match) return;
        _last = _pattern.Text.Trim();
        Result = new Choice(match, _keep.IsChecked == true, unselect);
        Close();
    }
}
