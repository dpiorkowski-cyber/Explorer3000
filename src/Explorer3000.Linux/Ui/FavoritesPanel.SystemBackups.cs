using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kategoria „Z systemu” pod zadaniami synchronizacji (D31): timery systemd ustawione poza programem, które
/// wyglądają na kopie zapasowe. Tylko podgląd - kliknięcie otwiera stan i dziennik, bez edycji i wyłączania.
/// </summary>
public sealed partial class FavoritesPanel
{
    bool _systemBackupsWatched;
    DispatcherTimer? _systemBackupsTimer;
    string _systemBackupsShown = "";

    void AddSystemBackupRows()
    {
        if (!OperatingSystem.IsLinux()) return;
        if (!_systemBackupsWatched)
        {
            _systemBackupsWatched = true;
            SystemBackups.Changed += OnSystemBackupsChanged;
            // Terminy i wyniki zmieniają się z czasem (timer systemowy działa bez programu).
            _systemBackupsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _systemBackupsTimer.Tick += (_, _) => SystemBackups.Refresh();
            _systemBackupsTimer.Start();
        }
        SystemBackups.Refresh();
        _systemBackupsShown = SystemBackups.Signature;
        var timers = SystemBackups.Current;
        if (timers.Count == 0) return;
        bool collapsed = _cfg.SyncSystemCollapsed;
        _syncRows.Children.Add(MakeSystemCategoryRow(timers, collapsed));
        if (collapsed) return;
        foreach (var t in timers) _syncRows.Children.Add(MakeSystemTimerRow(t));
    }

    void OnSystemBackupsChanged()
    {
        if (SystemBackups.Signature == _systemBackupsShown) return;
        if (_pointerDown) _rebuildAfterClick = true;
        else RebuildSync();
    }

    Border MakeSystemCategoryRow(IReadOnlyList<SystemTimer> timers, bool collapsed)
    {
        var dock = new DockPanel();
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 11, Width = 14, Foreground = Look.Muted, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = Look.Symbol(Look.Sym.Server, 15, Look.Muted);
        icon.Margin = new Thickness(0, 0, 8, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        int errors = timers.Count(t => t.StatusKey == "ERR");
        var count = new TextBlock
        {
            Text = errors > 0 ? $"{timers.Count} · !{errors}" : timers.Count.ToString(),
            FontSize = 11,
            Foreground = errors > 0 ? Look.Alert : Look.Muted,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        dock.Children.Add(new TextBlock { Text = L.T("Z systemu"), FontWeight = FontWeight.SemiBold, Foreground = Look.Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 5, 4, 3),
            Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, L.T("Kopie zapasowe ustawione w systemie (timery systemd), np. rclone, restic, borg, snapper. Tylko podgląd: Explorer3000 ich nie zmienia ani nie wyłącza.\nKliknięcie: zwiń / rozwiń."));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                var cm = new ContextMenu();
                var toggle = new MenuItem { Header = collapsed ? L.T("Rozwiń") : L.T("Zwiń") };
                toggle.Click += (_, _) => ToggleSystemCategory();
                var refresh = new MenuItem { Header = L.T("Odśwież") };
                refresh.Click += (_, _) => SystemBackups.Refresh(TimeSpan.Zero);
                cm.Items.Add(toggle);
                cm.Items.Add(refresh);
                cm.Open(row);
            }
        };
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            ToggleSystemCategory();
        };
        return row;
    }

    void ToggleSystemCategory()
    {
        _cfg.SyncSystemCollapsed = !_cfg.SyncSystemCollapsed;
        RebuildSync();
        ConfigChanged?.Invoke();
    }

    Border MakeSystemTimerRow(SystemTimer t)
    {
        var dock = new DockPanel();
        var glyph = Look.Symbol(Look.Sym.Clock, 14, Look.Muted);
        glyph.Width = 16;
        glyph.Margin = new Thickness(4, 0, 8, 0);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);

        void Badge(string text, IBrush brush)
        {
            var b = new TextBlock { Text = text, FontSize = 11, Foreground = brush, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(b, Dock.Right);
            dock.Children.Add(b);
        }
        switch (t.StatusKey)
        {
            case "OK": Badge("✓", OkBrush); break;
            case "ERR": Badge("!", Look.Alert); break;
            case "RUN": Badge(L.T("trwa"), Look.Accent); break;
        }
        Badge(t.User ? L.T("użytk.") : L.T("system"), Look.Muted);
        dock.Children.Add(new TextBlock { Text = t.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + Indent, 4, 4, 4),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, SystemBackupWindow.Describe(t) + "\n" + L.T("Kliknięcie: stan i dziennik"));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            ShowSystemTimerMenu(row, t);
        };
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            SystemBackupWindow.ShowFor(t);
        };
        return row;
    }

    void ShowSystemTimerMenu(Control anchor, SystemTimer t)
    {
        var cm = new ContextMenu();
        var journal = new MenuItem { Header = L.T("Dziennik…") };
        journal.Click += (_, _) => SystemBackupWindow.ShowFor(t);
        cm.Items.Add(journal);
        if (t.User)
        {
            var run = new MenuItem { Header = L.T("Uruchom teraz"), IsEnabled = t.StatusKey != "RUN" };
            run.Click += async (_, _) =>
            {
                if (await SystemBackups.StartUser(t) is { } err) App.Ops.Warn(L.T($"Nie udało się uruchomić {t.Service}:\n{err}"));
                else App.Ops.Status(L.T($"Uruchomiono {t.Service}"));
                SystemBackups.Refresh(TimeSpan.Zero);
            };
            cm.Items.Add(run);
        }
        else
        {
            var copy = new MenuItem { Header = L.T("Kopiuj polecenie uruchomienia (sudo)") };
            copy.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(SystemTimers.StartCommand(t));
                App.Ops.Status(L.T($"Skopiowano: {SystemTimers.StartCommand(t)}"));
            };
            cm.Items.Add(copy);
        }
        cm.Items.Add(new Separator());
        var refresh = new MenuItem { Header = L.T("Odśwież") };
        refresh.Click += (_, _) => SystemBackups.Refresh(TimeSpan.Zero);
        cm.Items.Add(refresh);
        cm.Open(anchor);
    }
}
