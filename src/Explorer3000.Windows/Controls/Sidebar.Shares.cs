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
    static readonly Brush FailedBrush = Look.Error;
    static readonly Brush StartingBrush = Look.Warning;

    void InitShares()
    {
        ShareUi.ListChanged += OnSharesChanged;
        ShareUi.LinksChanged += OnSharesChanged; // wiersz „Jednorazowe linki (N)”
        ShareUi.ListChanged += RefreshSystemServices; // np. po przejęciu udziału albo usunięciu udostępnienia
        SystemServices.Changed += OnSharesChanged;
        // Pierwszy odczyt chwilę po starcie (PowerShell nie opóźnia otwarcia okna).
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => SystemServices.RefreshAsync());
    }

    void OnSharesChanged() => Dispatcher.InvokeAsync(Rebuild);

    static void RefreshSystemServices() => _ = SystemServices.RefreshAsync();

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
        }
        foreach (var s in _cfg.SharedFolders) _rows.Children.Add(ShareRow(s));
        AddLinksRow();
        AddSystemServices();
    }

    /// <summary>Wiersz „Linki (N)” - tylko gdy są aktywne jednorazowe linki; klik = okno z listą i „Unieważnij”.</summary>
    void AddLinksRow()
    {
        int n = ShareLinks.Active.Count;
        if (n == 0) return;
        var row = MakeRow(1, L.T($"Jednorazowe linki ({n})"), null, SymbolRegular.Link24, null, null,
            tooltip: L.T("Aktywne jednorazowe linki do plików i folderów\nKliknięcie: lista z „Unieważnij”"));
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShareUi.ShowLinks(null);
        };
        _rows.Children.Add(row);
    }

    /// <summary>
    /// Grupa „Z systemu”: udziały i serwery plików ustawione poza programem (<see cref="SystemServices"/>).
    /// Tylko gdy coś jest; zwijana jak grupy w innych sekcjach.
    /// </summary>
    void AddSystemServices()
    {
        var list = SystemServices.List;
        if (list.Count == 0) return;
        bool open = _cfg.SidebarSystemSharesExpanded;
        var group = MakeRow(1, L.T("Z systemu"), null, SymbolRegular.Settings24, open, v =>
        {
            _cfg.SidebarSystemSharesExpanded = v;
            if (v) RefreshSystemServices();
            Rebuild();
        }, L.T("Udziały i serwery plików ustawione w systemie poza Explorer3000 (SMB, FTP, SSH, NFS)\nPrawy klik: odśwież"));
        group.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = new ContextMenu { PlacementTarget = group, Placement = PlacementMode.MousePoint };
            var mi = new MenuItem { Header = L.T("Odśwież") };
            mi.Click += (_, _) => RefreshSystemServices();
            cm.Items.Add(mi);
            cm.IsOpen = true;
        };
        _rows.Children.Add(group);
        if (!open) return;
        foreach (var s in list) _rows.Children.Add(SystemServiceRow(s));
    }

    static SymbolRegular ServiceSymbol(SystemService s) => s.Kind switch
    {
        SystemServiceKind.Smb => SymbolRegular.FolderPeople24,
        SystemServiceKind.Ssh => SymbolRegular.WindowConsole20,
        SystemServiceKind.Nfs => SymbolRegular.FolderLink24,
        _ => SymbolRegular.FolderGlobe20,
    };

    Border SystemServiceRow(SystemService s)
    {
        var text = s.Kind == SystemServiceKind.Smb || s.Kind == SystemServiceKind.Nfs ? s.Name : $"{s.Name} · {s.Port}";
        var row = MakeRow(2, text, null, ServiceSymbol(s), null, null, tooltip: SystemServices.Tooltip(s));
        var dock = (DockPanel)row.Child;
        var label = (TextBlock)dock.Children[^1];
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        if (s.Running == true) dot.Fill = dot.Stroke = ConnectedBrush;
        else
        {
            dot.Fill = Brushes.Transparent;
            dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorTertiaryBrush");
            label.Opacity = 0.75;
        }
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot);
        if (s.Warnings.Count > 0)
        {
            // Uwaga o bezpieczeństwie (np. hasła jawnym tekstem): pomarańczowy znak przy nazwie, treść w podpowiedzi.
            var warn = new Wpf.Ui.Controls.SymbolIcon { Symbol = SymbolRegular.Warning24, FontSize = 13, Foreground = StartingBrush, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(warn, Dock.Right);
            dock.Children.Insert(dock.Children.Count - 1, warn);
        }
        bool folder = s.Path != null && FolderProbe.Exists(s.Path);
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (folder) NavigateRequested?.Invoke(s.Path!);
            else ShareUi.ShowSystemDetails(s);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowSystemServiceMenu(row, s, folder);
        };
        return row;
    }

    void ShowSystemServiceMenu(FrameworkElement anchor, SystemService s, bool folder)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (folder) Add(L.T("Otwórz folder"), () => NavigateRequested?.Invoke(s.Path!));
        Add(L.T("Szczegóły i adresy…"), () => ShareUi.ShowSystemDetails(s));
        var addresses = SystemServices.Addresses(s);
        Add(L.T("Kopiuj adres"), () => ShareUi.CopyText(addresses[0], L.T($"Skopiowano: {addresses[0]}")), addresses.Count > 0 ? null : L.T("nie znam adresu tej usługi"));
        Add(L.T("Kopiuj komendę zapory"), () => ShareUi.CopyText(SystemServices.FirewallCommand(s), L.T("Skopiowano komendę zapory (uruchom w terminalu administratora)")));
        if (s.Adoptable || SystemServices.CanToggle(s)) cm.Items.Add(new Separator());
        if (s.Adoptable) Add(L.T("Przejmij do Explorer3000…"), () => ShareUi.Adopt(s), s.Path != null ? null : L.T("nie ma folderu"));
        if (SystemServices.CanToggle(s))
        {
            if (s.Running == true) Add(L.T("Zatrzymaj usługę…"), () => ShareUi.SetServiceRunning(s, run: false));
            else Add(L.T("Uruchom usługę"), () => ShareUi.SetServiceRunning(s, run: true));
        }
        cm.IsOpen = true;
    }

    Border ShareRow(SharedFolder s)
    {
        var row = MakeRow(1, s.Name, null, SymbolRegular.FolderPeople24, null, null);
        var dock = (DockPanel)row.Child;
        var label = (TextBlock)dock.Children[^1];
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot);
        var count = Steady.Room(new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), TextAlignment = TextAlignment.Right }, "99+");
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
            count.Text = st.State != ShareState.Running || st.Connections <= 0 ? "" : st.Connections > 99 ? "99+" : st.Connections.ToString();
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
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var st = ShareManager.Status(s.Id).State;
        if (st == ShareState.Running) Add(L.T("Zatrzymaj"), () => ShareUi.Stop(s));
        else Add(L.T("Uruchom"), () => ShareUi.Start(s, details: true), st != ShareState.Starting ? null : L.T("właśnie się uruchamia"));
        Add(L.T("Adresy i dziennik połączeń…"), () => ShareUi.ShowDetails(s));
        cm.Items.Add(new Separator());
        Add(L.T("Otwórz folder"), () => NavigateRequested?.Invoke(s.Path));
        Add(L.T("Edytuj…"), () => ShareUi.Edit(s));
        Add(L.T("Usuń udostępnienie…"), () => ShareUi.Remove(s));
        cm.IsOpen = true;
    }
}
