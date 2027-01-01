using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Paleta poleceń: pole i lista nad głównym oknem (nie osobne okno, więc działa tak samo na X11 i Waylandzie).
/// Co na niej jest i co robi wybór, ustala okno (<see cref="Open"/>).
/// </summary>
sealed class CommandPalette : Panel
{
    const double Above = 70, FullHeight = 486;

    readonly TextBox _query = new() { FontSize = 16, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center };
    readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), SelectionMode = SelectionMode.Single };
    readonly TextBlock _nothing = Look.Text(L.T("Nic nie pasuje. Wpisz część nazwy funkcji, folderu, hosta albo ulubionego pliku."), muted: true);
    List<PaletteSearch.Entry> _entries = new();
    IReadOnlyList<string> _recent = Array.Empty<string>();
    Action<PaletteItem>? _chosen;
    Action? _closed;
    int _pathQuery;

    public CommandPalette()
    {
        IsVisible = false;
        Background = Brushes.Transparent; // klik obok zamyka
        _query.PlaceholderText = L.T("Funkcja, folder, host, ulubiony plik… albo ścieżka od /");
        AutomationProperties.SetName(_query, L.T("Paleta poleceń"));
        AutomationProperties.SetName(_list, L.T("Wyniki palety"));
        _nothing.Margin = new Thickness(12, 10);
        _nothing.IsVisible = false;
        _list.ItemTemplate = new FuncDataTemplate<PaletteItem>((item, _) => item == null ? null : Row(item));
        var results = new Panel { Margin = new Thickness(0, 6, 0, 0), Children = { _list, _nothing } }; // napis w miejscu listy, nie nad nią
        DockPanel.SetDock(_query, Dock.Top);
        var body = new DockPanel { Children = { _query, results } };
        var frame = Look.Framed(body, new Thickness(10));
        frame.Background = Look.MenuBack;
        frame.Width = 640;
        frame.HorizontalAlignment = HorizontalAlignment.Center;
        frame.VerticalAlignment = VerticalAlignment.Top;
        frame.Margin = new Thickness(12, Above, 12, 12);
        // Wysokość zależy tylko od okna, nigdy od liczby wyników.
        SizeChanged += (_, e) => frame.Height = Math.Clamp(e.NewSize.Height - Above - 12, 120, FullHeight); // układ: ta sama wysokość dla każdej treści
        Children.Add(frame);

        _query.TextChanged += (_, _) => Search();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        PointerPressed += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, this)) return;
            Close(focusBack: true);
            e.Handled = true;
        };
        _list.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is PaletteItem item) Choose(item);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public bool IsOpen => IsVisible;

    /// <param name="items">Pozycje w kolejności dla pustego pytania.</param>
    /// <param name="recent">Klucze ostatnio użytych.</param>
    /// <param name="chosen">Wybór; paleta jest już wtedy zamknięta.</param>
    /// <param name="closed">Zamknięcie bez wyboru albo przed nim: oddanie klawiatury panelowi.</param>
    public void Open(IEnumerable<PaletteItem> items, IReadOnlyList<string> recent, Action<PaletteItem> chosen, Action closed)
    {
        _entries = items.Select(i => new PaletteSearch.Entry(i)).ToList();
        (_recent, _chosen, _closed) = (recent, chosen, closed);
        IsVisible = true;
        _query.Text = "";
        Search();
        Dispatcher.UIThread.Post(() => _query.Focus(), DispatcherPriority.Input);
    }

    public void Close(bool focusBack)
    {
        if (!IsVisible) return;
        IsVisible = false;
        _pathQuery++;
        _list.ItemsSource = null;
        _entries.Clear();
        if (focusBack) _closed?.Invoke();
    }

    void Choose(PaletteItem item)
    {
        if (item.Blocked.Length > 0) return; // powód stoi w wierszu, a paleta czeka na inny wybór
        Close(focusBack: true);
        _chosen?.Invoke(item);
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (Keys.Find(e)?.Id == Cmd.Palette)
        {
            Close(focusBack: true);
            e.Handled = true;
            return;
        }
        int count = _list.ItemCount;
        switch (e.Key)
        {
            case Key.Escape: Close(focusBack: true); break;
            case Key.Enter when _list.SelectedItem is PaletteItem item: Choose(item); break;
            case Key.Enter: break;
            // Tab dopełnia ścieżkę wybranym folderem, żeby pisać dalej.
            case Key.Tab when _list.SelectedItem is PaletteItem { Kind: PaletteKind.Path } path:
                _query.Text = path.Id.TrimEnd('/') + "/";
                _query.CaretIndex = _query.Text.Length;
                break;
            case Key.Tab: break; // fokus zostaje w polu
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
        _list.ScrollIntoView(index);
    }

    void Search()
    {
        if (!IsVisible) return;
        var text = (_query.Text ?? "").Trim();
        int query = ++_pathQuery;
        if (text.StartsWith('/') || text == "~" || text.StartsWith("~/"))
        {
            _ = SearchPathAsync(text, query);
            return;
        }
        Show(PaletteSearch.Find(_entries, text, _recent));
    }

    /// <summary>Ścieżka: foldery pasujące do ostatniej części. W tle, bo zawieszony udział sieciowy zatrzymałby okno.</summary>
    async Task SearchPathAsync(string typed, int query)
    {
        var found = await Task.Run(() => PathSuggestions.For(typed));
        if (query == _pathQuery && IsVisible)
            Show(found.Select(p => new PaletteItem(PaletteKind.Path, p, PathUtil.DisplayName(p), p)).ToList());
    }

    void Show(List<PaletteItem> items)
    {
        _list.ItemsSource = items;
        _nothing.IsVisible = items.Count == 0; // układ: napis leży w miejscu listy, w tym samym Panel
        if (items.Count > 0) Move(0);
    }

    static Control Row(PaletteItem item)
    {
        var icon = Look.Symbol(Symbol(item), 16, item.Kind == PaletteKind.Command || item.Blocked.Length > 0 ? Look.Muted : Look.AccentText);
        icon.Width = 24;
        icon.VerticalAlignment = VerticalAlignment.Center;
        bool blocked = item.Blocked.Length > 0;
        var title = Look.Text(item.Title, muted: blocked);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.TextWrapping = TextWrapping.NoWrap;
        title.MaxWidth = 340; // długa nazwa zostawia miejsce na ścieżkę albo powód
        var detail = Look.Text(blocked ? item.Blocked : item.Detail, 12, muted: true);
        detail.TextTrimming = blocked || item.Kind == PaletteKind.Command ? TextTrimming.CharacterEllipsis : TextTrimming.PathSegmentEllipsis;
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.VerticalAlignment = VerticalAlignment.Center;
        detail.Margin = new Thickness(10, 0, 0, 0);
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(title, Dock.Left);
        row.Children.Add(icon);
        if (item.Keys.Length > 0)
        {
            var keys = Look.Text(item.Keys, 12, muted: true);
            keys.VerticalAlignment = VerticalAlignment.Center;
            keys.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(keys, Dock.Right);
            row.Children.Add(keys);
        }
        row.Children.Add(title);
        row.Children.Add(detail);
        AutomationProperties.SetName(row, blocked ? L.T($"{item.Title} (niedostępne: {item.Blocked})") : item.Title);
        return row;
    }

    static char Symbol(PaletteItem item) => item.Kind switch
    {
        PaletteKind.Workspace => Look.Sym.Columns,
        PaletteKind.Folder or PaletteKind.Path => Look.Sym.Folder,
        PaletteKind.Host => item.Id.Length == 0 ? Look.Sym.Lock : Look.Sym.Server,
        PaletteKind.Favorite => Look.Sym.Star,
        PaletteKind.Job => Look.Sym.Sync,
        PaletteKind.CustomAction => Look.Sym.Play,
        _ => Look.Sym.ChevronRight,
    };
}
