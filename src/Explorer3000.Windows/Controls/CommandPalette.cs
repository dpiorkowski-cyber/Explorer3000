using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Services;
using Wpf.Ui.Controls;
using Brushes = System.Windows.Media.Brushes;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Controls;

/// <summary>
/// Paleta poleceń: pole i lista nad głównym oknem (nie osobne okno). Co na niej jest i co robi wybór, ustala okno
/// (<see cref="Open"/>). To samo co w wersji dla Linuksa.
/// </summary>
sealed class CommandPalette : Grid
{
    const double Above = 70, FullHeight = 506;

    readonly TextBox _query = new() { FontSize = 16, Padding = new Thickness(10, 8, 10, 8), VerticalContentAlignment = VerticalAlignment.Center };
    readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    readonly TextBlock _nothing = new() { Text = L.T("Nic nie pasuje. Wpisz część nazwy funkcji, folderu, hosta albo ulubionego pliku."), Opacity = 0.7, Margin = new Thickness(12, 10, 12, 10), Visibility = Visibility.Collapsed };
    readonly Border _frame;
    List<PaletteSearch.Entry> _entries = new();
    IReadOnlyList<string> _recent = Array.Empty<string>();
    Action<PaletteItem>? _chosen;
    Action? _closed;
    int _pathQuery;

    public CommandPalette()
    {
        Visibility = Visibility.Collapsed;
        Background = Brushes.Transparent; // klik obok zamyka
        AutomationProperties.SetName(_query, L.T("Paleta poleceń"));
        AutomationProperties.SetName(_list, L.T("Wyniki palety"));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);

