using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Widok kolumnowy (3.0, B4.1): po lewej foldery nadrzędne, w środku bieżący folder (zwykła lista, więc zaznaczenie,
/// menu, zmiana nazwy i przeciąganie działają jak zawsze), po prawej zawartość zaznaczonego folderu albo podgląd pliku.
/// Strzałka w lewo idzie do góry, w prawo wchodzi do folderu. Działa także na serwerach (SFTP, FTP).
/// </summary>
public sealed partial class FilePane
{
    const double ParentColumnWidth = 180, ChildColumnWidth = 250;

    StackPanel _parentColumns = null!;
    Border _childColumn = null!;
    PreviewPanel? _columnPreview;
    int _parentVersion, _childVersion;
    string? _childShown;
    CancellationTokenSource? _childCancel;
    (int Parents, bool Child) _columnLayout;
    bool _selectFirstAfterLoad;
    PointerPressedEventArgs? _sidePress;
    Point _sidePressPoint;
    FileItem? _sidePressItem;
    IBrush? _sideDropBrush;

    /// <summary>Widok włączony i pasuje do tego, co pokazuje panel (nie „Ten komputer”, kosz, archiwum ani wyniki szukania).</summary>
    bool ColumnViewActive => State.ColumnsView && !IsPlace && !IsArchive && !_resultsMode;

    public bool ColumnView => State.ColumnsView;

    public void ToggleColumnView()
    {
        State.ColumnsView = !State.ColumnsView;
        StateChanged?.Invoke();
        ApplyViewMode();
        UpdateColumns();
        if (ColumnViewActive) FocusList();
    }

    void BuildColumnView()
    {
        _parentColumns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false, Margin = new Thickness(4, 0, 0, 0) };
        _childColumn = new Border
        {
            Width = ChildColumnWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            BorderBrush = Look.Stroke,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Margin = new Thickness(0, 0, 4, 0),
            IsVisible = false,
        };
        SizeChanged += (_, e) =>
        {
            if (State.ColumnsView && Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1) UpdateColumnViewForWidth();
        };
        _grid.SelectionChanged += (_, _) =>
        {
            if (!_bulkSelection && _childColumn.IsVisible) ShowChildColumn();
        };
    }

    /// <summary>Ile kolumn mieści się po bokach przy tej szerokości.</summary>
    (int Parents, bool Child) ColumnLayout(bool active)
    {
        double width = Bounds.Width;
        return (!active ? 0 : width >= 900 ? 2 : width >= 520 ? 1 : 0, active && width >= 660);
    }

    /// <summary>Po zmianie szerokości: od nowa tylko, gdy zmienia się liczba kolumn. Inaczej przeciąganie krawędzi okna
    /// wczytywało foldery (także z serwera) po kilkaset razy.</summary>
    void UpdateColumnViewForWidth()
    {
        if (ColumnLayout(ColumnViewActive) != _columnLayout) UpdateColumnView();
    }

    /// <summary>
    /// Kolumny boczne i miejsce na środkową. Liczba kolumn zależy tylko od widoku i szerokości panelu: zaznaczenie, wczytywanie
    /// i błąd zmieniają wyłącznie to, co jest w ich środku.
    /// </summary>
    void UpdateColumnView()
    {
        bool active = ColumnViewActive;
        var (parents, child) = _columnLayout = ColumnLayout(active);

        var margin = new Thickness(4 + parents * ParentColumnWidth, 0, child ? ChildColumnWidth + 8 : 4, 0);
        if (_gridHost.Margin != margin)
        {
            _gridHost.Margin = _message.Margin = margin; // układ: tylko po zmianie widoku albo szerokości panelu
            Avalonia.Threading.Dispatcher.UIThread.Post(FitNameColumn, Avalonia.Threading.DispatcherPriority.Background);
        }
        var headers = active ? DataGridHeadersVisibility.None : DataGridHeadersVisibility.Column;
        if (_grid.HeadersVisibility != headers) _grid.HeadersVisibility = headers;

        _parentColumns.IsVisible = parents > 0; // układ: tylko po zmianie widoku albo szerokości panelu
        _childColumn.IsVisible = child; // układ: tylko po zmianie widoku albo szerokości panelu
        if (!active)
        {
            _parentVersion++;
            _parentColumns.Children.Clear(); // układ: kolumny są schowane
            HideChildColumn();
            return;
        }
        if (_failed)
        {
            // Serwer nie odpowiada albo dysk zniknął: kolumny zostają, jak były, bez następnych prób połączenia.
            HideChildColumn();
            return;
        }
        ShowParentColumns(parents);
        if (child)
        {
            _childShown = null;
            ShowChildColumn();
        }
        else HideChildColumn();
    }

    static string? ColumnParent(string path) => RemotePath.IsRemote(path) ? RemotePath.Parent(path) : Directory.GetParent(path)?.FullName;

    void ShowParentColumns(int count)
    {
        var chain = new List<(string Folder, string Child)>();
        var current = State.CurrentPath;
        while (chain.Count < count && ColumnParent(current) is { } up)
        {
            chain.Insert(0, (up, current));
            current = up;
        }
        // Te same foldery co przed odświeżeniem: listy zostają (bez mrugania), wczytują tylko nową zawartość.
        bool same = _parentColumns.Children.OfType<ListBox>().Select(l => l.Tag as string).SequenceEqual(chain.Select(c => c.Folder));
        int version = ++_parentVersion;
        if (!same)
        {
            // układ: wejście do innego folderu, kolumny mają stałą szerokość, a środkowa swoje miejsce
            _parentColumns.Children.Clear();
            foreach (var (folder, _) in chain)
            {
                var list = MakeColumnList(folder);
                list.Width = ParentColumnWidth;
                _parentColumns.Children.Add(list);
            }
        }
        var lists = _parentColumns.Children.OfType<ListBox>().ToList();
        for (int i = 0; i < lists.Count; i++) _ = FillColumn(lists[i], chain[i].Folder, chain[i].Child, () => version == _parentVersion);
    }

    void HideChildColumn()
    {
        _childVersion++;
        _childShown = null;
        _childCancel?.Cancel();
        _childColumn.Child = null; // układ: kolumna ma stałą szerokość, także pusta
    }

    void ShowChildColumn()
    {
        if (SingleSelected is not { } item)
        {
            HideChildColumn();
            return;
        }
        var key = item.FullPath + "\n" + item.Modified.Ticks + " " + item.Size;
        if (key == _childShown) return;
        _childShown = key;
        int version = ++_childVersion;
        _childCancel?.Cancel(); // przy szybkim chodzeniu po folderach na serwerze nie czekają w kolejce stare odczyty
        if (item.IsDirectory)
        {
            var list = MakeColumnList(item.FullPath);
            _childColumn.Child = list; // układ: kolumna ma stałą szerokość
            _ = FillColumn(list, item.FullPath, null, () => version == _childVersion, (_childCancel = new()).Token);
            return;
        }
        _columnPreview ??= new PreviewPanel(closable: false);
        _childColumn.Child = _columnPreview; // układ: kolumna ma stałą szerokość
        _columnPreview.Show(item, 1);
    }

    async Task FillColumn(ListBox list, string folder, string? selected, Func<bool> current, CancellationToken ct = default)
    {
        List<FileItem> items;
        try
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cancel.CancelAfter(TimeSpan.FromSeconds(30));
            items = RemotePath.IsRemote(folder) ? await EnumerateRemote(folder, cancel.Token)
                : await Task.Run(() => Enumerate(folder, new UnreadableNames(folder), cancel.Token));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Powód z przyciskami pokaże wejście do folderu, tu wystarczy, że pusta kolumna nie udaje pustego folderu.
            if (current()) ColumnNote(list, L.T("Nie da się odczytać"));
            return;
        }
        if (!current()) return;
        var (key, descending) = SortPrefs.For(Cfg, folder);
        items.Sort((a, b) => FileItem.Compare(a, b, key, descending));
        if (items.Count == 0)
        {
            ColumnNote(list, L.T("Folder jest pusty"));
            return;
        }
        list.IsHitTestVisible = true;
        list.ItemsSource = items;
        if (selected != null && items.FirstOrDefault(i => PathUtil.SamePath(i.FullPath, selected)) is { } item)
        {
            list.SelectedItem = item;
            list.ScrollIntoView(item);
        }
    }

    /// <summary>Jeden szary wiersz zamiast listy.</summary>
    static void ColumnNote(ListBox list, string text)
    {
        list.IsHitTestVisible = false;
        list.ItemsSource = new[] { new ListBoxItem { Content = Look.Text(text, 12, muted: true) } };
    }

    ListBox MakeColumnList(string folder)
    {
        var list = new ListBox
        {
            Tag = folder,
            SelectionMode = SelectionMode.Single,
            Background = Brushes.Transparent,
            BorderBrush = Look.Stroke,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(0),
            Focusable = false,
            ItemTemplate = new FuncDataTemplate<FileItem>((item, _) => ColumnRow(item), supportsRecycling: false),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        // Wiersze jak w liście obok (domyślne są wyższe i kolumny się rozjeżdżają).
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(8, 4)),
                new Setter(Layoutable.MinHeightProperty, 28d),
            },
        });
        list.AddHandler(PointerPressedEvent, Side_PointerPressed, RoutingStrategies.Tunnel);
        list.AddHandler(PointerMovedEvent, Side_PointerMoved, RoutingStrategies.Tunnel);
        list.AddHandler(PointerReleasedEvent, Side_PointerReleased, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(list, true);
        list.AddHandler(DragDrop.DragEnterEvent, Side_DragOver);
        list.AddHandler(DragDrop.DragOverEvent, Side_DragOver);
        list.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideDragLabel());
        list.AddHandler(DragDrop.DropEvent, Side_Drop);
        return list;
    }

    static Control ColumnRow(FileItem? item)
    {
        if (item == null) return new Control();
        var icon = new AvPath { Data = Look.GeometryFor(item), Fill = Look.BrushFor(item), Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var name = new TextBlock { Text = item.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var row = new DockPanel { Opacity = item.IsHidden ? 0.55 : 1, Background = Brushes.Transparent };
        if (item.IsDirectory)
        {
            var chevron = Look.Symbol(Look.Sym.ChevronRight, 10, Look.Muted);
            DockPanel.SetDock(chevron, Dock.Right);
            row.Children.Add(chevron);
        }
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(name);
        ToolTip.SetTip(row, item.Name);
        return row;
    }

    // ---------------------------------------------------------- mysz i przeciąganie w kolumnach bocznych

    void Side_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>(includeSelf: true) != null) return;
        Activate();
        _sidePressItem = RowItem(e.Source);
        _sidePress = e.GetCurrentPoint((Visual)sender!).Properties.IsLeftButtonPressed ? e : null;
        _sidePressPoint = e.GetPosition((Visual)sender!);
    }

    async void Side_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_sidePress is not { } press || _sidePressItem is not { } item) return;
        var p = e.GetPosition((Visual)sender!);
        if (!e.GetCurrentPoint((Visual)sender!).Properties.IsLeftButtonPressed || (Math.Abs(p.X - _sidePressPoint.X) < 5 && Math.Abs(p.Y - _sidePressPoint.Y) < 5)) return;
        _sidePress = null;
        _sidePressItem = null;
        try
        {
            var result = await DragDrop.DoDragDropAsync(press, DragData([item]), DragDropEffects.Copy | DragDropEffects.Move);
            if (result != DragDropEffects.None) App.Ops.RefreshAfterExternalDrop();
        }
        catch { }
    }

    /// <summary>Klik (bez przeciągania): folder otwiera się w środkowej kolumnie, plik jest w niej zaznaczony.</summary>
    void Side_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var item = _sidePressItem;
        _sidePress = null;
        _sidePressItem = null;
        if (item == null || !ReferenceEquals(RowItem(e.Source), item) || (sender as ListBox)?.Tag is not string folder) return;
        if (item.IsDirectory) NavigateTo(item.FullPath);
        else NavigateTo(folder, selectName: item.Name);
        FocusList();
    }

    (string Target, string Name) SideTarget(object? sender, DragEventArgs e, string[] paths)
    {
        if (RowItem(e.Source) is { IsDirectory: true } dir && !paths.Any(p => PathUtil.SamePath(p, dir.FullPath))) return (dir.FullPath, dir.Name);
        var folder = (sender as ListBox)?.Tag as string ?? "";
        return (folder, PathUtil.DisplayName(folder));
    }

    void Side_DragOver(object? sender, DragEventArgs e)
    {
        var allowed = e.DragEffects;
        var paths = PathsFrom(e.DataTransfer);
        e.Handled = true;
        var (target, name) = paths.Length == 0 ? ("", "") : SideTarget(sender, e, paths);
        var effect = paths.Length == 0 ? DragDropEffects.None : ComputeEffect(e, allowed, paths, target);
        e.DragEffects = Shown(effect, allowed);
        if (effect == DragDropEffects.None)
        {
            HideDragLabel();
            return;
        }
        _dragText.Text = DropText(effect, name); // układ: dymek przy kursorze na osobnej warstwie
        var at = e.GetPosition(_overlay);
        Canvas.SetLeft(_dragLabel, at.X + 16);
        Canvas.SetTop(_dragLabel, at.Y + 22);
        _dragLabel.Shown = true;
    }

    void Side_Drop(object? sender, DragEventArgs e)
    {
        HideDragLabel();
        var allowed = e.DragEffects;
        var paths = PathsFrom(e.DataTransfer);
        e.Handled = true;
        if (paths.Length == 0) return;
        var (target, _) = SideTarget(sender, e, paths);
        var effect = ComputeEffect(e, allowed, paths, target);
        if (effect == DragDropEffects.None)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
        Activate();
        Drop(paths, target, effect);
    }

    // ---------------------------------------------------------- klawiatura

    /// <summary>W lewo do folderu nadrzędnego, w prawo do zaznaczonego folderu (z zaznaczonym pierwszym elementem).</summary>
    void ColumnArrow(Key key)
    {
        if (key == Key.Left) GoUp();
        else if (SingleSelected is { IsDirectory: true } dir)
        {
            _selectFirstAfterLoad = true;
            if (!NavigateTo(dir.FullPath)) _selectFirstAfterLoad = false;
        }
    }
}
