using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

public partial class FilePane : UserControl
{
    /// <summary>Wywoływane po zakończeniu przeciągania, żeby schować etykiety we wszystkich panelach.</summary>
    public static event Action? AnyDragFinished;

    public PaneState State { get; }

    public event Action<FilePane>? Activated;
    public event Action? StateChanged;
    public event Action<FilePane>? InfoChanged;

    readonly Stack<string> _back = new();
    readonly DispatcherTimer _refreshTimer;
    List<FileItem> _items = new();
    CancellationTokenSource? _loadCts;
    FileSystemWatcher? _watcher;
    bool _isActive;

    // przeciąganie
    Point _dragStart;
    bool _dragCandidate;
    object? _pendingSelectOnly;
    object? _pendingDeselect;

    public FilePane(PaneState state)
    {
        InitializeComponent();
        State = state;

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            _ = LoadAsync();
        };

        Files.Sorting += Files_Sorting;
        Files.SelectionChanged += (_, _) => InfoChanged?.Invoke(this);
        Files.PreviewKeyDown += Files_PreviewKeyDown;
        Files.PreviewMouseLeftButtonDown += Files_PreviewMouseLeftButtonDown;
        Files.PreviewMouseLeftButtonUp += Files_PreviewMouseLeftButtonUp;
        Files.PreviewMouseMove += Files_PreviewMouseMove;
        Files.PreviewMouseRightButtonDown += Files_PreviewMouseRightButtonDown;
        Files.PreviewMouseRightButtonUp += Files_PreviewMouseRightButtonUp;