        var hint = new TextBlock { Text = L.T("Funkcja, folder, host, ulubiony plik… albo ścieżka"), FontSize = 11, Opacity = 0.6, Margin = new Thickness(4, 0, 0, 4) };
        var results = new Grid { Margin = new Thickness(0, 6, 0, 0) }; // napis w miejscu listy, nie nad nią
        results.Children.Add(_list);
        results.Children.Add(_nothing);
        var body = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(_query, Dock.Top);
        body.Children.Add(hint);
        body.Children.Add(_query);
        body.Children.Add(results);
        _frame = new Border
        {
            Child = body,
            Width = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, Above, 12, 12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.4 },
        };
        _frame.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        _frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _frame.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        Children.Add(_frame);
        // Wysokość zależy tylko od okna, nigdy od liczby wyników.
        SizeChanged += (_, e) => _frame.Height = Math.Clamp(e.NewSize.Height - Above - 12, 120, FullHeight); // układ: ta sama wysokość dla każdej treści

        _query.TextChanged += (_, _) => Search();
        PreviewKeyDown += OnKey;
        MouseDown += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, this)) return;
            Close(focusBack: true);
            e.Handled = true;
        };
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (Visuals.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { Tag: PaletteItem item }) Choose(item);
        };
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <param name="items">Pozycje w kolejności dla pustego pytania.</param>
    /// <param name="recent">Klucze ostatnio użytych.</param>
    /// <param name="chosen">Wybór; paleta jest już wtedy zamknięta.</param>
    /// <param name="closed">Zamknięcie bez wyboru albo przed nim: oddanie klawiatury panelowi.</param>
    public void Open(IEnumerable<PaletteItem> items, IReadOnlyList<string> recent, Action<PaletteItem> chosen, Action closed)
    {
        _entries = items.Select(i => new PaletteSearch.Entry(i)).ToList();
        (_recent, _chosen, _closed) = (recent, chosen, closed);
        Visibility = Visibility.Visible;
        _query.Text = "";
        Search();
        Dispatcher.BeginInvoke(() => { _query.Focus(); Keyboard.Focus(_query); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    public void Close(bool focusBack)
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        _pathQuery++;
        _list.Items.Clear();
        _entries.Clear();
        if (focusBack) _closed?.Invoke();
    }

    void Choose(PaletteItem item)
    {
        if (item.Blocked.Length > 0) return; // powód stoi w wierszu, a paleta czeka na inny wybór
        Close(focusBack: true);
        _chosen?.Invoke(item);
    }

    PaletteItem? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as PaletteItem;

    void OnKey(object sender, KeyEventArgs e)
    {
        if (Keys.Find(e)?.Id == Cmd.Palette)
        {
            Close(focusBack: true);
            e.Handled = true;
            return;
        }
        int count = _list.Items.Count;
        switch (e.Key)
        {
            case Key.Escape: Close(focusBack: true); break;
            case Key.Enter:
                if (Selected is { } chosen) Choose(chosen);
                break;
            // Tab dopełnia ścieżkę wybranym folderem, żeby pisać dalej; w każdym razie klawiatura zostaje w polu.
            case Key.Tab:
                if (Selected is { Kind: PaletteKind.Path } path)
                {
                    _query.Text = path.Id.TrimEnd('\\') + "\\";
                    _query.CaretIndex = _query.Text.Length;
                }
                break;
            case Key.Down when count > 0: Move(_list.SelectedIndex + 1 < count ? _list.SelectedIndex + 1 : 0); break;
            case Key.Up when count > 0: Move(_list.SelectedIndex > 0 ? _list.SelectedIndex - 1 : count - 1); break;
            case Key.PageDown when count > 0: Move(Math.Min(count - 1, _list.SelectedIndex + 8)); break;
            case Key.PageUp when count > 0: Move(Math.Max(0, _list.SelectedIndex - 8)); break;
            default: return;
        }
        e.Handled = true;
    }

    void Move(int index)
    {
        _list.SelectedIndex = index;
        _list.ScrollIntoView(_list.Items[index]);
    }

    void Search()
    {
        if (!IsOpen) return;
        var text = _query.Text.Trim();
        int query = ++_pathQuery;
        if (LooksLikePath(text))
        {
            _ = SearchPathAsync(text, query);
            return;
        }
        Show(PaletteSearch.Find(_entries, text, _recent));
    }

    static bool LooksLikePath(string text) =>
        text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':' || text.StartsWith(@"\\", StringComparison.Ordinal) || text == "~" || text.StartsWith("~\\", StringComparison.Ordinal) || text.StartsWith("~/", StringComparison.Ordinal);

    /// <summary>Ścieżka: foldery pasujące do ostatniej części. W tle, bo zawieszony udział sieciowy zatrzymałby okno.</summary>
    async Task SearchPathAsync(string typed, int query)
    {
        var found = await Task.Run(() => PathSuggestions.For(typed));
        if (query == _pathQuery && IsOpen)
            Show(found.Select(p => new PaletteItem(PaletteKind.Path, p, PathUtil.DisplayName(p), p)).ToList());
    }

    void Show(List<PaletteItem> items)
    {
        _list.Items.Clear();
        foreach (var item in items) _list.Items.Add(Row(item));
        _nothing.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed; // układ: napis leży w miejscu listy, w tej samej siatce
        if (items.Count > 0) Move(0);
    }

    static ListBoxItem Row(PaletteItem item)
    {
        bool blocked = item.Blocked.Length > 0;
        var icon = new SymbolIcon { Symbol = Symbol(item), FontSize = 16, Width = 24, VerticalAlignment = VerticalAlignment.Center, Foreground = item.Kind == PaletteKind.Command || blocked ? Look.Muted : Look.AccentText };
        var title = new TextBlock { Text = item.Title, Opacity = blocked ? 0.6 : 1, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340 };
        var detail = new TextBlock { Text = blocked ? item.Blocked : item.Detail, FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0) };
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        if (item.Keys.Length > 0)
        {
            var keys = new TextBlock { Text = item.Keys, FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(keys, Dock.Right);
            row.Children.Add(keys);
        }
        DockPanel.SetDock(title, Dock.Left);
        row.Children.Add(title);
        row.Children.Add(detail);
        var listItem = new ListBoxItem { Content = row, Tag = item, Padding = new Thickness(8, 5, 8, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(listItem, blocked ? L.T($"{item.Title} (niedostępne: {item.Blocked})") : item.Title);
        if (blocked) listItem.ToolTip = item.Blocked;
        return listItem;
    }

    static SymbolRegular Symbol(PaletteItem item) => item.Kind switch
    {
        PaletteKind.Workspace => SymbolRegular.ColumnTriple24,
        PaletteKind.Folder or PaletteKind.Path => SymbolRegular.Folder24,
        PaletteKind.Host => item.Id.Length == 0 ? SymbolRegular.LockClosed24 : SymbolRegular.Server24,
        PaletteKind.Favorite => SymbolRegular.Star24,
        PaletteKind.Job => SymbolRegular.ArrowSync24,
        PaletteKind.CustomAction => SymbolRegular.Play24,
        _ => SymbolRegular.ChevronRight24,
    };
}
