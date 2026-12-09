using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    const string TabFormat = "Explorer3000.WorkspaceTab";

    sealed class WorkspaceView
    {
        public required Grid Root { get; init; }
        public required List<FilePane> Panes { get; init; }
        public FilePane? Active { get; set; }
    }

    static AppConfig Cfg => App.Config;

    readonly Dictionary<Workspace, WorkspaceView> _views = new();
    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    Action? _toastAction;
    int _hoverIndex = -1;

    Point _tabDragStart;
    int _tabPressIndex = -1;

    public MainWindow()
    {
        InitializeComponent();
        App.Ops = new Operations(this);

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            ConfigService.Save(Cfg);
        };
        _toastTimer.Tick += (_, _) => HideToast();
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hoverIndex >= 0 && _hoverIndex < Cfg.Workspaces.Count && _hoverIndex != Cfg.ActiveWorkspace)
                SwitchWorkspace(_hoverIndex);
        };

        RestoreWindowPlacement();
        RebuildTabs();
        ShowWorkspace();

        PreviewKeyDown += Window_PreviewKeyDown;
        Closing += (_, _) => OnClosingSave();
        Loaded += (_, _) =>
        {
            ThemeService.Apply(Cfg.ThemeMode);
            CurrentView?.Active?.FocusList();
        };
    }

    WorkspaceView? CurrentView =>
        _views.TryGetValue(Cfg.Workspaces[Cfg.ActiveWorkspace], out var v) ? v : null;

    // =====================================================================
    // Okno: pozycja, zapis, motyw
    // =====================================================================

    void RestoreWindowPlacement()
    {
        Width = Cfg.WindowWidth;
        Height = Cfg.WindowHeight;
        if (Cfg.WindowLeft is double l && Cfg.WindowTop is double t &&
            l >= SystemParameters.VirtualScreenLeft - 50 &&
            t >= SystemParameters.VirtualScreenTop - 50 &&
            l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (Cfg.WindowMaximized) WindowState = WindowState.Maximized;
    }

    void OnClosingSave()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0)
        {
            Cfg.WindowLeft = bounds.Left;
            Cfg.WindowTop = bounds.Top;
            Cfg.WindowWidth = bounds.Width;
            Cfg.WindowHeight = bounds.Height;
        }
        Cfg.WindowMaximized = WindowState == WindowState.Maximized;
        _saveTimer.Stop();
        ConfigService.Save(Cfg);

        foreach (var view in _views.Values)
            foreach (var pane in view.Panes)
                pane.Shutdown();

        DeleteService.Instance.CommitNow();
    }

    public void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A;
        // Zmiana jasny/ciemny w ustawieniach Windows -> przełącz motyw (akcent zostaje nasz).
        if (msg == WM_SETTINGCHANGE && ThemeService.Mode == "System" && lParam != IntPtr.Zero &&
            Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
            Dispatcher.InvokeAsync(() => ThemeService.Apply("System"));
        return IntPtr.Zero;
    }

    // =====================================================================
    // Pasek stanu i toast
    // =====================================================================

    public void SetStatus(string text) => StatusText.Text = text;

    public void ShowToast(string text, string? actionText, Action? action)
    {
        ToastText.Text = text;
        _toastAction = action;
        ToastButton.Content = actionText;
        ToastButton.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    void HideToast()
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
        _toastAction = null;
    }

    void ToastButton_Click(object sender, RoutedEventArgs e)
    {
        var action = _toastAction;
        HideToast();
        action?.Invoke();
    }

    public void RefreshVisiblePanes()
    {
        if (CurrentView is { } view)
            foreach (var pane in view.Panes)
                pane.Refresh();
    }

    // =====================================================================
    // Skróty globalne
    // =====================================================================

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        int n = Cfg.Workspaces.Count;

        if (e.Key == Key.Z && Keyboard.FocusedElement is not TextBox)
        {
            App.Ops.Undo();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            int dir = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
            SwitchWorkspace(((Cfg.ActiveWorkspace + dir) % n + n) % n);
            e.Handled = true;
        }
        else if (e.Key >= Key.D1 && e.Key <= Key.D9 && Keyboard.FocusedElement is not TextBox)
        {
            int i = e.Key - Key.D1;
            if (i < n) SwitchWorkspace(i);
            e.Handled = true;
        }
    }

    // =====================================================================
    // Obszary robocze: widoki
    // =====================================================================

    void SwitchWorkspace(int index)
    {
        if (index < 0 || index >= Cfg.Workspaces.Count) return;
        Cfg.ActiveWorkspace = index;
        ShowWorkspace();
        RebuildTabs();
        ScheduleSave();
    }

    void ShowWorkspace()
    {
        var ws = Cfg.Workspaces[Cfg.ActiveWorkspace];
        if (!_views.TryGetValue(ws, out var view))
        {
            view = BuildView(ws);
            _views[ws] = view;
        }
        WorkspaceHost.Content = view.Root;
        SetActivePane(view, view.Active ?? view.Panes.FirstOrDefault());
        Dispatcher.InvokeAsync(() => view.Active?.FocusList(), DispatcherPriority.Input);
    }

    void SetActivePane(WorkspaceView view, FilePane? pane)
    {
        foreach (var p in view.Panes) p.IsActivePane = p == pane;
        view.Active = pane;
        InfoText.Text = pane?.InfoText ?? "";
    }

    WorkspaceView BuildView(Workspace ws)
    {
        ws.Normalize();
        var def = LayoutTemplates.Get(ws.Template);
        var root = new Grid();
        var panes = new List<FilePane>();
        var colDefs = new List<ColumnDefinition>();
        var rowDefs = new List<List<RowDefinition>>();
        int paneIndex = 0;

        void SaveSizes()
        {
            ws.ColumnSizes = colDefs.Select(c => Math.Max(1, c.ActualWidth)).ToList();
            ws.RowSizes = rowDefs.Select(rows => rows.Select(r => Math.Max(1, r.ActualHeight)).ToList()).ToList();
            ScheduleSave();
        }

        for (int c = 0; c < def.RowsPerColumn.Length; c++)
        {
            if (c > 0)
            {
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
                var splitter = new GridSplitter
                {
                    Width = 6,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    ResizeDirection = GridResizeDirection.Columns,
                    ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.SizeWE,
                };
                splitter.DragCompleted += (_, _) => SaveSizes();
                Grid.SetColumn(splitter, root.ColumnDefinitions.Count - 1);
                root.Children.Add(splitter);
            }

            var cd = new ColumnDefinition { Width = new GridLength(ws.ColumnSizes[c], GridUnitType.Star), MinWidth = 220 };
            root.ColumnDefinitions.Add(cd);
            colDefs.Add(cd);

            var colGrid = new Grid();
            Grid.SetColumn(colGrid, root.ColumnDefinitions.Count - 1);
            root.Children.Add(colGrid);

            var rows = new List<RowDefinition>();
            rowDefs.Add(rows);
            for (int r = 0; r < def.RowsPerColumn[c]; r++)
            {
                if (r > 0)
                {
                    colGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
                    var splitter = new GridSplitter
                    {
                        Height = 6,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Stretch,
                        ResizeDirection = GridResizeDirection.Rows,
                        ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                        Background = Brushes.Transparent,
                        Cursor = Cursors.SizeNS,
                    };
                    splitter.DragCompleted += (_, _) => SaveSizes();
                    Grid.SetRow(splitter, colGrid.RowDefinitions.Count - 1);
                    colGrid.Children.Add(splitter);
                }

                var rd = new RowDefinition { Height = new GridLength(ws.RowSizes[c][r], GridUnitType.Star), MinHeight = 140 };
                colGrid.RowDefinitions.Add(rd);
                rows.Add(rd);

                var pane = new FilePane(ws.Panes[paneIndex++]);
                Grid.SetRow(pane, colGrid.RowDefinitions.Count - 1);
                colGrid.Children.Add(pane);
                panes.Add(pane);
            }
        }

        var view = new WorkspaceView { Root = root, Panes = panes, Active = panes.FirstOrDefault() };
        foreach (var p in panes)
        {
            p.Activated += pane => SetActivePane(view, pane);
            p.StateChanged += ScheduleSave;
            p.InfoChanged += pane =>
            {
                if (view.Active == pane && CurrentView == view) InfoText.Text = pane.InfoText;
            };
        }
        return view;
    }

    void DropView(Workspace ws)
    {
        if (_views.Remove(ws, out var view))
            foreach (var pane in view.Panes)
                pane.Shutdown();
    }

    // =====================================================================
    // Obszary robocze: zakładki
    // =====================================================================

    void RebuildTabs()
    {
        TabsPanel.Children.Clear();
        for (int i = 0; i < Cfg.Workspaces.Count; i++)
            TabsPanel.Children.Add(CreateTab(i));
    }

    Border CreateTab(int index)
    {
        var ws = Cfg.Workspaces[index];
        bool active = index == Cfg.ActiveWorkspace;

        var text = new TextBlock
        {
            Text = ws.Name,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
        };
        var tab = new Border
        {
            Child = text,
            Padding = new Thickness(16, 6, 16, 6),
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            ToolTip = $"{ws.Name}  (Ctrl+{index + 1})\nDwuklik: zmień nazwę · Prawy klik: opcje · Przeciągnij: zmień kolejność",
        };

        if (active)
        {
            tab.SetResourceReference(Border.BackgroundProperty, "E3AccentBrush");
            tab.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
            text.Foreground = Brushes.White;
        }
        else
        {
            tab.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            tab.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        }

        tab.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                _tabPressIndex = -1;
                RenameWorkspace(index);
                e.Handled = true;
                return;
            }
            _tabDragStart = e.GetPosition(this);
            _tabPressIndex = index;
        };
        tab.MouseMove += (_, e) =>
        {
            if (_tabPressIndex != index || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _tabPressIndex = -1;
            DragDrop.DoDragDrop(tab, new DataObject(TabFormat, index), DragDropEffects.Move);
        };
        tab.MouseLeftButtonUp += (_, _) =>
        {
            if (_tabPressIndex != index) return;
            _tabPressIndex = -1;
            if (index != Cfg.ActiveWorkspace) SwitchWorkspace(index);
        };
        tab.MouseRightButtonUp += (_, e) =>
        {
            ShowTabMenu(index, tab);
            e.Handled = true;
        };

        // Zmiana kolejności zakładek przeciąganiem + przełączanie obszaru, gdy najedziesz plikiem.
        tab.DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                _hoverIndex = index;
                _hoverTimer.Stop();
                _hoverTimer.Start();
            }
        };
        tab.DragLeave += (_, _) => _hoverTimer.Stop();
        tab.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(TabFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        tab.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(TabFormat) is int from && from != index)
                MoveWorkspace(from, index);
        };
        return tab;
    }

    void ShowTabMenu(int index, FrameworkElement anchor)
    {
        var ws = Cfg.Workspaces[index];
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };

        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        Add("Zmień nazwę", () => RenameWorkspace(index));
        Add("Edytuj układ i foldery domowe…", () => EditWorkspace(index));
        Add("Ustaw obecne foldery jako domowe", () =>
        {
            foreach (var p in ws.Panes) p.HomePath = p.CurrentPath;
            ScheduleSave();
            SetStatus($"„{ws.Name}”: obecne foldery są teraz domowe");
        });
        Add("Duplikuj obszar", () => DuplicateWorkspace(index));
        cm.Items.Add(new Separator());
        Add("Usuń obszar", () => DeleteWorkspace(index), Cfg.Workspaces.Count > 1);
        cm.IsOpen = true;
    }

    void AddWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var name = $"Obszar Roboczy {Cfg.Workspaces.Count + 1}";
        var homes = Enumerable.Range(0, 3).Select(KnownPaths.DefaultFor);
        var dlg = new WorkspaceDialog("Nowy obszar roboczy", name, "3col", homes) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var ws = new Workspace
        {
            Name = dlg.WorkspaceName,
            Template = dlg.TemplateId,
            Panes = dlg.Homes.Select(PaneState.At).ToList(),
        };
        ws.Normalize();
        Cfg.Workspaces.Add(ws);
        SwitchWorkspace(Cfg.Workspaces.Count - 1);
    }

    void RenameWorkspace(int index)
    {
        var ws = Cfg.Workspaces[index];
        var dlg = new InputDialog("Zmień nazwę obszaru", "Nazwa:", ws.Name) { Owner = this };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
        ws.Name = dlg.Value.Trim();
        RebuildTabs();
        ScheduleSave();
    }

    void EditWorkspace(int index)
    {
        var ws = Cfg.Workspaces[index];
        var dlg = new WorkspaceDialog("Edytuj obszar roboczy", ws.Name, ws.Template, ws.Panes.Select(p => p.HomePath))
        {
            Owner = this,
        };
        if (dlg.ShowDialog() != true) return;

        var homes = dlg.Homes;
        var panes = new List<PaneState>();
        for (int i = 0; i < homes.Count; i++)
        {
            var old = i < ws.Panes.Count ? ws.Panes[i] : null;
            if (old != null && PathUtil.SamePath(old.HomePath, homes[i]))
            {
                panes.Add(old); // ten sam dom: zostaw bieżący folder i sortowanie
            }
            else
            {
                var ps = PaneState.At(homes[i]);
                if (old != null)
                {
                    ps.SortBy = old.SortBy;
                    ps.SortDescending = old.SortDescending;
                }
                panes.Add(ps);
            }
        }

        if (ws.Template != dlg.TemplateId)
        {
            ws.ColumnSizes.Clear();
            ws.RowSizes.Clear();
        }
        ws.Name = dlg.WorkspaceName;
        ws.Template = dlg.TemplateId;
        ws.Panes = panes;
        ws.Normalize();

        DropView(ws);
        if (index == Cfg.ActiveWorkspace) ShowWorkspace();
        RebuildTabs();
        ScheduleSave();
    }

    void DuplicateWorkspace(int index)
    {
        var src = Cfg.Workspaces[index];
        var copy = new Workspace
        {
            Name = src.Name + " (kopia)",
            Template = src.Template,
            ColumnSizes = src.ColumnSizes.ToList(),
            RowSizes = src.RowSizes.Select(r => r.ToList()).ToList(),
            Panes = src.Panes.Select(p => new PaneState
            {
                HomePath = p.HomePath,
                CurrentPath = p.CurrentPath,
                SortBy = p.SortBy,
                SortDescending = p.SortDescending,
            }).ToList(),
        };
        Cfg.Workspaces.Insert(index + 1, copy);
        SwitchWorkspace(index + 1);
    }

    void DeleteWorkspace(int index)
    {
        if (Cfg.Workspaces.Count <= 1) return;
        var ws = Cfg.Workspaces[index];
        if (MessageBox.Show(this, $"Usunąć obszar „{ws.Name}”?\n\nPliki nie zostaną usunięte, tylko zakładka.",
                "Usuń obszar", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var active = Cfg.Workspaces[Cfg.ActiveWorkspace];
        DropView(ws);
        Cfg.Workspaces.RemoveAt(index);
        int newActive = Cfg.Workspaces.IndexOf(active);
        SwitchWorkspace(newActive >= 0 ? newActive : Math.Min(index, Cfg.Workspaces.Count - 1));
    }

    void MoveWorkspace(int from, int to)
    {
        var active = Cfg.Workspaces[Cfg.ActiveWorkspace];
        var ws = Cfg.Workspaces[from];
        Cfg.Workspaces.RemoveAt(from);
        Cfg.Workspaces.Insert(to, ws);
        Cfg.ActiveWorkspace = Cfg.Workspaces.IndexOf(active);
        RebuildTabs();
        ScheduleSave();
    }

    // =====================================================================
    // Ustawienia
    // =====================================================================

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = SettingsButton, Placement = PlacementMode.Bottom };
        cm.Items.Add(new MenuItem { Header = "Motyw", IsEnabled = false });

        foreach (var (mode, label) in new[] { ("System", "Jak w systemie"), ("Light", "Jasny"), ("Dark", "Ciemny") })
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = Cfg.ThemeMode == mode };
            mi.Click += (_, _) =>
            {
                Cfg.ThemeMode = mode;
                ThemeService.Apply(mode);
                RebuildTabs();
                ScheduleSave();
            };
            cm.Items.Add(mi);
        }

        cm.Items.Add(new Separator());
        var open = new MenuItem { Header = "Otwórz folder konfiguracji" };
        open.Click += (_, _) =>
        {
            Directory.CreateDirectory(ConfigService.Dir);
            Process.Start(new ProcessStartInfo(ConfigService.Dir) { UseShellExecute = true });
        };
        cm.Items.Add(open);
        cm.IsOpen = true;
    }
}
