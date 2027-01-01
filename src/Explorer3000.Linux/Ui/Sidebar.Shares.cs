using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Sekcja „Udostępnione”: foldery udostępnione w sieci lokalnej (<see cref="AppConfig.SharedFolders"/>) z kropką
/// stanu i liczbą połączonych. Klik: zatrzymane = uruchom, działające = szczegóły; prawy klik = menu.
/// </summary>
public sealed partial class Sidebar
{
    static readonly IBrush FailedBrush = Look.Error;
    static readonly IBrush StartingBrush = Look.Warning;

    void InitShares()
    {
        ShareUi.ListChanged += OnSharesChanged;
        ShareUi.LinksChanged += OnSharesChanged; // wiersz „Jednorazowe linki (N)”
        ShareUi.ListChanged += RefreshSystemServices; // np. po przejęciu udziału albo usunięciu udostępnienia
        SystemServices.Changed += OnSharesChanged;
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => SystemServices.RefreshAsync());
    }

    void OnSharesChanged() => Dispatcher.UIThread.Post(Rebuild);

    static void RefreshSystemServices() => _ = SystemServices.RefreshAsync();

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
        }
        foreach (var s in _cfg.SharedFolders) _rows.Children.Add(ShareRow(s));
        AddLinksRow();
        AddSystemServices();
    }

    /// <summary>Wiersz „Jednorazowe linki (N)” - tylko gdy są aktywne linki; klik = okno z listą i „Unieważnij”.</summary>
    void AddLinksRow()
    {
        int n = ShareLinks.Active.Count;
        if (n == 0) return;
        var row = MakeRow(1, L.T($"Jednorazowe linki ({n})"), Look.Symbol(Look.Sym.Globe, 15, Look.Muted), null, null,
            L.T("Aktywne jednorazowe linki do plików i folderów\nKliknięcie: lista z „Unieważnij”"));
        OnLeft(row, () => ShareUi.ShowLinks(null));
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
        void Toggle(bool v)
        {
            _cfg.SidebarSystemSharesExpanded = v;
            if (v) RefreshSystemServices();
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var group = MakeRow(1, L.T("Z systemu"), Look.Symbol(Look.Sym.Settings, 15, Look.Muted), open, Toggle,
            L.T("Udziały i serwery plików ustawione w systemie poza Explorer3000 (SMB, FTP, SSH, NFS)\nPrawy klik: odśwież"));
        OnLeft(group, () => Toggle(!open));
        OnRight(group, () =>
        {
            var cm = new ContextMenu();
            var mi = new MenuItem { Header = L.T("Odśwież") };
            mi.Click += (_, _) => RefreshSystemServices();
            cm.Items.Add(mi);
            cm.Open(group);
        });
        _rows.Children.Add(group);
        if (!open) return;
        foreach (var s in list) _rows.Children.Add(SystemServiceRow(s));
    }

    static char ServiceSymbol(SystemService s) => s.Kind switch
    {
        SystemServiceKind.Smb => Look.Sym.FolderPeople,
        SystemServiceKind.Ssh => Look.Sym.Console,
        SystemServiceKind.Nfs => Look.Sym.Folder,
        _ => Look.Sym.FolderGlobe,
    };

    Border SystemServiceRow(SystemService s)
    {
        var text = s.Kind is SystemServiceKind.Smb or SystemServiceKind.Nfs ? s.Name : $"{s.Name} · {s.Port}";
        var row = MakeRow(2, text, Look.Symbol(ServiceSymbol(s), 15, Look.Muted), null, null, SystemServices.Tooltip(s));
        var dock = (DockPanel)row.Child!;
        var label = (TextBlock)dock.Children[^1];
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.Fill = s.Running == true ? ConnectedBrush : Brushes.Transparent;
        dot.Stroke = s.Running == true ? ConnectedBrush : Look.Muted;
        if (s.Running != true) label.Opacity = 0.75;
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot);
        if (s.Warnings.Count > 0)
        {
            // Uwaga o bezpieczeństwie (np. hasła jawnym tekstem): pomarańczowy znak przy nazwie, treść w podpowiedzi.
            var warn = new TextBlock { Text = "⚠", FontSize = 12, Foreground = StartingBrush, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(warn, Dock.Right);
            dock.Children.Insert(dock.Children.Count - 1, warn);
        }
        bool folder = s.Path != null && FolderProbe.Exists(s.Path);
        OnLeft(row, () =>
        {
            if (folder) NavigateRequested?.Invoke(s.Path!);
            else ShareUi.ShowSystemDetails(s);
        });
        OnRight(row, () => ShowSystemServiceMenu(row, s, folder));
        return row;
    }

    void ShowSystemServiceMenu(Control anchor, SystemService s, bool folder)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (folder) Add(L.T("Otwórz folder"), () => NavigateRequested?.Invoke(s.Path!));
        Add(L.T("Szczegóły i adresy…"), () => ShareUi.ShowSystemDetails(s));
        var addresses = SystemServices.Addresses(s);
        Add(L.T("Kopiuj adres"), () => Copy(addresses[0], L.T($"Skopiowano: {addresses[0]}")), addresses.Count > 0 ? null : L.T("nie znam adresu tej usługi"));
        Add(L.T("Kopiuj komendę zapory"), () => Copy(ShareUi.ServiceFirewallCommand(s), L.T("Skopiowano komendę zapory")));
        if (s.Adoptable || SystemServices.CanToggle(s)) cm.Items.Add(new Separator());
        if (s.Adoptable) Add(L.T("Przejmij do Explorer3000…"), () => ShareUi.Adopt(s), s.Path != null ? null : L.T("nie ma folderu"));
        if (SystemServices.CanToggle(s))
        {
            if (s.Running == true) Add(L.T("Zatrzymaj usługę…"), () => ShareUi.SetServiceRunning(s, run: false));
            else Add(L.T("Uruchom usługę"), () => ShareUi.SetServiceRunning(s, run: true));
        }
        cm.Open(anchor);
    }

    async void Copy(string text, string status)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clip) return;
        await clip.SetTextAsync(text);
        App.Ops.Status(status);
    }

    Border ShareRow(SharedFolder s)
    {
        var row = MakeRow(1, s.Name, Look.Symbol(Look.Sym.FolderPeople), null, null);
        var dock = (DockPanel)row.Child!;
        var label = (TextBlock)dock.Children[^1];
        var dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, StrokeThickness = 1.2, Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Right);
        dock.Children.Insert(dock.Children.Count - 1, dot);
        // Miejsce na liczbę połączonych zajęte zawsze: ktoś się łączy, a nazwa udziału nie zmienia szerokości.
        var count = Steady.Room(new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Foreground = Look.Muted, TextAlignment = TextAlignment.Right }, "99+");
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
            count.Text = st.State != ShareState.Running || st.Connections <= 0 ? "" : st.Connections > 99 ? "99+" : st.Connections.ToString();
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
        cm.Open(anchor);
    }
}