        PreviewMouseDown += (_, e) =>
        {
            Activate();
            if (e.ChangedButton == MouseButton.XButton1)
            {
                GoBack();
                e.Handled = true;
            }
        };
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is true) Activate();
        };

        DragEnter += Pane_DragOver;
        DragOver += Pane_DragOver;
        DragLeave += (_, _) => HideDragLabel();
        Drop += Pane_Drop;
        AnyDragFinished += HideDragLabel;

        var start = new[] { State.CurrentPath, State.HomePath, KnownPaths.Profile }
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)) ?? KnownPaths.Profile;
        NavigateTo(start, addHistory: false);
    }

    // =====================================================================
    // Stan i aktywność panelu
    // =====================================================================

    public bool IsActivePane
    {
        get => _isActive;
        set
        {
            _isActive = value;
            Frame.SetResourceReference(Border.BorderBrushProperty,
                value ? "E3AccentBrush" : "ControlStrokeColorDefaultBrush");
        }
    }

    void Activate()
    {
        if (!_isActive) Activated?.Invoke(this);
    }

    public void FocusList() => Files.Focus();

    public IReadOnlyList<string> SelectedPaths =>
        Files.SelectedItems.Cast<FileItem>().Select(i => i.FullPath).ToList();

    public string InfoText
    {
        get
        {
            var text = Fmt.Count(_items.Count);
            int sel = Files.SelectedItems.Count;
            if (sel > 0)
            {
                long size = Files.SelectedItems.Cast<FileItem>().Sum(i => i.Size ?? 0);
                text += $" · zaznaczono {sel}" + (size > 0 ? $" ({Fmt.Size(size)})" : "");
            }
            return text;
        }
    }

    public void Shutdown()
    {
        AnyDragFinished -= HideDragLabel;
        _watcher?.Dispose();
        _watcher = null;
        _loadCts?.Cancel();
        _refreshTimer.Stop();
    }

    public void Refresh() => _ = LoadAsync();

    // =====================================================================
    // Nawigacja
    // =====================================================================

    public bool NavigateTo(string path, bool addHistory = true, string? selectName = null)
    {
        string full;
        try
        {
            full = PathUtil.Normalize(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
        }
        catch
        {
            return false;
        }
        if (!Directory.Exists(full)) return false;

        if (addHistory && !string.IsNullOrEmpty(State.CurrentPath) && !PathUtil.SamePath(State.CurrentPath, full))
            _back.Push(State.CurrentPath);

        State.CurrentPath = full;
        PathBox.Text = full;
        SetupWatcher(full);
        _ = LoadAsync(navigation: true, selectName: selectName);
        StateChanged?.Invoke();
        return true;
    }

    public void GoBack()
    {
        while (_back.Count > 0)
        {
            var previous = _back.Pop();
            if (NavigateTo(previous, addHistory: false)) return;
        }
    }

    public void GoUp()
    {
        var parent = Directory.GetParent(State.CurrentPath)?.FullName;
        if (parent != null)
            NavigateTo(parent, selectName: Path.GetFileName(State.CurrentPath));
    }

    public void GoHome()
    {
        if (!NavigateTo(State.HomePath))
            App.Ops.Warn($"Folder domowy panelu nie istnieje:\n{State.HomePath}");
    }

    void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    void Up_Click(object sender, RoutedEventArgs e) => GoUp();
    void Home_Click(object sender, RoutedEventArgs e) => GoHome();
    void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (NavigateTo(PathBox.Text)) Files.Focus();
            else App.Ops.Warn($"Folder nie istnieje:\n{PathBox.Text}");
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PathBox.Text = State.CurrentPath;
            Files.Focus();
            e.Handled = true;
        }
    }

    void PathBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        PathBox.Text = State.CurrentPath;

    void Drives_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = DrivesButton, Placement = PlacementMode.Bottom };

        void AddPlace(string header, string path)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => NavigateTo(path);
            cm.Items.Add(mi);
        }

        AddPlace("Pulpit", KnownPaths.Desktop);
        AddPlace("Pobrane", KnownPaths.Downloads);
        AddPlace("Dokumenty", KnownPaths.Documents);
        AddPlace("Folder użytkownika", KnownPaths.Profile);
        cm.Items.Add(new Separator());

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : $"  {d.VolumeLabel}";
                var free = d.DriveType == DriveType.Network ? "" : $"  ({Fmt.Size(d.AvailableFreeSpace)} wolne)";
                AddPlace($"{d.Name.TrimEnd('\\')}{label}{free}", d.RootDirectory.FullName);
            }
            catch { }
        }
        cm.IsOpen = true;
    }

    // =====================================================================
    // Wczytywanie i sortowanie
    // =====================================================================

    async Task LoadAsync(bool navigation = false, string? selectName = null)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var path = State.CurrentPath;

        var keep = navigation
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : Files.SelectedItems.Cast<FileItem>().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selectName != null) keep.Add(selectName);
        double offset = navigation ? 0 : (Visuals.FindChild<ScrollViewer>(Files)?.VerticalOffset ?? 0);

        List<FileItem> items;
        try
        {
            items = await Task.Run(() => Enumerate(path, cts.Token), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
                ShowError($"Nie można otworzyć folderu.\n{ex.Message}");
            return;
        }
        if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;

        foreach (var item in items)
        {
            var (icon, type) = ShellInfo.Get(item.Name, item.IsDirectory);
            item.Icon = icon;
            item.TypeName = type;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        Files.Visibility = Visibility.Visible;
        _items = items;
        ApplySort(keep, offset, scrollToSelection: selectName != null);
    }

    static List<FileItem> Enumerate(string path, CancellationToken ct)
    {
        var list = new List<FileItem>();
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (fsi.Name.Equals(DeleteService.StagingName, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                bool dir = fsi is DirectoryInfo;
                list.Add(new FileItem
                {
                    Name = fsi.Name,
                    FullPath = fsi.FullName,
                    IsDirectory = dir,
                    Modified = fsi.LastWriteTime,
                    Size = dir ? null : ((FileInfo)fsi).Length,
                });
            }
            catch
            {
                // plik zniknął w trakcie listowania
            }
        }
        return list;
    }

    void ApplySort(HashSet<string>? select = null, double offset = 0, bool scrollToSelection = false)
    {
        string key = State.SortBy;
        bool desc = State.SortDescending;
        _items.Sort((a, b) => FileItem.Compare(a, b, key, desc));

        Files.ItemsSource = null;
        Files.ItemsSource = _items;

        foreach (var col in Files.Columns)
            col.SortDirection = col.SortMemberPath == key
                ? (desc ? ListSortDirection.Descending : ListSortDirection.Ascending)
                : null;

        FileItem? first = null;
        if (select is { Count: > 0 })
        {
            foreach (var item in _items)
            {
                if (!select.Contains(item.Name)) continue;
                Files.SelectedItems.Add(item);
                first ??= item;
            }
        }

        var current = first ?? _items.FirstOrDefault();
        if (current != null && Files.Columns.Count > 0)
            Files.CurrentCell = new DataGridCellInfo(current, Files.Columns[0]);

        if (scrollToSelection && first != null)
        {
            Files.ScrollIntoView(first);
        }
        else
        {
            var sv = Visuals.FindChild<ScrollViewer>(Files);
            if (sv != null)
                Dispatcher.InvokeAsync(() => sv.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        }

        InfoChanged?.Invoke(this);
    }

    void Files_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var key = e.Column.SortMemberPath;
        if (State.SortBy == key)
        {
            State.SortDescending = !State.SortDescending;
        }
        else
        {
            State.SortBy = key;
            State.SortDescending = key is "Modified" or "Size"; // daty i rozmiary: od największych
        }
        var keep = Files.SelectedItems.Cast<FileItem>().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ApplySort(keep);
        StateChanged?.Invoke();
    }

    void ShowError(string text)
    {
        _items = new List<FileItem>();
        Files.ItemsSource = null;
        Files.Visibility = Visibility.Hidden;
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
        InfoChanged?.Invoke(this);
    }

    // =====================================================================
    // Odświeżanie na żywo
    // =====================================================================

    void SetupWatcher(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            var w = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            w.Created += (_, _) => ScheduleRefresh();
            w.Deleted += (_, _) => ScheduleRefresh();
            w.Changed += (_, _) => ScheduleRefresh();
            w.Renamed += (_, _) => ScheduleRefresh();
            w.Error += (_, _) => ScheduleRefresh();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch
        {
            // np. niektóre udziały sieciowe - wtedy tylko ręczne F5
        }
    }

    void ScheduleRefresh() => Dispatcher.InvokeAsync(() =>
    {
        if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
    });

    // =====================================================================
    // Klawiatura
    // =====================================================================

    void Files_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        switch (key)
        {
            case Key.Enter:
                OpenSelected();
                break;
            case Key.Back:
                GoUp();
                break;
            case Key.Left when mods == ModifierKeys.Alt:
                GoBack();
                break;
            case Key.Up when mods == ModifierKeys.Alt:
                GoUp();
                break;
            case Key.Delete:
                _ = App.Ops.DeleteAsync(SelectedPaths, permanent: shift);
                break;
            case Key.F2:
                RenameSelected();
                break;
            case Key.F5:
                Refresh();
                break;
            case Key.C when ctrl && !shift:
                App.Ops.CopyToClipboard(SelectedPaths, cut: false);
                break;
            case Key.X when ctrl:
                App.Ops.CopyToClipboard(SelectedPaths, cut: true);
                break;
            case Key.V when ctrl:
                _ = App.Ops.PasteAsync(State.CurrentPath);
                break;
            case Key.N when ctrl && shift:
                NewFolder();
                break;
            case Key.C when ctrl && shift:
                CopyPathsAsText();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // =====================================================================
    // Mysz: zaznaczanie, dwuklik, przeciąganie
    // =====================================================================

    void Files_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        var src = e.OriginalSource as DependencyObject;
        _pendingSelectOnly = null;
        _pendingDeselect = null;
        _dragCandidate = false;

        if (Visuals.FindAncestor<ScrollBar>(src) != null || Visuals.FindAncestor<DataGridColumnHeader>(src) != null)
            return;

        var row = Visuals.FindAncestor<DataGridRow>(src);
        if (row == null)
        {
            // klik w puste miejsce: odznacz wszystko, jak w Explorerze
            Files.UnselectAll();
            Files.Focus();
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            if (row.Item is FileItem item) OpenItem(item);
            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(Files);
        _dragCandidate = true;

        // Klik w już zaznaczony element nie może od razu zmieniać zaznaczenia,
        // bo wtedy nie dałoby się przeciągnąć kilku plików naraz.
        if (row.IsSelected)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && Files.SelectedItems.Count > 1)
            {
                _pendingSelectOnly = row.Item;
                Files.Focus();
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                _pendingDeselect = row.Item;
                Files.Focus();
                e.Handled = true;
            }
        }
    }

    void Files_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingSelectOnly != null)
            Files.SelectedItem = _pendingSelectOnly;
        else if (_pendingDeselect != null)
            Files.SelectedItems.Remove(_pendingDeselect);

        _pendingSelectOnly = null;
        _pendingDeselect = null;
        _dragCandidate = false;
    }

    void Files_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragCandidate) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragCandidate = false;
            return;
        }

        var pos = e.GetPosition(Files);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _dragCandidate = false;
        _pendingSelectOnly = null;
        _pendingDeselect = null;

        var paths = SelectedPaths;
        if (paths.Count == 0) return;

        var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
        try
        {
            DragDrop.DoDragDrop(Files, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            AnyDragFinished?.Invoke();
        }
    }

    // =====================================================================
    // Upuszczanie
    // =====================================================================

    (string Target, string Name) ResolveDropTarget(DragEventArgs e, string[] paths)
    {
        // Upuszczenie na folder z listy = do tego folderu.
        var row = Visuals.FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row?.Item is FileItem { IsDirectory: true } dir &&
            !paths.Any(p => PathUtil.SamePath(p, dir.FullPath)))
            return (dir.FullPath, dir.Name);

        return (State.CurrentPath, PathUtil.DisplayName(State.CurrentPath));
    }

    DragDropEffects ComputeEffect(DragEventArgs e, string[] paths, string target)
    {
        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        var effect = copy ? DragDropEffects.Copy : DragDropEffects.Move;

        if ((e.AllowedEffects & effect) == 0)
        {
            effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move
                : DragDropEffects.None;
        }

        // Przeniesienie do folderu, w którym pliki już są, nic nie robi.
        if (effect == DragDropEffects.Move &&
            paths.All(p => PathUtil.SamePath(Path.GetDirectoryName(p.TrimEnd('\\')), target)))
            effect = DragDropEffects.None;

        return effect;
    }

    void Pane_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
        {
            e.Effects = DragDropEffects.None;
            HideDragLabel();
            return;
        }

        var (target, name) = ResolveDropTarget(e, paths);
        var effect = ComputeEffect(e, paths, target);
        e.Effects = effect;

        if (effect == DragDropEffects.None)
        {
            HideDragLabel();
            return;
        }

        DragLabelText.Text = (effect == DragDropEffects.Copy ? "Kopiuj do: " : "Przenieś do: ") + name;
        var p = e.GetPosition(RootGrid);
        DragLabelPopup.HorizontalOffset = p.X + 16;
        DragLabelPopup.VerticalOffset = p.Y + 22;
        if (!DragLabelPopup.IsOpen) DragLabelPopup.IsOpen = true;
    }

    void Pane_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDragLabel();
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;

        var (target, _) = ResolveDropTarget(e, paths);
        var effect = ComputeEffect(e, paths, target);
        if (effect == DragDropEffects.None)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        bool move = effect == DragDropEffects.Move;

        // Operację wykonujemy sami. Źródłu (np. Explorerowi) zgłaszamy "kopia",
        // żeby przy przenoszeniu nie próbowało samo usuwać oryginałów.
        e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;

        var list = paths.ToList();
        Activate();
        Dispatcher.InvokeAsync(() => App.Ops.TransferAsync(list, target, move));
    }

    void HideDragLabel()
    {
        if (DragLabelPopup.IsOpen) DragLabelPopup.IsOpen = false;
    }

    // =====================================================================
    // Menu kontekstowe i akcje
    // =====================================================================

    void Files_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        var src = e.OriginalSource as DependencyObject;
        if (Visuals.FindAncestor<ScrollBar>(src) != null || Visuals.FindAncestor<DataGridColumnHeader>(src) != null)
            return;

        var row = Visuals.FindAncestor<DataGridRow>(src);
        if (row == null) Files.UnselectAll();
        else if (!row.IsSelected) Files.SelectedItem = row.Item;
        Files.Focus();
        e.Handled = true;
    }

    void Files_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (Visuals.FindAncestor<ScrollBar>(src) != null || Visuals.FindAncestor<DataGridColumnHeader>(src) != null)
            return;

        var cm = BuildContextMenu();
        cm.PlacementTarget = Files;
        cm.Placement = PlacementMode.MousePoint;
        cm.IsOpen = true;
        e.Handled = true;
    }

    ContextMenu BuildContextMenu()
    {
        var selected = Files.SelectedItems.Cast<FileItem>().ToList();
        var cm = new ContextMenu();

        void Add(string header, string gesture, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        if (selected.Count > 0)
        {
            Add("Otwórz", "Enter", OpenSelected);
            cm.Items.Add(new Separator());
            Add("Wytnij", "Ctrl+X", () => App.Ops.CopyToClipboard(SelectedPaths, cut: true));
            Add("Kopiuj", "Ctrl+C", () => App.Ops.CopyToClipboard(SelectedPaths, cut: false));
        }
        Add("Wklej", "Ctrl+V", () => _ = App.Ops.PasteAsync(State.CurrentPath), Operations.ClipboardHasFiles());
        if (selected.Count == 1)
            Add("Zmień nazwę", "F2", RenameSelected);
        if (selected.Count > 0)
        {
            Add("Usuń", "Del", () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: false));
            Add("Usuń trwale", "Shift+Del", () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true));
            Add(selected.Count == 1 ? "Kopiuj ścieżkę" : "Kopiuj ścieżki", "Ctrl+Shift+C", CopyPathsAsText);
        }

        cm.Items.Add(new Separator());
        Add("Nowy folder", "Ctrl+Shift+N", NewFolder);
        Add("Odśwież", "F5", Refresh);
        cm.Items.Add(new Separator());
        Add("Ustaw ten folder jako domowy panelu", "", SetCurrentAsHome);
        Add("Pokaż w Eksploratorze Windows", "", ShowInWindowsExplorer);
        return cm;
    }

    void OpenSelected()
    {
        var selected = Files.SelectedItems.Cast<FileItem>().ToList();
        if (selected.Count == 0) return;

        var dir = selected.FirstOrDefault(i => i.IsDirectory);
        if (selected.Count == 1 || dir != null && selected.All(i => i.IsDirectory))
        {
            OpenItem(dir ?? selected[0]);
            return;
        }
        if (selected.Count > 15 &&
            MessageBox.Show(Window.GetWindow(this), $"Otworzyć {selected.Count} plików naraz?", "Otwieranie",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        foreach (var file in selected.Where(i => !i.IsDirectory))
            OpenItem(file);
    }

    void OpenItem(FileItem item)
    {
        if (item.IsDirectory)
        {
            if (!NavigateTo(item.FullPath)) Refresh();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath)
            {
                UseShellExecute = true,
                WorkingDirectory = State.CurrentPath,
            });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // użytkownik anulował okno "Otwórz za pomocą" - nic nie robimy
        }
        catch (Exception ex)
        {
            App.Ops.Warn($"Nie można otworzyć pliku:\n{ex.Message}");
        }
    }

    void RenameSelected()
    {
        if (Files.SelectedItems.Count != 1 || Files.SelectedItem is not FileItem item) return;

        var dlg = new InputDialog("Zmień nazwę", "Nowa nazwa:", item.Name, selectWithoutExtension: !item.IsDirectory)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;

        var newName = dlg.Value.Trim();
        if (newName.Length == 0 || newName == item.Name) return;
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            App.Ops.Warn("Nazwa nie może zawierać znaków: \\ / : * ? \" < > |");
            return;
        }

        var dest = Path.Combine(State.CurrentPath, newName);
        try
        {
            if (string.Equals(item.Name, newName, StringComparison.OrdinalIgnoreCase))
            {
                // zmiana tylko wielkości liter - Windows wymaga kroku pośredniego
                var tmp = Path.Combine(State.CurrentPath, Guid.NewGuid().ToString("N"));
                PathUtil.Move(item.FullPath, tmp);
                PathUtil.Move(tmp, dest);
            }
            else
            {
                if (PathUtil.Exists(dest))
                {
                    App.Ops.Warn("Element o tej nazwie już istnieje.");
                    return;
                }
                PathUtil.Move(item.FullPath, dest);
            }
            _ = LoadAsync(selectName: newName);
        }
        catch (Exception ex)
        {
            App.Ops.Warn($"Nie udało się zmienić nazwy:\n{ex.Message}");
        }
    }

    void NewFolder()
    {
        var suggested = Path.GetFileName(PathUtil.Exists(Path.Combine(State.CurrentPath, "Nowy folder"))
            ? PathUtil.UniqueName(Path.Combine(State.CurrentPath, "Nowy folder"), isDirectory: true)
            : Path.Combine(State.CurrentPath, "Nowy folder"));

        var dlg = new InputDialog("Nowy folder", "Nazwa folderu:", suggested) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        var name = dlg.Value.Trim();
        if (name.Length == 0) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            App.Ops.Warn("Nazwa nie może zawierać znaków: \\ / : * ? \" < > |");
            return;
        }

        var path = Path.Combine(State.CurrentPath, name);
        if (PathUtil.Exists(path))
        {
            App.Ops.Warn("Element o tej nazwie już istnieje.");
            return;
        }
        try
        {
            Directory.CreateDirectory(path);
            _ = LoadAsync(selectName: name);
        }
        catch (Exception ex)
        {
            App.Ops.Warn($"Nie udało się utworzyć folderu:\n{ex.Message}");
        }
    }

    void CopyPathsAsText()
    {
        var paths = SelectedPaths;
        if (paths.Count == 0) paths = new[] { State.CurrentPath };
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, paths));
            App.Ops.Status(paths.Count == 1 ? "Skopiowano ścieżkę" : $"Skopiowano {paths.Count} ścieżek");
        }
        catch { }
    }

    void SetCurrentAsHome()
    {
        State.HomePath = State.CurrentPath;
        StateChanged?.Invoke();
        App.Ops.Status($"Folder domowy panelu: {State.CurrentPath}");
    }

    void ShowInWindowsExplorer()
    {
        try
        {
            var paths = SelectedPaths;
            var args = paths.Count == 1 ? $"/select,\"{paths[0]}\"" : $"\"{State.CurrentPath}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Ops.Warn(ex.Message);
        }
    }
}
