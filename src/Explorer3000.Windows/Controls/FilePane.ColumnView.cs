using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Widok kolumnowy: po lewej foldery nadrzędne, w środku bieżący folder (zwykła lista, więc zaznaczenie, menu, zmiana
/// nazwy i przeciąganie działają jak zawsze), po prawej zawartość zaznaczonego folderu albo podgląd pliku.
/// Strzałka w lewo idzie do góry, w prawo wchodzi do folderu. Działa także na serwerach (SFTP, FTP).
/// </summary>
public partial class FilePane
{
    const double ParentColumnWidth = 180, ChildColumnWidth = 250;

    PreviewPanel? _columnPreview;
    int _parentVersion, _childVersion;
    string? _childShown;
    CancellationTokenSource? _childCancel;
    (int Parents, bool Child) _columnLayout;
    bool _columnShown, _selectFirstAfterLoad;
    FileItem? _sidePressItem;
    Point _sidePressPoint;

    /// <summary>Widok włączony i pasuje do tego, co pokazuje panel (nie „Ten komputer”, archiwum ani wyniki szukania).</summary>
    bool ColumnViewActive => State.ColumnsView && !IsThisPc && !IsArchive && !_resultsMode;

    public void ToggleColumnView()
    {
        State.ColumnsView = !State.ColumnsView;
        StateChanged?.Invoke();
        ApplyViewMode();
        UpdateColumns();
        if (ColumnViewActive) Dispatcher.InvokeAsync(FocusList, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Ile kolumn mieści się po bokach przy tej szerokości.</summary>
    (int Parents, bool Child) ColumnLayout(bool active)
    {
        double width = ActualWidth;
        return (!active ? 0 : width >= 900 ? 2 : width >= 520 ? 1 : 0, active && width >= 660);
    }

    /// <summary>Po zmianie szerokości: od nowa tylko, gdy zmienia się liczba kolumn. Inaczej przeciąganie krawędzi okna
    /// wczytywało foldery (także z serwera) po kilkaset razy.</summary>
    void UpdateColumnViewForWidth()
    {
        if (ColumnLayout(ColumnViewActive) != _columnLayout) UpdateColumnView();
    }

    /// <summary>Pokazuje albo chowa kolumny boczne i ustawia miejsce na środkową (po wczytaniu, zmianie szerokości i widoku).</summary>
    void UpdateColumnView()
    {
        bool active = _columnShown = ColumnViewActive;
        var (parents, child) = _columnLayout = ColumnLayout(active);

        Files.HeadersVisibility = active ? DataGridHeadersVisibility.None : DataGridHeadersVisibility.Column;
        ParentColumns.Visibility = parents > 0 ? Visibility.Visible : Visibility.Collapsed; // układ: tylko po zmianie widoku, szerokości panelu albo wejściu do innego folderu; kolumny mają stałą szerokość
        ChildColumn.Visibility = child ? Visibility.Visible : Visibility.Collapsed; // układ: tylko po zmianie widoku, szerokości panelu albo wejściu do innego folderu; kolumny mają stałą szerokość
        if (!active)
        {
            _parentVersion++;
            ParentColumns.Children.Clear(); // układ: kolumny po lewej mają stałą szerokość
            HideChildColumn();
            FilesHost.Margin = Message.Margin = new Thickness(4, 0, 4, 4); // układ: tylko po zmianie widoku, szerokości panelu albo wejściu do innego folderu; kolumny mają stałą szerokość
            return;
        }
        // Tyle miejsca, ile jest kolumn: tuż pod dyskiem jest jeden folder nadrzędny, a na nim samym żaden.
        parents = ShowParentColumns(parents);
        FilesHost.Margin = Message.Margin = new Thickness(4 + parents * ParentColumnWidth, 0, child ? ChildColumnWidth + 8 : 4, 4); // układ: tylko po zmianie widoku, szerokości panelu albo wejściu do innego folderu; kolumny mają stałą szerokość
        if (child)
        {
            _childShown = null;
            ShowChildColumn();
        }
        else HideChildColumn();
    }

    static string? ColumnParent(string path) => RemotePath.IsRemote(path) ? RemotePath.Parent(path) : Directory.GetParent(path)?.FullName;

    /// <summary>Wypełnia kolumny nadrzędne (najwyżej tyle) i mówi, ile ich jest.</summary>
    int ShowParentColumns(int count)
    {
        var chain = new List<(string Folder, string Child)>();
        var current = State.CurrentPath;
        while (chain.Count < count && ColumnParent(current) is { } up)
        {
            chain.Insert(0, (up, current));
            current = up;
        }
        // Te same foldery co przed odświeżeniem: listy zostają (bez mrugania), wczytują tylko nową zawartość.
        bool same = ParentColumns.Children.OfType<ListBox>().Select(l => l.Tag as string).SequenceEqual(chain.Select(c => c.Folder));
        int version = ++_parentVersion;
        if (!same)
        {
            ParentColumns.Children.Clear(); // układ: kolumny po lewej mają stałą szerokość
            foreach (var (folder, _) in chain)
            {
                var list = MakeColumnList(folder);
                list.Width = ParentColumnWidth;
                ParentColumns.Children.Add(list);
            }
        }
        var lists = ParentColumns.Children.OfType<ListBox>().ToList();
        for (int i = 0; i < lists.Count; i++) _ = FillColumn(lists[i], chain[i].Folder, chain[i].Child, () => version == _parentVersion);
        return chain.Count;
    }

    void HideChildColumn()
    {
        _childVersion++;
        _childShown = null;
        _childCancel?.Cancel();
        ChildColumn.Child = null; // układ: kolumna ma stałą szerokość, także pusta
    }

    void ShowChildColumn()
    {
        if (ChildColumn.Visibility != Visibility.Visible) return;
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
            ChildColumn.Child = list; // układ: kolumna ma stałą szerokość, także pusta
            _ = FillColumn(list, item.FullPath, null, () => version == _childVersion, (_childCancel = new()).Token);
            return;
        }
        _columnPreview ??= new PreviewPanel();
        ChildColumn.Child = _columnPreview; // układ: kolumna ma stałą szerokość, także pusta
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
                : await Task.Run(() => Enumerate(folder, cancel.Token));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Brak dostępu albo serwer nie odpowiada: kolumna zostaje pusta, błąd pokaże wejście do folderu.
            return;
        }
        if (!current()) return;
        var (key, descending) = SortPrefs.For(App.Config, folder);
        items.Sort((a, b) => FileItem.Compare(a, b, key, descending));
        foreach (var item in items) item.Icon = ShellInfo.Get(item.Name, item.IsDirectory).Item1;
        list.ItemsSource = items;
        if (selected != null && items.FirstOrDefault(i => PathUtil.SamePath(i.FullPath, selected)) is { } found)
        {
            list.SelectedItem = found;
            list.ScrollIntoView(found);
        }
    }

    ListBox MakeColumnList(string folder)
    {
        var list = new ListBox
        {
            Tag = folder, // po tym poznaje się kolumnę przy upuszczaniu
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(0),
            Focusable = false,
            ItemTemplate = (DataTemplate)Resources["ColumnRowTemplate"],
            ItemContainerStyle = (Style)Resources["ColumnItemStyle"],
        };
        list.SetResourceReference(Control.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.PreviewMouseLeftButtonDown += Side_MouseDown;
        list.PreviewMouseMove += Side_MouseMove;
        list.PreviewMouseLeftButtonUp += Side_MouseUp;
        return list;
    }

    // ---------------------------------------------------------- mysz i przeciąganie w kolumnach bocznych

    static FileItem? SideItem(object source) =>
        source is DependencyObject d && Visuals.FindAncestor<ScrollBar>(d) == null ? Visuals.FindAncestor<ListBoxItem>(d)?.DataContext as FileItem : null;

    void Side_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        _sidePressItem = SideItem(e.OriginalSource);
        _sidePressPoint = e.GetPosition(this);
    }

    void Side_MouseMove(object sender, MouseEventArgs e)
    {
        if (_sidePressItem is not { } item) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _sidePressItem = null;
            return;
        }
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _sidePressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _sidePressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _sidePressItem = null;
        var paths = new[] { item.FullPath };
        var data = RemotePath.IsRemote(item.FullPath) ? new DataObject(RemoteDragFormat, paths) : new DataObject(DataFormats.FileDrop, paths);
        if (RemotePath.IsRemote(item.FullPath)) data.SetData(RemoteFoldersFormat, item.IsDirectory ? paths : Array.Empty<string>());
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            AnyDragFinished?.Invoke();
        }
    }

    /// <summary>Klik (bez przeciągania): folder otwiera się w środkowej kolumnie, plik jest w niej zaznaczony.</summary>
    void Side_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var item = _sidePressItem;
        _sidePressItem = null;
        if (item == null || !ReferenceEquals(SideItem(e.OriginalSource), item) || (sender as ListBox)?.Tag is not string folder) return;
        if (item.IsDirectory) NavigateTo(item.FullPath);
        else NavigateTo(folder, selectName: item.Name);
        Dispatcher.InvokeAsync(FocusList, System.Windows.Threading.DispatcherPriority.Input);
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
