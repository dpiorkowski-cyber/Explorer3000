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
/// ▶ po prawej uruchamia (z podglądem zmian). Grupy i podgrupy działają jak w ulubionych (wspólny GroupTree).
/// </summary>
public sealed partial class FavoritesPanel
{
    static readonly IBrush OkBrush = Look.Ok;
    /// <summary>▶ grupy (wszystkie zadania) - fioletowe, odróżnia się od ▶ pojedynczego zadania.</summary>
    static readonly IBrush GroupRunBrush = Look.GroupRun;
    /// <summary>Przeciągany wiersz synchronizacji (tylko w aplikacji): "j:indeks" (zadanie w _cfg.SyncJobs) albo "g:ścieżka grupy".</summary>
    static readonly DataFormat<string> SyncReorderFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-sync-drag");

    /// <summary>Drzewo grup zadań - lekki obiekt nad konfiguracją, tworzony przy każdym użyciu.</summary>
    GroupTree<SyncJob> SyncTree => Trees.Sync(_cfg);

    /// <summary>Ścieżka grupy do pokazania („Kopie › Dyski USB”), tak samo w panelu i w podpowiedziach.</summary>
    static string SyncGroupText(string path) => path.Replace("/", " › ");

    /// <summary>Podpis upuszczenia zadania do grupy (całe zdanie - po angielsku inny szyk).</summary>
    static string SyncMoveText(string group) => group.Length == 0
        ? L.T("Przenieś bez grupy")
        : L.T($"Przenieś do „{GroupTree<SyncJob>.LeafOf(group)}”");

