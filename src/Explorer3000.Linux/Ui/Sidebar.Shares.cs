using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Sekcja „Udostępnione”: foldery udostępnione w sieci lokalnej (<see cref="AppConfig.SharedFolders"/>) z kropką
/// stanu i liczbą połączonych. Klik: zatrzymane = uruchom, działające = szczegóły; prawy klik = menu.
/// </summary>
public sealed partial class Sidebar
{
    static readonly IBrush FailedBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x4F, 0x4F));
    static readonly IBrush StartingBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B));

    void InitShares() => ShareUi.ListChanged += OnSharesChanged;

    void OnSharesChanged() => Dispatcher.UIThread.Post(Rebuild);

    void AddSharesSection()
    {
        bool open = _cfg.SidebarSharesExpanded;
        void Toggle(bool v)
        {
            _cfg.SidebarSharesExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var header = MakeRow(0, L.T("Udostępnione"), Look.Symbol(Look.Sym.Share), open, Toggle,
            L.T("Foldery udostępnione w sieci lokalnej (FTPS, SMB, HTTPS)\nPrawy klik na folderze → Udostępnij w sieci…"));
        OnLeft(header, () => Toggle(!open));
        AddHeaderIcon(header, Look.Sym.Add, L.T("Udostępnij folder w sieci lokalnej…"), () => ShareUi.New(null));
        _rows.Children.Add(header);
        if (!open) return;

        if (_cfg.SharedFolders.Count == 0)
        {
            var hint = Look.Text(L.T("Nic nie jest udostępnione. Prawy klik na folderze → Udostępnij w sieci… albo „+”."), 11, muted: true);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(26, 2, 8, 4);
            _rows.Children.Add(hint);
            return;
        }
        foreach (var s in _cfg.SharedFolders) _rows.Children.Add(ShareRow(s));
    }

    Border ShareRow(SharedFolder s)
    {
        var row = MakeRow(1, s.Name, Look.Symbol(Look.Sym.FolderPeople), null, null);
        var dock = (DockPanel)row.Child!;
        var label = (TextBlock)dock.Children[^1];
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot);
        var count = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Foreground = Look.Muted };
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, count);

        (ShareState, int)? shown = null;
        void Update()
        {
            var st = ShareManager.Status(s.Id);
            ToolTip.SetTip(row, ShareEdit.Tooltip(s, st));
            if (shown == (st.State, st.Connections)) return;
            shown = (st.State, st.Connections);
            var brush = st.State switch
            {
                ShareState.Running => ConnectedBrush,
                ShareState.Starting => StartingBrush,
                ShareState.Failed => FailedBrush,
                _ => null,
            };
            dot.Fill = brush ?? Brushes.Transparent;
            dot.Stroke = brush ?? Look.Muted;
            count.Text = st.State == ShareState.Running && st.Connections > 0 ? st.Connections.ToString() : "";
            label.Opacity = st.State == ShareState.Running ? 1 : 0.75;
        }
        Update();
        void OnChanged(string id)
        {
            if (id == s.Id) Dispatcher.UIThread.Post(Update);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Update();
        row.AttachedToVisualTree += (_, _) => { ShareManager.Changed += OnChanged; Update(); timer.Start(); };
        row.DetachedFromVisualTree += (_, _) => { ShareManager.Changed -= OnChanged; timer.Stop(); };

        OnLeft(row, () =>
        {
            var st = ShareManager.Status(s.Id).State;
            if (st == ShareState.Running) ShareUi.ShowDetails(s);
            else if (st != ShareState.Starting) ShareUi.Start(s, details: true);
        });
        OnRight(row, () => ShowShareMenu(row, s));
        AttachFileDrop(row, s.Path, s.Name, copyOnly: true);
        return row;
    }

    void ShowShareMenu(Control anchor, SharedFolder s)
    {
        var cm = new ContextMenu();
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
        cm.Open(anchor);
    }
}
