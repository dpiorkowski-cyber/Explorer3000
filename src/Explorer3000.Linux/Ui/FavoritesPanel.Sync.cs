using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Dolne okienko panelu: zadania synchronizacji (uproszczony FreeFileSync). Kliknięcie w zadanie otwiera edycję,
/// ▶ po prawej uruchamia (z podglądem zmian). Kolejność zmienia się przeciąganiem, jak w ulubionych.
/// </summary>
public sealed partial class FavoritesPanel
{
    static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3CA55C"));
    /// <summary>▶ grupy (wszystkie zadania) - fioletowe, odróżnia się od ▶ pojedynczego zadania.</summary>
    static readonly IBrush GroupRunBrush = new SolidColorBrush(Color.Parse("#9B6BE0"));
    static readonly DataFormat<string> SyncReorderFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-sync-index");
    static readonly DataFormat<string> SyncGroupFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-sync-group");

    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Group}|{j.Mode}|{j.DescribeSchedules()}|{s?.LastRunUtc.Ticks}|{s?.Ok}";
    })) + "\n#groups\n" + string.Join("|", _cfg.SyncGroups) + "\n" + string.Join("|", _cfg.SyncGroupsCollapsed);

    Control BuildSyncHeader()
    {
        var head = new DockPanel { Margin = new Thickness(8, 6, 4, 4) };
        Button Small(string text, string tip)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 0, 8, 1), Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(b, tip);
            DockPanel.SetDock(b, Dock.Right);
            head.Children.Add(b);
            return b;
        }
        var add = Small("+", "Nowe zadanie albo import z FreeFileSync");
        add.Click += (_, _) => ShowAddMenu(add);
        Small("⚙", "Ustawienia synchronizacji (domyślne katalogi kopii)").Click += (_, _) => EditSyncSettings();
        Small("≡", "Historia synchronizacji: wszystkie uruchomienia z raportami").Click += (_, _) => SyncHistoryWindow.ShowSingle();
        Small("🗓", "Panel synchronizacji: zadania z harmonogramem, ostatnie i najbliższe uruchomienie").Click += (_, _) =>
            SyncPlanWindow.ShowSingle(() => _cfg.SyncJobs, RunBatch, j => EditJob(j), ShowAddMenu);

        // Kliknięcie w nazwę sekcji zwija ją do samego nagłówka na dole panelu.
        var toggle = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(toggle, "Zwiń / rozwiń");
        toggle.Children.Add(_syncChevron);
        toggle.Children.Add(Look.Text("Synchronizacja", 13, bold: true, muted: true));
        toggle.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            _cfg.SyncCollapsed = !_cfg.SyncCollapsed;
            ApplySyncLayout();
            ConfigChanged?.Invoke();
        };
        head.Children.Add(toggle);
        return head;
    }

    /// <summary>Grupy (zwijane nagłówki) na górze w kolejności z konfiguracji, pod nimi zadania bez grupy.</summary>
    void RebuildSync()
    {
        _syncRows.Children.Clear();
        foreach (var group in _cfg.SyncGroups)
        {
            bool open = !_cfg.SyncGroupsCollapsed.Contains(group);
            _syncRows.Children.Add(MakeGroupRow(group, open));
            if (!open) continue;
            for (int i = 0; i < _cfg.SyncJobs.Count; i++)
                if (_cfg.SyncJobs[i].Group == group) _syncRows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i, indent: 14));
        }
        for (int i = 0; i < _cfg.SyncJobs.Count; i++)
            if (_cfg.SyncJobs[i].Group == null) _syncRows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i, indent: 0));
        SyncPlanWindow.RefreshOpen();
        _syncRows.Children.Add(new TextBlock
        {
            Text = _cfg.SyncJobs.Count == 0
                ? "Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje zadania z FreeFileSync, a prawy klik na folderze → Dodaj do synchronizacji."
                : "Kliknięcie: edycja, ▶: synchronizacja",
            FontSize = 11,
            Foreground = Look.Muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(8, 4, 8, 6),
        });
    }

    /// <summary>Menu „+”: w nagłówku sekcji i w panelu synchronizacji (to samo).</summary>
    void ShowAddMenu(Control anchor)
    {
        var cm = new ContextMenu();
        var create = new MenuItem { Header = "Nowe zadanie…" };
        create.Click += (_, _) => EditJob(null);
        var import = new MenuItem { Header = "Importuj z FreeFileSync…" };
        import.Click += (_, _) => ImportFfs();
        var group = new MenuItem { Header = "Nowa grupa…" };
        group.Click += (_, _) => NewGroup(null);
        cm.Items.Add(create);
        cm.Items.Add(import);
        cm.Items.Add(new Separator());
        cm.Items.Add(group);
        cm.Open(anchor);
    }

    // ---------------- grupy

    static int? DraggedIndex(DragEventArgs e) => e.DataTransfer.TryGetValue(SyncReorderFormat) is { } s && int.TryParse(s, out var i) ? i : null;

    /// <summary>Nagłówek grupy: kliknięcie zwija i rozwija, upuszczenie zadania przenosi je do grupy.</summary>
    Border MakeGroupRow(string group, bool open)
    {
        var jobs = _cfg.SyncJobs.Where(j => j.Group == group).ToList();
        int scheduled = jobs.Count(j => j.IsScheduled);
        var dock = new DockPanel();
        var chevron = new TextBlock { Text = open ? "▾" : "▸", FontSize = 11, Width = 14, Foreground = Look.Muted, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = new TextBlock { Text = "📁", FontSize = 12, Margin = new Thickness(2, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var count = new TextBlock
        {
            Text = scheduled > 0 ? $"{jobs.Count} · ⏱{scheduled}" : jobs.Count.ToString(),
            FontSize = 11,
            Foreground = Look.Muted,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        // ▶ fioletowe - wszystkie zadania grupy po kolei (zielone ▶ przy zadaniu uruchamia jedno).
        var runAll = new Button
        {
            Content = "▶",
            FontSize = 14,
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(4, 0, 0, 0),
            Foreground = GroupRunBrush,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsEnabled = jobs.Count > 0,
        };
        ToolTip.SetTip(runAll, $"Synchronizuj wszystkie zadania z grupy ({jobs.Count}) po kolei");
        runAll.Click += (_, e) =>
        {
            e.Handled = true;
            RunBatch(jobs, $"grupę „{group}”");
        };
        DockPanel.SetDock(runAll, Dock.Right);
        dock.Children.Add(runAll);
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        dock.Children.Add(new TextBlock { Text = group, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 5, 4, 3),
            Margin = new Thickness(0, 2, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, $"{group}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")}"
            + (scheduled > 0 ? $", {scheduled} z harmonogramem" : "") + "\nKliknięcie: zwiń / rozwiń. Przeciągnij tu zadanie, aby dodać je do grupy.");
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        // Kliknięcie zwija i rozwija, przeciągnięcie zmienia kolejność grup.
        bool pressed = false;
        Point start = default;
        PointerPressedEventArgs? pressEvent = null;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowGroupMenu(row, group);
                return;
            }
            pressed = props.IsLeftButtonPressed;
            start = e.GetPosition(row);
            pressEvent = e;
        };
        row.PointerMoved += async (_, e) =>
        {
            if (!pressed || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || _cfg.SyncGroups.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            pressed = false;
            if (pressEvent == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SyncGroupFormat, group));
            try { await DragDrop.DoDragDropAsync(pressEvent, data, DragDropEffects.Move); }
            catch { }
            finally { pressEvent = null; }
        };
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || !pressed) return;
            pressed = false;
            e.Handled = true;
            if (!_cfg.SyncGroupsCollapsed.Remove(group)) _cfg.SyncGroupsCollapsed.Add(group);
            Rebuild();
            ConfigChanged?.Invoke();
        };

        // Upuszczenie zadania na nagłówek: zadanie trafia na koniec grupy.
        // Upuszczenie innej grupy: kreska nad albo pod nagłówkiem, jak przy zadaniach.
        DragDrop.SetAllowDrop(row, true);
        var basePadding = row.Padding;
        void Hide()
        {
            row.Background = Brushes.Transparent;
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
        }
        void Over(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.TryGetValue(SyncGroupFormat) is { } other)
            {
                e.Handled = true;
                int gFrom = _cfg.SyncGroups.IndexOf(other), gTo = _cfg.SyncGroups.IndexOf(group);
                if (gFrom < 0 || gFrom == gTo)
                {
                    e.DragEffects = DragDropEffects.None;
                    Hide();
                    return;
                }
                e.DragEffects = DragDropEffects.Move;
                bool up = gFrom > gTo;
                row.BorderBrush = Look.Accent;
                row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
                row.Padding = up
                    ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                    : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
                return;
            }
            if (DraggedIndex(e) is not int from) return;
            e.Handled = true;
            bool ok = from < _cfg.SyncJobs.Count && _cfg.SyncJobs[from].Group != group;
            e.DragEffects = ok ? DragDropEffects.Move : DragDropEffects.None;
            if (ok) row.Background = Look.Hover;
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Hide());
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            Hide();
            if (e.DataTransfer.TryGetValue(SyncGroupFormat) is { } other)
            {
                e.Handled = true;
                int gFrom = _cfg.SyncGroups.IndexOf(other), gTo = _cfg.SyncGroups.IndexOf(group);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => MoveGroup(gFrom, gTo));
                return;
            }
            if (DraggedIndex(e) is not int from || from >= _cfg.SyncJobs.Count) return;
            e.Handled = true;
            var job = _cfg.SyncJobs[from];
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SetGroup(job, group));
        });
        return row;
    }

    void ShowGroupMenu(Control anchor, string group)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        int index = _cfg.SyncGroups.IndexOf(group);
        var jobs = _cfg.SyncJobs.Where(j => j.Group == group).ToList();
        Add($"Synchronizuj wszystkie zadania z grupy ({jobs.Count})", () => RunBatch(jobs, $"grupę „{group}”"), jobs.Count > 0);
        cm.Items.Add(new Separator());
        Add("Nowe zadanie w tej grupie…", () => EditJob(null, group: group));
        cm.Items.Add(new Separator());
        Add("Zmień nazwę grupy…", () => RenameGroup(group));
        Add("Przesuń grupę wyżej", () => MoveGroup(index, index - 1), index > 0);
        Add("Przesuń grupę niżej", () => MoveGroup(index, index + 1), index < _cfg.SyncGroups.Count - 1);
        cm.Items.Add(new Separator());
        Add("Usuń grupę (zadania zostają)", () => DeleteGroup(group));
        cm.Open(anchor);
    }

    /// <summary>Pyta o nazwę grupy; null, gdy anulowano albo nazwa jest pusta lub zajęta.</summary>
    async Task<string?> AskGroupName(string title, string initial, string? except = null)
    {
        if (DialogOwner is not Window w) return null;
        var name = (await Dialogs.Input(w, title, "Nazwa grupy, np. „Moje katalogi”, „Na NAS”:", initial))?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (_cfg.SyncGroups.Any(g => g != except && g.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            App.Ops.Warn($"Grupa „{name}” już istnieje.");
            return null;
        }
        return name;
    }

    /// <summary>Nowa grupa; z menu zadania od razu przenosi do niej to zadanie.</summary>
    async void NewGroup(SyncJob? job)
    {
        if (await AskGroupName("Nowa grupa", "") is not { } name) return;
        _cfg.SyncGroups.Add(name);
        if (job != null) job.Group = name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void RenameGroup(string group)
    {
        if (await AskGroupName("Zmień nazwę grupy", group, except: group) is not { } name || name == group) return;
        _cfg.SyncGroups[_cfg.SyncGroups.IndexOf(group)] = name;
        foreach (var j in _cfg.SyncJobs.Where(j => j.Group == group)) j.Group = name;
        if (_cfg.SyncGroupsCollapsed.Remove(group)) _cfg.SyncGroupsCollapsed.Add(name);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void DeleteGroup(string group)
    {
        foreach (var j in _cfg.SyncJobs.Where(j => j.Group == group)) j.Group = null;
        _cfg.SyncGroups.Remove(group);
        _cfg.SyncGroupsCollapsed.Remove(group);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void MoveGroup(int from, int to)
    {
        if (from < 0 || to < 0 || from >= _cfg.SyncGroups.Count || to >= _cfg.SyncGroups.Count || from == to) return;
        var g = _cfg.SyncGroups[from];
        _cfg.SyncGroups.RemoveAt(from);
        _cfg.SyncGroups.Insert(to, g);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Przenosi zadanie do grupy (na jej koniec) albo poza grupy (null); rozwija grupę docelową.</summary>
    void SetGroup(SyncJob job, string? group)
    {
        if (job.Group == group) return;
        job.Group = group;
        _cfg.SyncJobs.Remove(job);
        _cfg.SyncJobs.Add(job);
        if (group != null) _cfg.SyncGroupsCollapsed.Remove(group);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Indeks sąsiedniego zadania w tej samej grupie (kolejność na liście), -1 gdy brak.</summary>
    int Neighbour(int index, int step)
    {
        var group = _cfg.SyncJobs[index].Group;
        for (int i = index + step; i >= 0 && i < _cfg.SyncJobs.Count; i += step)
            if (_cfg.SyncJobs[i].Group == group) return i;
        return -1;
    }

    Border MakeSyncRow(SyncJob job, int index, double indent)
    {
        var status = SyncRunner.LoadStatus(job);
        var dock = new DockPanel();
        var glyph = new TextBlock
        {
            Text = SyncRunner.ModeGlyph(job.Mode),
            FontSize = 15,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            Foreground = Look.Accent,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);

        // ▶ - uruchomienie (jak skrypty w ulubionych). Osobny przycisk, bo kliknięcie w wiersz otwiera edycję.
        var run = new Button
        {
            Content = "▶",
            FontSize = 14,
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = Look.Accent,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(run, "Synchronizuj (podgląd zmian przed startem)");
        run.Click += (_, e) =>
        {
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        DockPanel.SetDock(run, Dock.Right);
        dock.Children.Add(run);

        void Badge(string text, IBrush brush, string tip)
        {
            var t = new TextBlock { Text = text, FontSize = 11, Foreground = brush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(t, tip);
            DockPanel.SetDock(t, Dock.Right);
            dock.Children.Add(t);
        }
        if (status != null)
        {
            if (status.Ok) Badge("✓", OkBrush, "Ostatnio bez błędów");
            else Badge("!", Look.Alert, "Ostatnie uruchomienie: " + status.Summary);
        }
        // Zadanie z harmonogramem: zegar w kolorze akcentu i delikatne kropkowane podkreślenie nazwy.
        if (job.IsScheduled)
            Badge("⏱", Look.Accent, "Automatycznie: " + job.DescribeSchedules() + (job.NextRun(DateTime.Now) is { } next ? "\nNastępnie: " + SyncPlanRow.Relative(next) : ""));
        var label = new TextBlock { Text = job.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (job.IsScheduled)
            label.TextDecorations = new TextDecorationCollection
            {
                new TextDecoration
                {
                    Location = TextDecorationLocation.Underline,
                    Stroke = Look.AccentSoft,
                    StrokeThickness = 1,
                    StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 1, 2 },
                    StrokeOffset = 2,
                    StrokeOffsetUnit = TextDecorationUnit.Pixel,
                },
            };
        dock.Children.Add(label);

        var tip = new List<string> { $"{job.Name} - {SyncRunner.ModeName(job.Mode)}" + (job.Group != null ? $" (grupa „{job.Group}”)" : "") };
        tip.AddRange(job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(job.Mode)}  {p.Right}"));
        tip.Add(job.IsScheduled ? "Automatycznie: " + job.DescribeSchedules() : "Tylko ręcznie");
        if (status != null)
            tip.Add($"Ostatnio: {status.LastRunUtc.ToLocalTime():g}{(status.Scheduled ? " (z harmonogramu)" : "")} - {status.Summary}");
        tip.Add("Kliknięcie: edycja, ▶: synchronizacja");

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 4, 4, 4),
            Margin = new Thickness(indent, 0, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, string.Join("\n", tip));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;

        bool pressed = false;
        Point start = default;
        PointerPressedEventArgs? pressEvent = null;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowSyncMenu(row, job, index);
                return;
            }
            pressed = props.IsLeftButtonPressed;
            _pointerDown = pressed;
            start = e.GetPosition(row);
            pressEvent = e;
        };
        row.PointerMoved += async (_, e) =>
        {
            if (!pressed || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || (_cfg.SyncJobs.Count < 2 && _cfg.SyncGroups.Count == 0)) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            pressed = false; // to przeciąganie, nie kliknięcie
            _pointerDown = false;
            if (pressEvent == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SyncReorderFormat, index.ToString()));
            try { await DragDrop.DoDragDropAsync(pressEvent, data, DragDropEffects.Move); }
            catch { }
            finally { pressEvent = null; }
        };
        row.PointerReleased += (_, e) =>
        {
            _pointerDown = false;
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            EditJob(job);
        };
        AttachSyncReorder(row, index);
        return row;
    }

    /// <summary>Upuszczenie przeciąganego zadania: kreska nad wierszem (w górę) albo pod nim (w dół), jak w ulubionych.</summary>
    void AttachSyncReorder(Border row, int targetIndex)
    {
        DragDrop.SetAllowDrop(row, true);
        var basePadding = row.Padding;
        static int? From(DragEventArgs e) => e.DataTransfer.TryGetValue(SyncReorderFormat) is { } s && int.TryParse(s, out var i) ? i : null;
        void Hide()
        {
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
        }
        void Over(object? sender, DragEventArgs e)
        {
            if (From(e) is not int from)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            e.Handled = true;
            if (from == targetIndex)
            {
                e.DragEffects = DragDropEffects.None;
                Hide();
                return;
            }
            e.DragEffects = DragDropEffects.Move;
            bool up = from > targetIndex;
            row.BorderBrush = Look.Accent;
            row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            row.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Hide());
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            Hide();
            if (From(e) is not int from) return;
            e.Handled = true;
            if (from != targetIndex)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    // Upuszczone przy zadaniu z innej grupy - przechodzi do tej grupy.
                    if (from < _cfg.SyncJobs.Count && targetIndex < _cfg.SyncJobs.Count)
                        _cfg.SyncJobs[from].Group = _cfg.SyncJobs[targetIndex].Group;
                    MoveJob(from, targetIndex);
                });
        });
    }

    void ShowSyncMenu(Control anchor, SyncJob job, int index)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add("Synchronizuj (z podglądem)…", () => RunJob(job, skipPreview: false));
        Add("Synchronizuj od razu", () => RunJob(job, skipPreview: true));
        cm.Items.Add(new Separator());
        Add("Edytuj…", () => EditJob(job));
        Add("Pokaż log", () =>
        {
            var text = SyncRunner.ReadLog(job);
            if (text != null)
                new ReportWindow($"Log: {job.Name}", text, SyncRunner.LogFile(job)).Show();
        }, SyncRunner.HasLog(job));
        if (job.Pairs.Count > 0)
        {
            Add("Pokaż lewy folder", () => ShowInFolderRequested?.Invoke(job.Pairs[0].Left.TrimEnd('/') + "/"), Directory.Exists(job.Pairs[0].Left));
            Add("Pokaż prawy folder", () => ShowInFolderRequested?.Invoke(job.Pairs[0].Right.TrimEnd('/') + "/"), Directory.Exists(job.Pairs[0].Right));
        }
        int up = Neighbour(index, -1), down = Neighbour(index, 1);
        Add("Przesuń wyżej", () => MoveJob(index, up), up >= 0);
        Add("Przesuń niżej", () => MoveJob(index, down), down >= 0);

        var move = new MenuItem { Header = "Przenieś do grupy" };
        void Target(string header, Action action, bool isCurrent)
        {
            var mi = new MenuItem { Header = isCurrent ? "✓ " + header : header, IsEnabled = !isCurrent };
            mi.Click += (_, _) => action();
            move.Items.Add(mi);
        }
        Target("(bez grupy)", () => SetGroup(job, null), job.Group == null);
        foreach (var g in _cfg.SyncGroups) Target(g, () => SetGroup(job, g), job.Group == g);
        move.Items.Add(new Separator());
        Target("Nowa grupa…", () => NewGroup(job), false);
        cm.Items.Add(move);
        cm.Items.Add(new Separator());
        Add("Usuń zadanie", () => DeleteJob(job));
        cm.Open(anchor);
    }

    /// <summary>Otwarte okna synchronizacji (po id zadania) - drugie ▶ przy tym samym zadaniu tylko je pokazuje.</summary>
    readonly Dictionary<string, SyncRunWindow> _running = new();

    /// <summary>Okno synchronizacji nie blokuje programu: w trakcie analizy i kopiowania można dalej pracować.</summary>
    void RunJob(SyncJob job, bool skipPreview) => StartJob(job, skipPreview, inBatch: false);

    /// <summary>Uruchamia zadanie (albo pokazuje już otwarte okno tego zadania) i zwraca jego okno.</summary>
    SyncRunWindow StartJob(SyncJob job, bool skipPreview, bool inBatch)
    {
        if (_running.TryGetValue(job.Id, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return open;
        }
        var dlg = new SyncRunWindow(job, skipPreview) { AutoCloseOnSuccess = inBatch };
        _running[job.Id] = dlg;
        dlg.Closed += (_, _) =>
        {
            _running.Remove(job.Id);
            if (dlg.Result != null)
            {
                App.Ops.Status($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}");
                App.Ops.RefreshAfterExternalDrop();
            }
            Rebuild();
        };
        dlg.Show();
        return dlg;
    }

    bool _batchRunning;

    /// <summary>Okno nad którym otwierać pytania i edycję: aktywne (np. panel synchronizacji), inaczej główne.</summary>
    Window? DialogOwner =>
        (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            ?.Windows.FirstOrDefault(w => w.IsActive) ?? TopLevel.GetTopLevel(this) as Window;

    /// <summary>
    /// Uruchamia kilka zadań po kolei, bez podglądu (jak harmonogram). Okna zakończone bez błędów zamykają się
    /// same, a okna z błędem albo wstrzymane zabezpieczeniem zostają otwarte.
    /// </summary>
    async void RunBatch(IReadOnlyList<SyncJob> jobs, string what)
    {
        if (jobs.Count == 0) return;
        if (_batchRunning)
        {
            App.Ops.Warn("Kolejka zadań już trwa. Poczekaj, aż się skończy.");
            return;
        }
        if (jobs.Count == 1)
        {
            RunJob(jobs[0], skipPreview: false);
            return;
        }
        if (DialogOwner is not { } owner) return;
        bool deletes = jobs.Any(j => j.Mode is SyncMode.Mirror or SyncMode.TwoWay);
        if (!await Dialogs.Confirm(owner, "Synchronizacja",
                $"Uruchomić {what}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")} po kolei, bez podglądu zmian?\n\n"
                + string.Join("\n", jobs.Select(j => $"• {j.Name} ({SyncRunner.ModeName(j.Mode)})"))
                + (deletes ? "\n\nTryby lustrzany i obustronny usuwają pliki (do kosza). Zabezpieczenia działają jak w harmonogramie: para jest wstrzymywana, gdy źródło nie istnieje albo jedna strona jest nagle pusta." : ""),
                "Uruchom", "Anuluj"))
            return;

        _batchRunning = true;
        int i = 0;
        void Next()
        {
            if (i >= jobs.Count)
            {
                _batchRunning = false;
                App.Ops.Status($"Synchronizacja: zakończono {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")} ({what})");
                return;
            }
            var job = jobs[i++];
            if (_running.ContainsKey(job.Id))
            {
                Next(); // to zadanie ma już otwarte okno - nie czekamy na nie
                return;
            }
            App.Ops.Status($"Synchronizacja {i} z {jobs.Count}: {job.Name}");
            var dlg = StartJob(job, skipPreview: true, inBatch: true);
            // Następne zadanie dopiero po zamknięciu okna (udane zamyka się samo), żeby okna się nie nakładały.
            // Okno z błędem albo wstrzymane zostaje otwarte - wtedy kolejka idzie dalej od razu.
            bool done = false;
            void Go()
            {
                if (done) return;
                done = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(Next);
            }
            dlg.Finished += closesItself =>
            {
                if (!closesItself) Go();
            };
            dlg.Closed += (_, _) => Go();
        }
        Next();
    }

    /// <summary>Z menu folderu: kreator z tym folderem po lewej i podfolderem domyślnego katalogu kopii po prawej.</summary>
    public void AddSyncFor(string folder)
    {
        if (_cfg.SyncCollapsed)
        {
            _cfg.SyncCollapsed = false;
            ApplySyncLayout();
        }
        EditJob(SyncRunner.NewJobFor(folder, _cfg.SyncTargets), isNew: true);
    }

    async void EditJob(SyncJob? job, bool isNew = false, string? group = null)
    {
        if (DialogOwner is not Window w) return;
        isNew |= job == null;
        if (job == null && group != null) job = new SyncJob { Excludes = SyncJob.DefaultExcludes(), Group = group };
        var dlg = new SyncJobWindow(job, isNew, _cfg.SyncTargets);
        if (!await dlg.ShowDialog<bool>(w)) return;
        var result = dlg.Result;
        int i = isNew || job == null ? -1 : _cfg.SyncJobs.IndexOf(job);
        if (i >= 0) _cfg.SyncJobs[i] = result;
        else _cfg.SyncJobs.Add(result);
        try
        {
            SyncScheduler.Apply(result);
            if (result.IsScheduled) App.Ops.Status($"„{result.Name}”: {result.DescribeSchedules()}");
        }
        catch (Exception ex)
        {
            // Wycofanie w całości: część timerów mogła już powstać (zostałyby uruchamiane, a zadanie w configu
            // nie miałoby terminu - nie dałoby się ich zobaczyć ani usunąć z okna zadania).
            try { SyncScheduler.Remove(result); } catch { }
            result.Schedules.Clear();
            App.Ops.Warn("Nie udało się ustawić harmonogramu (zadanie zapisane bez terminów):\n" + ex.Message);
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void EditSyncSettings()
    {
        if (DialogOwner is not Window w) return;
        var dlg = new SyncSettingsWindow(_cfg.SyncTargets);
        if (!await dlg.ShowDialog<bool>(w)) return;
        _cfg.SyncTargets = dlg.Targets;
        ConfigChanged?.Invoke();
        App.Ops.Status(dlg.Targets.Count > 0 ? "Domyślne katalogi kopii: " + string.Join(", ", dlg.Targets) : "Bez domyślnych katalogów kopii");
    }

    async void DeleteJob(SyncJob job)
    {
        if (DialogOwner is not Window w) return;
        if (!await Dialogs.Confirm(w, "Synchronizacja", $"Usunąć zadanie „{job.Name}”?\n\nFoldery i pliki zostają nietknięte. Znika tylko zadanie (i jego wpis w harmonogramie).", "Usuń", "Anuluj"))
            return;
        try { SyncScheduler.Remove(job); } catch { }
        SyncRunner.Forget(job);
        _cfg.SyncJobs.Remove(job);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void MoveJob(int from, int to)
    {
        if (from < 0 || from >= _cfg.SyncJobs.Count || to < 0 || to >= _cfg.SyncJobs.Count || from == to) return;
        var j = _cfg.SyncJobs[from];
        _cfg.SyncJobs.RemoveAt(from);
        _cfg.SyncJobs.Insert(to, j);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void ImportFfs()
    {
        if (DialogOwner is not Window w) return;
        var files = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importuj zadania z FreeFileSync",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Konfiguracja FreeFileSync") { Patterns = new[] { "*.ffs_gui", "*.ffs_batch" } } },
        });
        var added = new List<string>();
        var notes = new List<string>();
        foreach (var path in files.Select(f => f.TryGetLocalPath()).Where(p => p != null).Cast<string>())
        {
            try
            {
                var imp = FfsImport.Load(path);
                bool dup = _cfg.SyncJobs.Any(j => j.Name.Equals(imp.Job.Name, StringComparison.OrdinalIgnoreCase) &&
                    j.Pairs.Count == imp.Job.Pairs.Count &&
                    j.Pairs.Zip(imp.Job.Pairs).All(p => PathUtil.SamePath(p.First.Left, p.Second.Left) && PathUtil.SamePath(p.First.Right, p.Second.Right)));
                if (dup)
                {
                    notes.Add($"{imp.Job.Name}: już jest na liście - pominięto.");
                    continue;
                }
                _cfg.SyncJobs.Add(imp.Job);
                added.Add($"{imp.Job.Name} ({SyncRunner.ModeName(imp.Job.Mode)})");
                notes.AddRange(imp.Warnings.Select(x => $"{imp.Job.Name}: {x}"));
            }
            catch (Exception ex)
            {
                notes.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        if (files.Count == 0) return;
        if (added.Count > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var msg = added.Count > 0 ? "Zaimportowano:\n" + string.Join("\n", added.Select(a => "• " + a)) : "Nic nie zaimportowano.";
        if (notes.Count > 0) msg += "\n\nUwagi:\n" + string.Join("\n", notes.Select(n => "• " + n));
        if (added.Count > 0) msg += "\n\n▶ przy zadaniu pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz po kliknięciu w zadanie.";
        await Dialogs.Info(w, "Import z FreeFileSync", msg);
    }
}