    /// <summary>Podpis upuszczenia grupy do grupy (<paramref name="subgroup"/>: na nagłówek grupy - zostaje jej podgrupą).</summary>
    static string SyncMoveGroupText(string group, bool subgroup = false) => group.Length == 0
        ? L.T("Przenieś grupę na najwyższy poziom")
        : subgroup
            ? L.T($"Zrób podgrupę w „{GroupTree<SyncJob>.LeafOf(group)}”")
            : L.T($"Przenieś grupę do „{GroupTree<SyncJob>.LeafOf(group)}”");

    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Group}|{j.Mode}|{j.DescribeSchedules()}|{s?.LastRunUtc.Ticks}|{s?.Ok}|{SyncFreshness.IsStale(j, s, DateTime.UtcNow)}";
    })) + "\n#groups\n" + string.Join("|", _cfg.SyncGroups) + "\n" + string.Join("|", _cfg.SyncGroupsCollapsed);

    /// <summary>„Zwiń / rozwiń wszystkie grupy” w nagłówku (zawsze widoczne - stała szerokość rzędu ikon).</summary>
    readonly List<Control> _syncGroupIcons = new();

    /// <summary>Rząd ikon nagłówka - jego szerokość to najmniejsza szerokość panelu (<see cref="RequiredWidth"/>).</summary>
    StackPanel? _syncIcons;

    /// <summary>
    /// Najmniejsza szerokość panelu: cały rząd ikon nagłówka Synchronizacji (plus marginesy karty), żeby przy
    /// zwężaniu nic nie wchodziło na siebie. Podziałka paska nie pozwala zejść niżej.
    /// </summary>
    public double RequiredWidth
    {
        get
        {
            if (_syncIcons == null) return 150;
            _syncIcons.Measure(Size.Infinity);
            return Math.Ceiling(_syncIcons.DesiredSize.Width + 40);
        }
    }

    Control BuildSyncHeader()
    {
        // Dwie linie (dużo ikon, wąski panel): najpierw nazwa sekcji, pod nią ikony.
        var head = new StackPanel { Margin = new Thickness(8, 6, 4, 4) };
        var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        _syncIcons = icons;
        // Ikony Fluent jak w wersji Windows.
        Button Small(char symbol, string tip)
        {
            var b = new Button { Content = Look.Symbol(symbol, 15), Padding = new Thickness(8, 1, 8, 1), Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(b, tip);
            return b;
        }
        // Od lewej: grupy (rozwiń, zwiń), panel, historia, ustawienia, nowa grupa tuż obok „+”.
        var expandAll = Sidebar.HeaderIcon(Look.Sym.ExpandAll, L.T("Rozwiń wszystkie grupy"), () => SetAllSyncGroups(false));
        var collapseAll = Sidebar.HeaderIcon(Look.Sym.CollapseAll, L.T("Zwiń wszystkie grupy"), () => SetAllSyncGroups(true));
        var newGroup = Sidebar.HeaderIcon(Look.Sym.FolderAdd, L.T("Nowa grupa…"), () => _ = NewSyncGroup(""));
        _syncGroupIcons.Add(expandAll);
        _syncGroupIcons.Add(collapseAll);
        var plan = Small(Look.Sym.CalendarClock, L.T("Panel synchronizacji: zadania z harmonogramem, ostatnie i najbliższe uruchomienie"));
        plan.Click += (_, _) => SyncPlanWindow.ShowSingle(() => _cfg.SyncJobs, RunBatch, j => EditJob(j), ShowAddMenu);
        var history = Small(Look.Sym.History, L.T("Historia synchronizacji: wszystkie uruchomienia z raportami"));
        history.Click += (_, _) => SyncHistoryWindow.ShowSingle();
        var settings = Small(Look.Sym.Settings, L.T("Ustawienia synchronizacji (domyślne katalogi kopii)"));
        settings.Click += (_, _) => EditSyncSettings();
        var add = Small(Look.Sym.Add, L.T("Nowe zadanie albo import z FreeFileSync"));
        add.Click += (_, _) => ShowAddMenu(add);
        newGroup.Margin = new Thickness(0, 0, 4, 0);
        foreach (var c in new Control[] { expandAll, collapseAll, plan, history, settings, newGroup, add }) icons.Children.Add(c);

        // Kliknięcie w nazwę sekcji zwija ją do samego nagłówka na dole panelu.
        var toggle = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(toggle, L.T("Zwiń / rozwiń"));
        toggle.Children.Add(_syncChevron);
        toggle.Children.Add(Look.Text(L.T("Synchronizacja"), 13, bold: true, muted: true));
        toggle.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            _cfg.SyncCollapsed = !_cfg.SyncCollapsed;
            ApplySyncLayout();
            ConfigChanged?.Invoke();
        };
        head.Children.Add(toggle);
        head.Children.Add(icons);

        // Ramka nagłówka: upuszczenie zadania albo grupy = najwyższy poziom (jak nagłówek „Ulubione”).
        var frame = new Border { Child = head, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        frame.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(frame).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            var cm = new ContextMenu();
            var mi = new MenuItem { Header = L.T("Nowa grupa…") };
            mi.Click += (_, _) => _ = NewSyncGroup("");
            cm.Items.Add(mi);
            cm.Open(frame);
        };
        AttachSyncDrop(frame, SyncHeaderDrop);
        return frame;
    }

    /// <summary>Najpierw grupy (z podgrupami i zadaniami), potem zadania bez grupy - jak w ulubionych.</summary>
    void RebuildSync()
    {
        _syncRows.Children.Clear();
        var tree = SyncTree;
        void AddNode(GroupNode<SyncJob> node, int depth)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = tree.IsCollapsed(g.Path);
                _syncRows.Children.Add(MakeSyncGroupRow(g, node.Groups, depth, collapsed));
                if (!collapsed) AddNode(g, depth + 1);
            }
            for (int i = 0; i < node.Items.Count; i++)
                _syncRows.Children.Add(MakeSyncRow(node.Items[i], node.Path, i + 1 < node.Items.Count ? node.Items[i + 1] : null, depth));
        }
        AddNode(tree.Build(), 0);
        AddSystemBackupRows(); // „Z systemu”: timery kopii spoza programu (tylko podgląd)
        SyncPlanWindow.RefreshOpen();
        // Pole pod listą: upuszczenie = koniec listy bez grupy / grupa na najwyższy poziom.
        var zone = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = 40,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 4, 8, 6),
            Child = new TextBlock
            {
                Text = _cfg.SyncJobs.Count == 0
                    ? L.T("Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje zadania z FreeFileSync, a prawy klik na folderze → Dodaj do synchronizacji.")
                    : L.T("Kliknięcie: edycja, ▶: synchronizacja"),
                FontSize = 11,
                Foreground = Look.Muted,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        AttachSyncDrop(zone, SyncEndDrop);
        _syncRows.Children.Add(zone);
    }

    /// <summary>Menu „+”: w nagłówku sekcji i w panelu synchronizacji (to samo).</summary>
    void ShowAddMenu(Control anchor)
    {
        var cm = new ContextMenu();
        var create = new MenuItem { Header = L.T("Nowe zadanie…") };
        create.Click += (_, _) => EditJob(null);
        var import = new MenuItem { Header = L.T("Importuj z FreeFileSync…") };
        import.Click += (_, _) => ImportFfs();
        var group = new MenuItem { Header = L.T("Nowa grupa…") };
        group.Click += (_, _) => _ = NewSyncGroup("");
        cm.Items.Add(create);
        cm.Items.Add(import);
        cm.Items.Add(new Separator());
        cm.Items.Add(group);
        cm.Open(anchor);
    }

    // ---------------- grupy

    /// <summary>
    /// Nagłówek grupy: kliknięcie zwija i rozwija, prawy klik - menu, przeciąganie przestawia grupę.
    /// ▶ uruchamia wszystkie zadania grupy razem z podgrupami (w kolejności wyświetlania).
    /// </summary>
    Border MakeSyncGroupRow(GroupNode<SyncJob> g, List<GroupNode<SyncJob>> siblings, int depth, bool collapsed)
    {
        var jobs = g.AllItems.ToList();
        int scheduled = jobs.Count(j => j.IsScheduled);
        var dock = new DockPanel();
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 11, Width = 14, Foreground = Look.Muted, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = Look.Icon(Look.FolderGeo, Look.Accent);
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var count = new TextBlock
        {
            Text = jobs.Count.ToString(),
            FontSize = 11,
            Foreground = Look.Muted,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (scheduled > 0)
        {
            count.Inlines = new Avalonia.Controls.Documents.InlineCollection
            {
                new Avalonia.Controls.Documents.Run($"{jobs.Count} · "),
                new Avalonia.Controls.Documents.Run(Look.Sym.Clock.ToString()) { FontFamily = Look.SymbolFont },
                new Avalonia.Controls.Documents.Run(scheduled.ToString()),
            };
        }
        // ▶ fioletowe - wszystkie zadania grupy i podgrup po kolei (zielone ▶ przy zadaniu uruchamia jedno).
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
        ToolTip.SetTip(runAll, L.T($"Synchronizuj wszystkie zadania z grupy ({jobs.Count}) po kolei"));
        runAll.Click += (_, e) =>
        {
            e.Handled = true;
            RunBatch(jobs, L.T($"grupę „{SyncGroupText(g.Path)}”"));
        };
        DockPanel.SetDock(runAll, Dock.Right);
        dock.Children.Add(runAll);
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        dock.Children.Add(new TextBlock { Text = g.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 5, 4, 3),
            Margin = new Thickness(0, 2, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, $"{SyncGroupText(g.Path)}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")}"
            + (scheduled > 0 ? L.T($", {scheduled} z harmonogramem") : "")
            + L.T("\nKliknięcie: zwiń / rozwiń. Przeciągnij tu zadanie albo grupę, aby włożyć je do grupy."));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        AttachSyncDrag(row, "g:" + g.Path, () => ToggleSyncGroup(g.Path), () => ShowSyncGroupMenu(row, g, siblings, collapsed));
        AttachSyncDrop(row, (d, y, h) => SyncGroupDrop(g.Path, d, y, h));
        return row;
    }

    void ShowSyncGroupMenu(Control anchor, GroupNode<SyncJob> g, List<GroupNode<SyncJob>> siblings, bool collapsed)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var jobs = g.AllItems.ToList();
        Add(L.T($"Synchronizuj wszystkie zadania z grupy ({jobs.Count})"), () => RunBatch(jobs, L.T($"grupę „{SyncGroupText(g.Path)}”")), jobs.Count > 0);
        cm.Items.Add(new Separator());
        Add(L.T("Nowe zadanie w tej grupie…"), () => EditJob(null, group: g.Path));
        cm.Items.Add(new Separator());
        Add(collapsed ? L.T("Rozwiń") : L.T("Zwiń"), () => ToggleSyncGroup(g.Path));
        Add(L.T("Nowa podgrupa…"), () => _ = NewSyncGroup(g.Path));
        Add(L.T("Zmień nazwę…"), () => RenameSyncGroup(g.Path));
        // Przesuwanie wśród grup tego samego poziomu (przeciąganie robi to samo).
        int at = siblings.IndexOf(g);
        Add(L.T("Przesuń grupę wyżej"), () => PlaceSyncGroup(g.Path, siblings[at - 1].Path, after: false), at > 0);
        Add(L.T("Przesuń grupę niżej"), () => PlaceSyncGroup(g.Path, siblings[at + 1].Path, after: true), at >= 0 && at < siblings.Count - 1);
        cm.Items.Add(new Separator());
        Add(g.Total > 0 ? L.T("Usuń grupę (zadania zostają)") : L.T("Usuń grupę"), () => DeleteSyncGroup(g.Path));
        cm.Open(anchor);
    }

    void PlaceSyncGroup(string path, string target, bool after)
    {
        if (SyncTree.PlaceGroup(path, target, after)) Changed();
    }

    void ToggleSyncGroup(string path)
    {
        var tree = SyncTree;
        tree.SetCollapsed(path, !tree.IsCollapsed(path));
        Changed();
    }

    void SetAllSyncGroups(bool collapsed)
    {
        SyncTree.SetAllCollapsed(collapsed);
        Changed();
    }

    /// <summary>Nazwa grupy bez „/” (to separator podgrup); null = anulowano. Okno nad aktywnym (np. panelem synchronizacji).</summary>
    async Task<string?> AskSyncGroupName(string title, string current)
    {
        if (DialogOwner is not Window w) return null;
        while (true)
        {
            var name = (await Dialogs.Input(w, title, L.T("Nazwa grupy, np. „Moje katalogi”, „Na NAS”:"), current))?.Trim();
            if (string.IsNullOrEmpty(name)) return null;
            if (!name.Contains('/') && !name.Contains('\\')) return name;
            await Dialogs.Info(w, "Explorer3000", L.T("Nazwa grupy nie może zawierać znaków / ani \\.\nPodgrupę zrobisz z menu grupy albo przeciągając grupę na grupę."));
            current = name.Replace("/", " ").Replace("\\", " ");
        }
    }

    /// <summary>Pyta o nazwę i tworzy grupę w <paramref name="parent"/> ("" = najwyższy poziom); zwraca jej ścieżkę albo null.</summary>
    async Task<string?> NewSyncGroup(string parent)
    {
        var name = await AskSyncGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "");
        if (name == null) return null;
        var path = parent.Length == 0 ? name : parent + "/" + name;
        if (!SyncTree.AddGroup(path))
        {
            App.Ops.Warn(L.T($"Grupa „{name}” już tu jest."));
            return null;
        }
        Changed();
        return _cfg.SyncGroups.FirstOrDefault(x => x.Equals(path, StringComparison.CurrentCultureIgnoreCase)) ?? path;
    }

    /// <summary>Zmiana nazwy w obrębie rodzica; nazwa zajęta = pytanie o połączenie grup (jak w ulubionych).</summary>
    async void RenameSyncGroup(string path)
    {
        var leaf = GroupTree<SyncJob>.LeafOf(path);
        var name = await AskSyncGroupName(L.T("Zmień nazwę grupy"), leaf);
        if (name == null || name == leaf) return;
        var parent = GroupTree<SyncJob>.ParentOf(path);
        var to = parent.Length == 0 ? name : parent + "/" + name;
        var tree = SyncTree;
        bool exists = !to.Equals(path, StringComparison.CurrentCultureIgnoreCase) && tree.HasGroup(to);
        if (exists && (DialogOwner is not Window w ||
                       !await Dialogs.Confirm(w, L.T("Synchronizacja"), L.T($"Grupa „{name}” już tu jest. Połączyć obie grupy?"), L.T("Połącz grupy"), L.T("Anuluj"))))
            return;
        if (tree.RenameGroup(path, to)) Changed();
    }

    /// <summary>Usuwa grupę; zadania i podgrupy przechodzą poziom wyżej (zadania zostają, harmonogram też).</summary>
    void DeleteSyncGroup(string path)
    {
        SyncTree.DeleteGroup(path);
        var parent = GroupTree<SyncJob>.ParentOf(path);
        var leaf = GroupTree<SyncJob>.LeafOf(path);
        App.Ops.Status(parent.Length == 0
            ? L.T($"Usunięto grupę „{leaf}” - jej zadania są teraz bez grupy")
            : L.T($"Usunięto grupę „{leaf}” - jej zawartość przeszła do „{GroupTree<SyncJob>.LeafOf(parent)}”"));
        Changed();
    }

    /// <summary>„Przenieś do grupy ▸”: wszystkie grupy w kolejności drzewa, wcięte według poziomu.</summary>
    MenuItem SyncMoveToGroupMenu(SyncJob job)
    {
        var menu = new MenuItem { Header = L.T("Przenieś do grupy") };
        var current = job.Group ?? "";
        void Item(string header, string group, int depth)
        {
            bool isCurrent = current.Equals(group, StringComparison.CurrentCultureIgnoreCase);
            // TextBlock, nie tekst: „_” w nazwie grupy nie może zostać skrótem klawiszowym.
            var mi = new MenuItem
            {
                Header = new TextBlock { Text = isCurrent ? "✓ " + header : header, Margin = new Thickness(12 * depth, 0, 0, 0) },
                IsEnabled = !isCurrent,
            };
            mi.Click += (_, _) =>
            {
                if (SyncTree.MoveItem(job, group)) Changed();
            };
            menu.Items.Add(mi);
        }
        Item(L.T("Bez grupy"), "", 0);
        var root = SyncTree.Build();
        if (root.Groups.Count > 0) menu.Items.Add(new Separator());
        void AddNode(GroupNode<SyncJob> node, int depth)
        {
            foreach (var g in node.Groups)
            {
                Item(g.Name, g.Path, depth);
                AddNode(g, depth + 1);
            }
        }
        AddNode(root, 0);
        menu.Items.Add(new Separator());
        var create = new MenuItem { Header = L.T("Nowa grupa…") };
        create.Click += async (_, _) =>
        {
            if (await NewSyncGroup("") is string g && SyncTree.MoveItem(job, g)) Changed();
        };
        menu.Items.Add(create);
        return menu;
    }

    Border MakeSyncRow(SyncJob job, string group, SyncJob? next, int depth)
    {
        var status = SyncRunner.LoadStatus(job);
        var dock = new DockPanel();
        var glyph = new TextBlock
        {
            Text = job.IsFolders ? SyncRunner.ModeGlyph(job.Mode) : SyncBackups.KindGlyph(job.Kind),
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
        ToolTip.SetTip(run, L.T("Synchronizuj (podgląd zmian przed startem)"));
        run.Click += (_, e) =>
        {
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        DockPanel.SetDock(run, Dock.Right);
        dock.Children.Add(run);

        void Badge(string text, IBrush brush, string tip, bool symbol = false)
        {
            var t = new TextBlock { Text = text, FontSize = symbol ? 13 : 11, Foreground = brush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (symbol) t.FontFamily = Look.SymbolFont;
            ToolTip.SetTip(t, tip);
            DockPanel.SetDock(t, Dock.Right);
            dock.Children.Add(t);
        }
        if (SyncFreshness.IsStale(job, status, DateTime.UtcNow))
            Badge("⚠", Look.Held, SyncFreshness.LastSuccessUtc(status) is { } okAt
                ? L.T($"Kopia nieaktualna: ostatni sukces {SyncFreshness.Ago(okAt, DateTime.UtcNow)}")
                : L.T("Kopia nieaktualna: jeszcze ani jednego udanego przebiegu"));
        else if (job.IsScheduled && SyncFreshness.NeedsFirstPreview(status))
            Badge("!", Look.Held, SyncFreshness.FirstPreviewMessage);
        else if (status != null)
        {
            if (status.Ok) Badge("✓", OkBrush, L.T("Ostatnio bez błędów"));
            else Badge("!", Look.Alert, L.T("Ostatnie uruchomienie: ") + status.Summary);
        }
        // Zadanie z harmonogramem: zegar w kolorze akcentu i delikatne kropkowane podkreślenie nazwy.
        if (job.IsScheduled)
            Badge(Look.Sym.Clock.ToString(), Look.Accent, L.T($"Automatycznie: {job.DescribeSchedules()}") + (job.NextRun(DateTime.Now) is { } nextRun ? "\n" + L.T($"Następnie: {SyncPlanRow.Relative(nextRun)}") : ""), symbol: true);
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

        var tip = new List<string> { $"{job.Name} - {(job.IsFolders ? SyncRunner.ModeName(job.Mode) : SyncBackups.KindName(job.Kind))}" + (job.Group != null ? L.T($" (grupa „{SyncGroupText(job.Group)}”)") : "") };
        if (job.IsFolders) tip.AddRange(job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(job.Mode)}  {p.Right}"));
        else tip.Add(SyncBackups.Describe(job));
        tip.Add(job.IsScheduled ? L.T($"Automatycznie: {job.DescribeSchedules()}") : L.T("Tylko ręcznie"));
        if (status != null)
            tip.Add(status.Scheduled
                ? L.T($"Ostatnio: {status.LastRunUtc.ToLocalTime():g} (z harmonogramu) - {status.Summary}")
                : L.T($"Ostatnio: {status.LastRunUtc.ToLocalTime():g} - {status.Summary}"));
        tip.Add(L.T("Kliknięcie: edycja, ▶: synchronizacja"));

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 4, 4, 4),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, string.Join("\n", tip));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        AttachSyncDrag(row, "j:" + _cfg.SyncJobs.IndexOf(job), () => EditJob(job), () => ShowSyncMenu(row, job));
        AttachSyncDrop(row, (d, y, h) => SyncItemDrop(job, group, next, d, y, h));
        return row;
    }

    /// <summary>Wciśnięcie + ruch = przeciąganie (własny format), wciśnięcie + puszczenie = kliknięcie, prawy = menu.</summary>
    void AttachSyncDrag(Border row, string payload, Action click, Action menu)
    {
        bool pressed = false;
        Point start = default;
        PointerPressedEventArgs? pressEvent = null;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                menu();
                return;
            }
            pressed = props.IsLeftButtonPressed;
            _pointerDown = pressed;
            start = e.GetPosition(row);
            pressEvent = e;
        };
        row.PointerMoved += async (_, e) =>
        {
            if (!pressed || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || _cfg.SyncJobs.Count + _cfg.SyncGroups.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            pressed = false; // to przeciąganie, nie kliknięcie
            _pointerDown = false;
            if (pressEvent == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SyncReorderFormat, payload));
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
            click();
        };
    }

    // ---------------- upuszczanie (te same zasady co w ulubionych)

    /// <summary>Przeciągany wiersz synchronizacji: zadanie albo grupa (dokładnie jedno nie-null).</summary>
    readonly record struct SyncDragged(SyncJob? Job, string? Group);

    SyncDragged? ParseSyncDrag(string payload)
    {
        if (payload.StartsWith("j:") && int.TryParse(payload[2..], out var i) && i >= 0 && i < _cfg.SyncJobs.Count)
            return new SyncDragged(_cfg.SyncJobs[i], null);
        if (payload.StartsWith("g:") && payload.Length > 2) return new SyncDragged(null, payload[2..]);
        return null;
    }

    /// <summary>Na zadaniu: inne zadanie staje przed nim (górna połowa) albo za nim (dolna); grupa idzie do grupy tego zadania.</summary>
    DropPlan? SyncItemDrop(SyncJob job, string group, SyncJob? next, SyncDragged d, double y, double h)
    {
        if (d.Job is { } it)
        {
            if (ReferenceEquals(it, job)) return null;
            bool below = y > h / 2;
            var before = below ? next : job;
            if (ReferenceEquals(before, it)) return null; // już tam jest
            return new DropPlan(below ? DropMark.Below : DropMark.Above, () => SyncTree.MoveItem(it, group, before), SyncMoveText(group));
        }
        if (d.Group is { } g && group.Length > 0 && GroupTree<SyncJob>.CanPlaceGroupInto(g, group) &&
            !GroupTree<SyncJob>.ParentOf(g).Equals(group, StringComparison.CurrentCultureIgnoreCase))
            return new DropPlan(DropMark.Inside, () => SyncTree.PlaceGroupInto(g, group), SyncMoveGroupText(group));
        return null;
    }

    /// <summary>Na grupie: zadanie do środka; grupa przed (górne 30%), za (dolne 30%) albo do środka jako podgrupa.</summary>
    DropPlan? SyncGroupDrop(string path, SyncDragged d, double y, double h)
    {
        if (d.Job is { } it)
        {
            if ((it.Group ?? "").Equals(path, StringComparison.CurrentCultureIgnoreCase)) return null;
            return new DropPlan(DropMark.Inside, () => SyncTree.MoveItem(it, path), SyncMoveText(path));
        }
        if (d.Group is not { } g || g.Equals(path, StringComparison.CurrentCultureIgnoreCase)) return null;
        if (y < h * 0.3 && GroupTree<SyncJob>.CanPlaceGroup(g, path))
            return new DropPlan(DropMark.Above, () => SyncTree.PlaceGroup(g, path, after: false), L.T("Przestaw grupę"));
        if (y > h * 0.7 && GroupTree<SyncJob>.CanPlaceGroup(g, path))
            return new DropPlan(DropMark.Below, () => SyncTree.PlaceGroup(g, path, after: true), L.T("Przestaw grupę"));
        if (GroupTree<SyncJob>.CanPlaceGroupInto(g, path))
            return new DropPlan(DropMark.Inside, () => SyncTree.PlaceGroupInto(g, path), SyncMoveGroupText(path, subgroup: true));
        return null;
    }

    /// <summary>Na nagłówku „Synchronizacja”: zadanie na początek listy bez grupy, grupa na początek najwyższego poziomu.</summary>
    DropPlan? SyncHeaderDrop(SyncDragged d, double y, double h)
    {
        if (d.Job is { } it)
        {
            var first = _cfg.SyncJobs.FirstOrDefault(j => j.Group == null);
            if (ReferenceEquals(first, it)) return null;
            return new DropPlan(DropMark.Inside, () => SyncTree.MoveItem(it, "", first), L.T("Przenieś na początek (bez grupy)"));
        }
        if (d.Group is { } g)
        {
            var first = SyncTree.Build().Groups.FirstOrDefault()?.Path;
            if (first == null || first.Equals(g, StringComparison.CurrentCultureIgnoreCase)) return null;
            return new DropPlan(DropMark.Inside, () => SyncTree.PlaceGroup(g, first, after: false), L.T("Przenieś grupę na początek"));
        }
        return null;
    }

    /// <summary>Pole pod listą: zadanie na koniec listy bez grupy, grupa na koniec najwyższego poziomu.</summary>
    DropPlan? SyncEndDrop(SyncDragged d, double y, double h)
    {
        if (d.Job is { } it)
            return new DropPlan(DropMark.Inside, () => SyncTree.MoveItem(it, ""), L.T("Przenieś na koniec (bez grupy)"));
        if (d.Group is { } g && GroupTree<SyncJob>.CanPlaceGroupInto(g, ""))
            return new DropPlan(DropMark.Inside, () => SyncTree.PlaceGroupInto(g, ""), L.T("Przenieś grupę na najwyższy poziom"));
        return null;
    }

    /// <summary>Przeciągnięty wiersz synchronizacji robi to, co mówi <paramref name="plan"/> - kreska albo podświetlenie pokazuje gdzie.</summary>
    void AttachSyncDrop(Border zone, Func<SyncDragged, double, double, DropPlan?> plan)
    {
        DragDrop.SetAllowDrop(zone, true);
        var basePadding = zone.Padding;

        DropPlan? PlanFor(DragEventArgs e) =>
            e.DataTransfer.TryGetValue(SyncReorderFormat) is { } s && ParseSyncDrag(s) is { } d
                ? plan(d, e.GetPosition(zone).Y, zone.Bounds.Height)
                : null;

        void ShowMark(DropMark mark)
        {
            if (mark == DropMark.Inside)
            {
                zone.BorderThickness = new Thickness(0);
                zone.Padding = basePadding;
                zone.Background = Look.AccentSoft;
                return;
            }
            // Kreska nad albo pod wierszem (bez skoku układu).
            bool up = mark == DropMark.Above;
            zone.Background = Brushes.Transparent;
            zone.BorderBrush = Look.Accent;
            zone.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            zone.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }

        void HideMark()
        {
            zone.BorderThickness = new Thickness(0);
            zone.Padding = basePadding;
            zone.Background = Brushes.Transparent;
        }

        void Over(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.TryGetValue(SyncReorderFormat) == null)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            e.Handled = true;
            var p = PlanFor(e);
            e.DragEffects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
            {
                ShowMark(p.Mark);
                App.Ops.Status(p.Status);
            }
            else HideMark();
        }
        zone.AddHandler(DragDrop.DragEnterEvent, Over);
        zone.AddHandler(DragDrop.DragOverEvent, Over);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideMark());
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            HideMark();
            if (e.DataTransfer.TryGetValue(SyncReorderFormat) == null) return;
            e.Handled = true;
            var p = PlanFor(e);
            e.DragEffects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (p.Apply()) Changed();
                });
        });
    }

    void ShowSyncMenu(Control anchor, SyncJob job)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (job.IsFolders)
        {
            Add(L.T("Synchronizuj (z podglądem)…"), () => RunJob(job, skipPreview: false));
            Add(L.T("Synchronizuj od razu"), () => RunJob(job, skipPreview: true));
        }
        else Add(L.T("Uruchom kopię"), () => RunJob(job, skipPreview: true));
        if (job.Kind == SyncJobKind.Restic) Add(L.T("Przywróć z restic…"), () => new ResticRestoreWindow(job).Show());
        if (job.Kind == SyncJobKind.AppBackup)
        {
            Add(L.T("Przywróć aplikację…"), () => new AppRestoreWindow(job).Show());
            Add(L.T("Klucz odzyskiwania…"), () => { if (DialogOwner is { } owner) _ = AppRestoreWindow.RecoveryKeyAsync(owner, job); });
            if (AppBackup.LoadState(job).Pending != null)
                Add(L.T("Danych ubyło: tak ma być"), () => { if (AppBackup.AcceptDrop(job)) RefreshStatus(); });
        }
        cm.Items.Add(new Separator());
        Add(L.T("Edytuj…"), () => EditJob(job));
        Add(L.T("Pokaż log"), () =>
        {
            var text = SyncRunner.ReadLog(job);
            if (text != null)
                new ReportWindow(L.T($"Log: {job.Name}"), text, SyncRunner.LogFile(job)).Show();
        }, SyncRunner.HasLog(job));
        Add(L.T("Historia tego zadania…"), () => SyncHistoryWindow.ShowSingle(job.Id));
        if (job.IsFolders) Add(L.T("Wersje…"), () => SyncVersionsWindow.ShowFor(job));
        if (job.Pairs.Count > 0)
        {
            Add(L.T("Pokaż lewy folder"), () => ShowInFolderRequested?.Invoke(SyncRunner.FolderTarget(job.Pairs[0].Left)), SyncRunner.CanShowFolder(job.Pairs[0].Left));
            Add(L.T("Pokaż prawy folder"), () => ShowInFolderRequested?.Invoke(SyncRunner.FolderTarget(job.Pairs[0].Right)), SyncRunner.CanShowFolder(job.Pairs[0].Right));
        }
        var tree = SyncTree;
        Add(L.T("Przesuń wyżej"), () => MoveSyncWithin(job, -1), tree.CanMoveWithinGroup(job, -1));
        Add(L.T("Przesuń niżej"), () => MoveSyncWithin(job, +1), tree.CanMoveWithinGroup(job, +1));
        cm.Items.Add(SyncMoveToGroupMenu(job));
        cm.Items.Add(new Separator());
        Add(L.T("Usuń zadanie"), () => DeleteJob(job));
        cm.Open(anchor);
    }

    void MoveSyncWithin(SyncJob job, int delta)
    {
        if (SyncTree.MoveWithinGroup(job, delta)) Changed();
    }

    /// <summary>Otwarte okna synchronizacji (po id zadania) - drugie ▶ przy tym samym zadaniu tylko je pokazuje.</summary>
    readonly Dictionary<string, SyncRunWindow> _running = new();

    /// <summary>Okno synchronizacji nie blokuje programu: w trakcie analizy i kopiowania można dalej pracować.</summary>
    /// <summary>Zadanie wybrane w palecie poleceń: to samo co ▶ w panelu, czyli z podglądem zmian.</summary>
    public void RunJobById(string id)
    {
        if (App.Config.SyncJobs.FirstOrDefault(j => j.Id == id) is { } job) RunJob(job, skipPreview: false);
    }

    async void RunJob(SyncJob job, bool skipPreview)
    {
        if (await ConfirmHooks(job.Name, [job])) StartJob(job, skipPreview, inBatch: false);
    }

    /// <summary>Okno administratora: polecenia „przed / po” zadań działają tam jako root, więc najpierw pytanie z ich treścią.</summary>
    async Task<bool> ConfirmHooks(string name, IEnumerable<SyncJob> jobs)
    {
        var commands = jobs.SelectMany(j => new[] { j.Before, j.After }).OfType<SyncHook>().Where(h => h.IsSet)
            .Select(h => CustomCommand.Preview(h.Program, h.Arguments)).ToList();
        return commands.Count == 0 || await AdminMode.ConfirmRun(DialogOwner, name, commands);
    }

    /// <summary>Uruchamia zadanie (albo pokazuje już otwarte okno tego zadania) i zwraca jego okno.</summary>
    SyncRunWindow StartJob(SyncJob job, bool skipPreview, bool inBatch)
    {
        if (_running.TryGetValue(job.Id, out var open))
        {
            if (!open.IsDone)
            {
                if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
                open.Activate();
                return open;
            }
            open.Close(); // skończone okno z wynikiem: ▶ uruchamia zadanie od nowa
        }
        var dlg = new SyncRunWindow(job, skipPreview) { AutoCloseOnSuccess = inBatch };
        _running[job.Id] = dlg;
        dlg.JobChanged += () => ConfigChanged?.Invoke(); // oznaczone foldery celu
        dlg.Finished += _ => RefreshStatus(); // wynik przy zadaniu od razu, nie dopiero po zamknięciu okna
        dlg.Closed += (_, _) =>
        {
            if (_running.GetValueOrDefault(job.Id) == dlg) _running.Remove(job.Id);
            if (dlg.Result != null)
            {
                App.Ops.Status(L.T($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}"));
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
            App.Ops.Warn(L.T("Kolejka zadań już trwa. Poczekaj, aż się skończy."));
            return;
        }
        if (jobs.Count == 1)
        {
            RunJob(jobs[0], skipPreview: false);
            return;
        }
        if (DialogOwner is not { } owner) return;
        bool deletes = jobs.Any(j => j.Mode is SyncMode.Mirror or SyncMode.TwoWay);
        _batchRunning = true; // już przy pytaniu: inaczej z drugiego okna dało się wystartować drugą kolejkę
        if (!await Dialogs.Confirm(owner, L.T("Synchronizacja"),
                L.T($"Uruchomić {what}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")} po kolei, bez podglądu zmian?\n\n")
                + string.Join("\n", jobs.Select(j => $"• {j.Name} ({SyncRunner.ModeName(j.Mode)})"))
                + (deletes ? L.T("\n\nTryby lustrzany i obustronny usuwają pliki (do kosza). Zabezpieczenia działają jak w harmonogramie: para jest wstrzymywana, gdy źródło nie istnieje albo jedna strona jest nagle pusta.") : ""),
                L.T("Uruchom"), L.T("Anuluj")))
        {
            _batchRunning = false;
            return;
        }
        if (!await ConfirmHooks(what, jobs))
        {
            _batchRunning = false;
            return;
        }

        int i = 0, skipped = 0;
        void Next()
        {
            // Po identyfikatorze: zadanie usunięte z kolejki nie startuje, zmienione w czasie kolejki idzie po nowemu.
            jobs = [.. jobs.Take(i), .. jobs.Skip(i).Select(q => _cfg.SyncJobs.FirstOrDefault(j => j.Id == q.Id)).OfType<SyncJob>()];
            if (i >= jobs.Count)
            {
                _batchRunning = false;
                int ran = jobs.Count - skipped;
                App.Ops.Status(L.T($"Synchronizacja: zakończono {ran} {SyncPreview.Pl(ran, "zadanie", "zadania", "zadań")} ({what})")
                    + (skipped > 0 ? L.T($", pominięto {skipped} z otwartym już oknem przebiegu") : ""));
                return;
            }
            var job = jobs[i++];
            if (_running.TryGetValue(job.Id, out var busy) && !busy.IsDone)
            {
                skipped++;
                Next(); // to zadanie ma już otwarte okno - nie czekamy na nie
                return;
            }
            App.Ops.Status(L.T($"Synchronizacja {i} z {jobs.Count}: {job.Name}"));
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

    readonly Dictionary<string, Window> _editing = new(); // otwarte okna edycji zadań

    async void EditJob(SyncJob? job, bool isNew = false, string? group = null)
    {
        if (DialogOwner is not Window w || AdminMode.RefusesJobChanges(w)) return;
        // Panel synchronizacji i pasek otwierały dwa okna tego samego zadania: zapis drugiego cofał zmiany z pierwszego.
        if (job != null && _editing.TryGetValue(job.Id, out var open))
        {
            open.Activate();
            return;
        }
        isNew |= job == null;
        if (job == null && group != null) job = new SyncJob { Excludes = SyncJob.DefaultExcludes(), Group = group };
        var dlg = new SyncJobWindow(job, isNew, _cfg.SyncTargets, _cfg.SyncJobs);
        if (job != null)
        {
            _editing[job.Id] = dlg;
            dlg.Closed += (_, _) => _editing.Remove(job.Id);
        }
        if (!await dlg.ShowDialog<bool>(w)) return;
        var result = dlg.Result;
        if (!SyncRunner.Store(_cfg.SyncJobs, result, isNew))
        {
            if (!await Dialogs.Confirm(w, L.T("Synchronizacja"), L.T($"Zadanie „{PathUtil.Printable(result.Name)}” usunięto w czasie edycji.\n\nDodać je z powrotem ze zmianami z tego okna?"), L.T("Dodaj z powrotem"), L.T("Anuluj")))
                return;
            SyncRunner.Store(_cfg.SyncJobs, result, isNew: true);
        }
        try
        {
            await InScheduler(() => SyncScheduler.Apply(result));
            if (result.IsScheduled) App.Ops.Status($"„{result.Name}”: {result.DescribeSchedules()}");
        }
        catch (Exception ex)
        {
            // Wycofanie w całości: część timerów mogła już powstać (zostałyby uruchamiane, a zadanie w configu
            // nie miałoby terminu - nie dałoby się ich zobaczyć ani usunąć z okna zadania).
            try { await InScheduler(() => SyncScheduler.Remove(result)); } catch { }
            result.Schedules.Clear();
            App.Ops.Warn(L.T("Nie udało się ustawić harmonogramu (zadanie zapisane bez terminów):\n") + ex.Message);
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    static readonly SemaphoreSlim SchedulerGate = new(1, 1);

    /// <summary>Zmiana harmonogramu poza wątkiem okna (systemctl potrafi odpowiadać sekundami), po kolei.</summary>
    static async Task InScheduler(Action change)
    {
        await SchedulerGate.WaitAsync();
        try { await Task.Run(change); }
        finally { SchedulerGate.Release(); }
    }

    async void EditSyncSettings()
    {
        if (DialogOwner is not Window w || AdminMode.RefusesJobChanges(w)) return;
        var dlg = new SyncSettingsWindow(_cfg.SyncTargets, await Task.Run(SyncScheduler.LingerEnabled));
        if (!await dlg.ShowDialog<bool>(w)) return;
        _cfg.SyncTargets = dlg.Targets;
        ConfigChanged?.Invoke();
        App.Ops.Status(dlg.Targets.Count > 0 ? L.T("Domyślne katalogi kopii: ") + string.Join(", ", dlg.Targets) : L.T("Bez domyślnych katalogów kopii"));
    }

    /// <summary>Zadania w trakcie (także z harmonogramu) nie usuwa się: przebieg szedłby dalej bez wpisu i bez logu.</summary>
    bool Busy(SyncJob job)
    {
        if (_running.TryGetValue(job.Id, out var open) && open.IsDone) open.Close(); // samo okno z wynikiem nie przeszkadza
        else if (open != null)
        {
            open.Activate();
            App.Ops.Warn(L.T($"Zadanie „{PathUtil.Printable(job.Name)}” ma otwarte okno przebiegu. Zamknij je (trwający przebieg najpierw przerwij) i usuń zadanie ponownie."));
            return true;
        }
        using var free = SyncRunner.TryLock(job);
        if (free != null) return false;
        App.Ops.Warn(L.T($"Zadanie „{PathUtil.Printable(job.Name)}” właśnie trwa (np. z harmonogramu). Usuń je, gdy się skończy."));
        return true;
    }

    async void DeleteJob(SyncJob job)
    {
        if (DialogOwner is not Window w || AdminMode.RefusesJobChanges(w) || Busy(job)) return;
        if (!await Dialogs.Confirm(w, L.T("Synchronizacja"), L.T($"Usunąć zadanie „{PathUtil.Printable(job.Name)}”?\n\nFoldery i pliki zostają nietknięte. Znika tylko zadanie (i jego wpis w harmonogramie)."), L.T("Usuń"), L.T("Anuluj")) || Busy(job))
            return;
        try { await InScheduler(() => SyncScheduler.Remove(job)); } catch { }
        if (Busy(job)) return; // ruszyło w czasie usuwania terminów
        SyncRunner.Forget(job);
        _cfg.SyncJobs.Remove(job);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void ImportFfs()
    {
        if (DialogOwner is not Window w || AdminMode.RefusesJobChanges(w)) return;
        var files = await w.StorageProvider.OpenAsync(new FilePickerOpenOptions
        {
            Title = L.T("Importuj zadania z FreeFileSync"),
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType(L.T("Konfiguracja FreeFileSync")) { Patterns = new[] { "*.ffs_gui", "*.ffs_batch" } } },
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
                    notes.Add(L.T($"{imp.Job.Name}: już jest na liście - pominięto."));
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
        var msg = added.Count > 0 ? L.T("Zaimportowano:") + "\n" + string.Join("\n", added.Select(a => "• " + a)) : L.T("Nic nie zaimportowano.");
        if (notes.Count > 0) msg += "\n\n" + L.T("Uwagi:") + "\n" + string.Join("\n", notes.Select(n => "• " + n));
        if (added.Count > 0) msg += L.T("\n\n▶ przy zadaniu pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz po kliknięciu w zadanie.");
        await Dialogs.Info(w, L.T("Import z FreeFileSync"), msg);
    }
}
