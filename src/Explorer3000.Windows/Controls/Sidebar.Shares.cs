using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Explorer3000.Controls;

/// <summary>
/// Sekcja „Udostępnione”: foldery udostępnione w sieci lokalnej (<see cref="AppConfig.SharedFolders"/>) z kropką
/// stanu i liczbą połączonych. Klik: zatrzymane = uruchom, działające = szczegóły; prawy klik = menu.
/// </summary>
public sealed partial class Sidebar
{
    static readonly Brush FailedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD9, 0x4F, 0x4F)));
    static readonly Brush StartingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B)));

    void InitShares()
    {
        ShareUi.ListChanged += OnSharesChanged;
    }

    void OnSharesChanged() => Dispatcher.InvokeAsync(Rebuild);

    void AddSharesSection()
    {
        bool open = _cfg.SidebarSharesExpanded;
        var header = SectionRow(L.T("Udostępnione"), SymbolRegular.Share24, open, v => _cfg.SidebarSharesExpanded = v);
        header.ToolTip = L.T("Foldery udostępnione w sieci lokalnej (FTPS, SMB, HTTPS)\nPrawy klik na folderze → Udostępnij w sieci…");
        AddHeaderIcon(header, SymbolRegular.Add24, L.T("Udostępnij folder w sieci lokalnej…"), () => ShareUi.New(null));
        _rows.Children.Add(header);
        if (!open) return;

        if (_cfg.SharedFolders.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = L.T("Nic nie jest udostępnione. Prawy klik na folderze → Udostępnij w sieci… albo „+”."),
                TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(26, 2, 8, 4), Opacity = 0.8,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            _rows.Children.Add(hint);
            return;
        }
        foreach (var s in _cfg.SharedFolders) _rows.Children.Add(ShareRow(s));
    }

    Border ShareRow(SharedFolder s)
    {
        var row = MakeRow(1, s.Name, null, SymbolRegular.FolderPeople24, null, null);
        var dock = (DockPanel)row.Child;
        var label = (TextBlock)dock.Children[^1];
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot);
        var count = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, count);

        (ShareState, int)? shown = null;
        void Update()
        {
            var st = ShareManager.Status(s.Id);
            row.ToolTip = ShareEdit.Tooltip(s, st);
            if (shown == (st.State, st.Connections)) return;
            shown = (st.State, st.Connections);
            switch (st.State)
            {
                case ShareState.Running:
                    dot.Fill = dot.Stroke = ConnectedBrush;
                    break;
                case ShareState.Starting:
                    dot.Fill = dot.Stroke = StartingBrush;
                    break;
                case ShareState.Failed:
                    dot.Fill = dot.Stroke = FailedBrush;
                    break;
                default:
                    dot.Fill = Brushes.Transparent;
                    dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorTertiaryBrush");
                    break;
            }
            count.Text = st.State == ShareState.Running && st.Connections > 0 ? st.Connections.ToString() : "";
            label.Opacity = st.State == ShareState.Running ? 1 : 0.75;
        }
        Update();
        // Liczba połączonych zmienia się bez zdarzenia - co 2 s, póki wiersz jest widoczny; stan od razu.
        void OnChanged(string id)
        {
            if (id == s.Id) Dispatcher.InvokeAsync(Update);
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Update();
        row.Loaded += (_, _) => { ShareManager.Changed += OnChanged; Update(); timer.Start(); };
        row.Unloaded += (_, _) => { ShareManager.Changed -= OnChanged; timer.Stop(); };

        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (PickerMode)
            {
                NavigateRequested?.Invoke(s.Path);
                return;
            }
            var st = ShareManager.Status(s.Id).State;
            if (st == ShareState.Running) ShareUi.ShowDetails(s);
            else if (st != ShareState.Starting) ShareUi.Start(s, details: true);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowShareMenu(row, s);
        };
        AttachFileDrop(row, s.Path, s.Name, copyOnly: true);
        return row;
    }

    void ShowShareMenu(FrameworkElement anchor, SharedFolder s)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var st = ShareManager.Status(s.Id).State;
        if (st == ShareState.Running) Add(L.T("Zatrzymaj"), () => ShareUi.Stop(s));
        else Add(L.T("Uruchom"), () => ShareUi.Start(s, details: true), st != ShareState.Starting);
        Add(L.T("Adresy i dziennik połączeń…"), () => ShareUi.ShowDetails(s));
        cm.Items.Add(new Separator());
        Add(L.T("Otwórz folder"), () => NavigateRequested?.Invoke(s.Path));
        Add(L.T("Edytuj…"), () => ShareUi.Edit(s));
        Add(L.T("Usuń udostępnienie…"), () => ShareUi.Remove(s));
        cm.IsOpen = true;
    }
}
