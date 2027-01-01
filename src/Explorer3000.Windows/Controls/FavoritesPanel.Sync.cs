using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Controls;

/// <summary>
/// Dolne okienko panelu: zadania synchronizacji (uproszczony FreeFileSync). Kliknięcie w zadanie otwiera edycję,
/// ▶ po prawej uruchamia (z podglądem zmian). Grupy i podgrupy działają jak w ulubionych (wspólny GroupTree).
/// </summary>
public sealed partial class FavoritesPanel
{
    /// <summary>▶ grupy (wszystkie zadania) - fioletowe, odróżnia się od ▶ pojedynczego zadania.</summary>
    static readonly Brush GroupRunBrush = Look.GroupRun;
    /// <summary>Przeciągany wiersz synchronizacji: "j:indeks" (zadanie w _cfg.SyncJobs) albo "g:ścieżka grupy".</summary>
    const string SyncReorderFormat = "Explorer3000.SyncDrag";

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

    /// <summary>Część podpisu panelu zależna od zadań - zmiana statusu po uruchomieniu z harmonogramu przebudowuje wiersze.</summary>
    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Group}|{j.Mode}|{j.DescribeSchedules()}|{s?.LastRunUtc.Ticks}|{SyncStateText.Of(j, s, DateTime.UtcNow)}";
    })) + "\n#groups\n" + string.Join("|", _cfg.SyncGroups) + "\n" + string.Join("|", _cfg.SyncGroupsCollapsed);

    /// <summary>Nagłówek sekcji - jego szerokość to najmniejsza szerokość panelu (<see cref="RequiredWidth"/>).</summary>
    FrameworkElement? _syncHead;

    /// <summary>
    /// Najmniejsza szerokość panelu: cały nagłówek Synchronizacji (plus marginesy karty), żeby przy zwężaniu nic nie
    /// wchodziło na siebie. Podziałka paska nie pozwala zejść niżej.
    /// </summary>
    public double RequiredWidth
    {
        get
        {
            if (_syncHead == null) return 150;
            _syncHead.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Ceiling(_syncHead.DesiredSize.Width + 12);
        }
    }

    FrameworkElement BuildSyncHeader()
    {
        var head = new DockPanel { Margin = new Thickness(8, 6, 8, 4), Background = Brushes.Transparent };
        _syncHead = head;
        var more = Pieces.More(ShowSyncHeaderMenu);
        DockPanel.SetDock(more, Dock.Right);
        head.Children.Add(more);
        var add = Pieces.Small(new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Add24, FontSize = 14 }, L.T("Nowe zadanie albo import z FreeFileSync"));
        add.Margin = new Thickness(8, 0, 6, 0);
        add.Click += (_, _) => ShowAddMenu(add);
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);

        // Kliknięcie w nazwę sekcji zwija ją do samego nagłówka na dole panelu.
        var toggle = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = L.T("Zwiń / rozwiń") };
        _syncChevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        toggle.Children.Add(_syncChevron);
        toggle.Children.Add(SectionTitle(L.T("Synchronizacja")));
        toggle.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _cfg.SyncCollapsed = !_cfg.SyncCollapsed;
            ApplySyncLayout();
            ConfigChanged?.Invoke();
        };
        head.Children.Add(toggle);

        // Ramka nagłówka: upuszczenie zadania albo grupy = najwyższy poziom (jak nagłówek „Ulubione”).
        var frame = new Border { Child = head, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        frame.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowSyncHeaderMenu(frame);
        };
        AttachSyncDrop(frame, SyncHeaderDrop);
        return frame;
    }

    /// <summary>„Więcej ▾” i prawy klik w nagłówku „Synchronizacja”: rzadsze czynności, każda z nazwą.</summary>
    void ShowSyncHeaderMenu(FrameworkElement anchor)
    {
        var cm = HeaderMenu(anchor);
        void Add(string header, string tip, Action action)
        {
            var mi = new MenuItem { Header = header, ToolTip = tip };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(L.T("Panel synchronizacji…"), L.T("Zadania z harmonogramem, ostatnie i najbliższe uruchomienie"), ShowPlan);
        Add(L.T("Historia synchronizacji…"), L.T("Wszystkie uruchomienia z raportami"), () => SyncHistoryDialog.ShowSingle());
        Add(L.T("Ustawienia synchronizacji…"), L.T("Domyślne katalogi kopii"), EditSyncSettings);
        cm.Items.Add(new Separator());
        AddGroupActions(cm, _cfg.SyncGroups.Count > 0, () => NewSyncGroup(""), SetAllSyncGroups);
        OpenMenu(cm);
    }

    /// <summary>Panel synchronizacji: lista zadań z harmonogramem („Więcej ▾” w nagłówku sekcji).</summary>
    public void ShowPlan() => SyncPlanDialog.ShowSingle(() => _cfg.SyncJobs, RunBatch, j => EditJob(j), ShowAddMenu);

    /// <summary>Okno nad którym otwierać pytania i edycję: aktywne (np. panel synchronizacji), inaczej główne.</summary>
    Window? DialogOwner => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Window.GetWindow(this);

    /// <summary>Najpierw grupy (z podgrupami i zadaniami), potem zadania bez grupy - jak w ulubionych.</summary>
    void RebuildSync()
    {
        // układ: lista stałej wielkości przewijana w środku, wiersze mają jedną wysokość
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
        SyncPlanDialog.RefreshOpen();

        var hint = new TextBlock
        {
            Text = _cfg.SyncJobs.Count == 0
                ? L.T("Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje zadania z FreeFileSync, a prawy klik na folderze → Dodaj do synchronizacji.")
                : L.T("Kliknięcie: edycja, ▶: synchronizacja"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 4, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        // Pole pod listą: upuszczenie = koniec listy bez grupy / grupa na najwyższy poziom.
        var zone = new Border { Child = hint, MinHeight = 40, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        AttachSyncDrop(zone, SyncEndDrop);
        _syncRows.Children.Add(zone);
    }

    void ShowAddMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var create = new MenuItem { Header = L.T("Nowe zadanie…") };
        create.Click += (_, _) => EditJob(null);
        var import = new MenuItem { Header = L.T("Importuj z FreeFileSync…") };
        import.Click += (_, _) => ImportFfs();
        var group = new MenuItem { Header = L.T("Nowa grupa…") };
        group.Click += (_, _) => NewSyncGroup("");
        cm.Items.Add(create);
        cm.Items.Add(import);
        cm.Items.Add(new Separator());
        cm.Items.Add(group);
        OpenMenu(cm);
    }

    // ---------------- grupy

    /// <summary>
    /// Nagłówek grupy: kliknięcie zwija i rozwija, prawy klik - menu, przeciąganie przestawia grupę.
    /// ▶ uruchamia wszystkie zadania grupy razem z podgrupami (w kolejności wyświetlania).
    /// </summary>
    Border MakeSyncGroupRow(GroupNode<SyncJob> g, List<GroupNode<SyncJob>> siblings, int depth, bool collapsed)
    {
        var jobs = g.AllItems.ToList();
        var dock = new DockPanel { Height = RowHeight };
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = collapsed ? Wpf.Ui.Controls.SymbolRegular.Folder20 : Wpf.Ui.Controls.SymbolRegular.FolderOpen20,
            FontSize = 14,
            Margin = new Thickness(2, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(ForegroundProperty, "E3AccentTextBrush");
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        int scheduled = jobs.Count(j => j.IsScheduled);
        var count = new TextBlock
        {
            Text = scheduled > 0 ? $"{jobs.Count} · ⏱{scheduled}" : jobs.Count.ToString(),
            FontSize = 11,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

        // ▶ fioletowe - wszystkie zadania grupy i podgrup po kolei (zielone ▶ przy zadaniu uruchamia jedno).
        var runAll = new Button
        {
            Content = "▶",
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 14,
            Foreground = GroupRunBrush,
            ToolTip = L.T($"Synchronizuj wszystkie zadania z grupy ({jobs.Count}) po kolei"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            MinHeight = 0,
        };
        Pieces.Enable(runAll, jobs.Count > 0, L.T("W tej grupie nie ma jeszcze zadań. Przeciągnij tu zadanie."));
        runAll.Click += (_, e) =>
        {
            e.Handled = true;
            RunBatch(jobs, L.T($"grupę „{SyncGroupText(g.Path)}”"));
        };
        DockPanel.SetDock(runAll, Dock.Right);
        dock.Children.Add(runAll);
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        var label = new TextBlock { Text = g.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + (depth + 1) * Indent, 5, 4, 3),
            Margin = new Thickness(0, 2, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = $"{SyncGroupText(g.Path)}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")}"
                + (scheduled > 0 ? L.T($", {scheduled} z harmonogramem") : "")
                + L.T("\nKliknięcie: zwiń / rozwiń. Przeciągnij tu zadanie albo grupę, aby włożyć je do grupy."),
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        AttachSyncDrag(row, "g:" + g.Path, () => ToggleSyncGroup(g.Path));
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowSyncGroupMenu(row, g, siblings, collapsed);
        };
        AttachSyncDrop(row, (d, y, h) => SyncGroupDrop(g.Path, d, y, h));
        return row;
    }

    void ShowSyncGroupMenu(FrameworkElement anchor, GroupNode<SyncJob> g, List<GroupNode<SyncJob>> siblings, bool collapsed)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var jobs = g.AllItems.ToList();
        Add(L.T($"Synchronizuj wszystkie zadania z grupy ({jobs.Count})"), () => RunBatch(jobs, L.T($"grupę „{SyncGroupText(g.Path)}”")), jobs.Count > 0 ? null : L.T("grupa jest pusta"));
        cm.Items.Add(new Separator());
        Add(L.T("Nowe zadanie w tej grupie…"), () => EditJob(null, group: g.Path));
        cm.Items.Add(new Separator());
        Add(collapsed ? L.T("Rozwiń") : L.T("Zwiń"), () => ToggleSyncGroup(g.Path));
        Add(L.T("Nowa podgrupa…"), () => NewSyncGroup(g.Path));
        Add(L.T("Zmień nazwę…"), () => RenameSyncGroup(g.Path));
        // Przesuwanie wśród grup tego samego poziomu (przeciąganie robi to samo).
        int at = siblings.IndexOf(g);
        Add(L.T("Przesuń grupę wyżej"), () => PlaceSyncGroup(g.Path, siblings[at - 1].Path, after: false), at > 0 ? null : L.T("już pierwsza"));
        Add(L.T("Przesuń grupę niżej"), () => PlaceSyncGroup(g.Path, siblings[at + 1].Path, after: true), at >= 0 && at < siblings.Count - 1 ? null : L.T("już ostatnia"));
        cm.Items.Add(new Separator());
        Add(g.Total > 0 ? L.T("Usuń grupę (zadania zostają)") : L.T("Usuń grupę"), () => DeleteSyncGroup(g.Path));
        OpenMenu(cm);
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
    string? AskSyncGroupName(string title, string current, Func<string, bool>? taken = null)
    {
        if (DialogOwner is not { } w) return null;
        var dlg = new InputDialog(title, L.T("Nazwa grupy, np. „Moje katalogi”, „Na NAS”:"), current, ok: current.Length == 0 ? L.T("Utwórz") : L.T("Zmień nazwę"),
            check: text => NameRules.Group(text, taken)) { Owner = w };
        return dlg.ShowDialog() == true ? dlg.Value.Trim() : null;
    }

    /// <summary>Pyta o nazwę i tworzy grupę w <paramref name="parent"/> ("" = najwyższy poziom); zwraca jej ścieżkę albo null.</summary>
    string? NewSyncGroup(string parent)
    {
        var name = AskSyncGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "", text => SyncTree.HasGroup(In(text)));
        if (name == null) return null;
        var path = In(name);
        string In(string leaf) => parent.Length == 0 ? leaf : parent + "/" + leaf;
        if (!SyncTree.AddGroup(path)) return null;
        Changed();
        return _cfg.SyncGroups.FirstOrDefault(x => x.Equals(path, StringComparison.CurrentCultureIgnoreCase)) ?? path;
    }

    /// <summary>Zmiana nazwy w obrębie rodzica; nazwa zajęta = pytanie o połączenie grup (jak w ulubionych).</summary>
    void RenameSyncGroup(string path)
    {
        var leaf = GroupTree<SyncJob>.LeafOf(path);
        var name = AskSyncGroupName(L.T("Zmień nazwę grupy"), leaf);
        if (name == null || name == leaf) return;
        var parent = GroupTree<SyncJob>.ParentOf(path);
        var to = parent.Length == 0 ? name : parent + "/" + name;
        var tree = SyncTree;
        bool exists = !to.Equals(path, StringComparison.CurrentCultureIgnoreCase) && tree.HasGroup(to);
        if (exists && (DialogOwner is not { } w ||
                       !Pieces.Confirm(w, L.T("Synchronizacja"), L.T($"Grupa „{name}” już tu jest. Połączyć obie grupy?"), L.T("Połącz grupy"), L.T("Anuluj"))))
            return;
        if (tree.RenameGroup(path, to)) Changed();
    }

    /// <summary>Usuwa grupę; zadania i podgrupy przechodzą poziom wyżej (zadania zostają, harmonogram też).</summary>
    void DeleteSyncGroup(string path)
    {
        if (DialogOwner is not { } owner || !Pieces.Confirm(owner, L.T("Usuń grupę"),
                L.T($"Usunąć grupę „{GroupTree<SyncJob>.LeafOf(path)}”?\nZniknie tylko sama grupa. Zadania i harmonogramy zostają, poziom wyżej."),
                L.T("Usuń grupę"), L.T("Anuluj"))) return;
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
                Header = new TextBlock { Text = header, Margin = new Thickness(12 * depth, 0, 0, 0) },
                IsChecked = isCurrent,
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
        create.Click += (_, _) =>
        {
            if (NewSyncGroup("") is string g && SyncTree.MoveItem(job, g)) Changed();
        };
        menu.Items.Add(create);
        return menu;
    }

    /// <summary>
    /// Wiersz zadania: znak i cała nazwa, pod nią stan słowami, a z lewej zegar, gdy działa samo. Obie linie są zawsze,
    /// więc wynik przebiegu, który przychodzi sam, zmienia tylko słowa.
    /// </summary>
    static Grid StateRow(FrameworkElement glyph, string name, SyncStateText state, bool scheduled, FrameworkElement button)
    {
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(StateHeight) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(glyph);
        if (scheduled)
        {
            var clock = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Clock20, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = glyph.Margin };
            clock.SetResourceReference(ForegroundProperty, "E3AccentTextBrush");
            Grid.SetRow(clock, 1);
            body.Children.Add(clock);
        }
        var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(label, 1);
        body.Children.Add(label);
        Grid.SetColumn(button, 2);
        body.Children.Add(button);
        var text = new TextBlock
        {
            Text = state.Text, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            Foreground = state.Kind switch { SyncStateKind.Bad => Look.Error, SyncStateKind.Warning => Look.Held, _ => Look.Muted },
        };
        Grid.SetRow(text, 1);
        Grid.SetColumn(text, 1);
        Grid.SetColumnSpan(text, 2);
        body.Children.Add(text);
        return body;
    }

    /// <summary>Wysokość linii ze stanem pod nazwą zadania.</summary>
    const double StateHeight = 16;

    Border MakeSyncRow(SyncJob job, string group, SyncJob? next, int depth)
    {
        var status = SyncRunner.LoadStatus(job);
        var state = SyncStateText.Of(job, status, DateTime.UtcNow);
        var glyph = new TextBlock
        {
            Text = job.IsFolders ? SyncRunner.ModeGlyph(job.Mode) : SyncBackups.KindGlyph(job.Kind),
            FontSize = 15,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0), // tam, gdzie ▸ grupy: nazwa zadania ma więcej miejsca
            VerticalAlignment = VerticalAlignment.Center,
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentTextBrush");

        // ▶ - uruchomienie (jak skrypty w ulubionych). Osobny przycisk, bo kliknięcie w wiersz otwiera edycję.
        var run = new Button
        {
            Content = "▶",
            Padding = new Thickness(4, 0, 4, 1),
            FontSize = 14,
            MinHeight = 0,
            ToolTip = L.T("Synchronizuj (podgląd zmian przed startem)"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        run.SetResourceReference(ForegroundProperty, "E3AccentTextBrush");
        run.Click += (_, e) =>
        {
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        var tip = new List<string> { $"{job.Name} - {(job.IsFolders ? SyncRunner.ModeName(job.Mode) : SyncBackups.KindName(job.Kind))}" + (job.Group != null ? L.T($" (grupa „{SyncGroupText(job.Group)}”)") : "") };
        if (job.IsFolders) tip.AddRange(job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(job.Mode)}  {p.Right}"));
        else tip.Add(SyncBackups.Describe(job));
        tip.Add(job.IsScheduled ? L.T($"Automatycznie: {job.DescribeSchedules()}") : L.T("Tylko ręcznie"));
        if (job.IsScheduled && job.NextRun(DateTime.Now) is { } nextRun) tip.Add(L.T($"Następnie: {SyncPlanRow.Relative(nextRun)}"));
        if (job.IsScheduled && SyncFreshness.NeedsFirstPreview(status)) tip.Add(SyncFreshness.FirstPreviewMessage);
        if (status != null)
            tip.Add(status.Scheduled
                ? L.T($"Ostatnio: {status.LastRunUtc.ToLocalTime():g} (z harmonogramu) - {status.Summary}")
                : L.T($"Ostatnio: {status.LastRunUtc.ToLocalTime():g} - {status.Summary}"));
        tip.Add(L.T("Kliknięcie: edycja, ▶: synchronizacja"));

        var row = new Border
        {
            Child = StateRow(glyph, job.Name, state, job.IsScheduled, run),
            Padding = new Thickness(4 + (depth + 1) * Indent, 4, 4, 4),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = string.Join("\n", tip),
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        AttachSyncDrag(row, "j:" + _cfg.SyncJobs.IndexOf(job), () => EditJob(job));
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowSyncMenu(row, job);
        };
        AttachSyncDrop(row, (d, y, h) => SyncItemDrop(job, group, next, d, y, h));
        return row;
    }

    /// <summary>Wciśnięcie + ruch = przeciąganie (własny format), wciśnięcie + puszczenie = kliknięcie.</summary>
    void AttachSyncDrag(Border row, string payload, Action click)
    {
        bool pressed = false;
        Point start = default;
        row.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true;
            start = e.GetPosition(row);
        };
        row.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || _cfg.SyncJobs.Count + _cfg.SyncGroups.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            pressed = false; // to przeciąganie, nie kliknięcie
            DragDrop.DoDragDrop(row, new DataObject(SyncReorderFormat, payload), DragDropEffects.Move);
        };
        row.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) pressed = false;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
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
        zone.AllowDrop = true;

        DropPlan? PlanFor(DragEventArgs e) =>
            e.Data.GetDataPresent(SyncReorderFormat) && e.Data.GetData(SyncReorderFormat) is string s && ParseSyncDrag(s) is { } d
                ? plan(d, e.GetPosition(zone).Y, zone.ActualHeight)
                : null;

        // Kreska nad albo pod wierszem rysuje się na wierzchu, wiersz nie zmienia wielkości.
        void ShowMark(DropMark mark)
        {
            DropLine.Show(zone, mark switch { DropMark.Above => 1, DropMark.Below => 2, _ => 0 });
            if (mark == DropMark.Inside) zone.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            else zone.Background = Brushes.Transparent;
        }

        void HideMark()
        {
            DropLine.Show(zone, 0);
            zone.Background = Brushes.Transparent;
        }

        void Over(object sender, DragEventArgs e)
        {
            e.Handled = true;
            var p = PlanFor(e);
            e.Effects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
            {
                ShowMark(p.Mark);
                App.Ops.Status(p.Status);
            }
            else HideMark();
        }
        zone.DragEnter += Over;
        zone.DragOver += Over;
        zone.DragLeave += (_, _) => HideMark();
        zone.Drop += (_, e) =>
        {
            e.Handled = true;
            HideMark();
            var p = PlanFor(e);
            e.Effects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
                Dispatcher.InvokeAsync(() =>
                {
                    if (p.Apply()) Changed();
                });
        };
    }

    void ShowSyncMenu(FrameworkElement anchor, SyncJob job)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        if (job.IsFolders)
        {
            Add(L.T("Synchronizuj (z podglądem)…"), () => RunJob(job, skipPreview: false));
            Add(L.T("Synchronizuj od razu"), () => RunJob(job, skipPreview: true));
        }
        else Add(L.T("Uruchom kopię"), () => RunJob(job, skipPreview: true));
        if (job.Kind == SyncJobKind.Restic) Add(L.T("Przywróć z kopii…"), () => new ResticRestoreDialog(job).Show());
        cm.Items.Add(new Separator());
        Add(L.T("Edytuj…"), () => EditJob(job));
        Add(L.T("Pokaż log"), () => ShowLog(job), SyncRunner.HasLog(job) ? null : L.T("jeszcze nie było przebiegu"));
        Add(L.T("Historia tego zadania…"), () => SyncHistoryDialog.ShowSingle(job.Id));
        if (job.IsFolders) Add(L.T("Wersje…"), () => SyncVersionsDialog.ShowFor(job));
        if (job.Pairs.Count > 0)
        {
            Add(L.T("Pokaż lewy folder"), () => ShowInFolderRequested?.Invoke(SyncRunner.FolderTarget(job.Pairs[0].Left)), SyncRunner.CanShowFolder(job.Pairs[0].Left) ? null : L.T("folder niedostępny"));
            Add(L.T("Pokaż prawy folder"), () => ShowInFolderRequested?.Invoke(SyncRunner.FolderTarget(job.Pairs[0].Right)), SyncRunner.CanShowFolder(job.Pairs[0].Right) ? null : L.T("folder niedostępny"));
        }
        var tree = SyncTree;
        Add(L.T("Przesuń wyżej"), () => MoveSyncWithin(job, -1), tree.CanMoveWithinGroup(job, -1) ? null : L.T("już pierwsze"));
        Add(L.T("Przesuń niżej"), () => MoveSyncWithin(job, +1), tree.CanMoveWithinGroup(job, +1) ? null : L.T("już ostatnie"));
        cm.Items.Add(SyncMoveToGroupMenu(job));
        cm.Items.Add(new Separator());
        Add(L.T("Usuń zadanie"), () => DeleteJob(job));
        OpenMenu(cm);
    }

    void MoveSyncWithin(SyncJob job, int delta)
    {
        if (SyncTree.MoveWithinGroup(job, delta)) Changed();
    }

    /// <summary>Otwarte okna synchronizacji (po id zadania) - drugie ▶ przy tym samym zadaniu tylko je pokazuje.</summary>
    readonly Dictionary<string, SyncRunDialog> _running = new();

    /// <summary>Okno synchronizacji nie blokuje programu: w trakcie analizy i kopiowania można dalej pracować.</summary>
    /// <summary>Zadanie z palety poleceń: podgląd i start.</summary>
    public void RunJobById(string id)
    {
        if (App.Config.SyncJobs.FirstOrDefault(j => j.Id == id) is { } job) RunJob(job, skipPreview: false);
    }

    void RunJob(SyncJob job, bool skipPreview) => StartJob(job, skipPreview, inBatch: false);

    /// <summary>Uruchamia zadanie (albo pokazuje już otwarte okno tego zadania) i zwraca jego okno.</summary>
    SyncRunDialog StartJob(SyncJob job, bool skipPreview, bool inBatch)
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
        var dlg = new SyncRunDialog(job, skipPreview) { AutoCloseOnSuccess = inBatch };
        dlg.JobChanged += () => ConfigChanged?.Invoke(); // oznaczone foldery celu
        dlg.Finished += _ => RefreshStatus(); // wynik przy zadaniu od razu, nie dopiero po zamknięciu okna
        _running[job.Id] = dlg;
        dlg.Closed += (_, _) =>
        {
            if (_running.GetValueOrDefault(job.Id) == dlg) _running.Remove(job.Id);
            if (dlg.Result != null)
            {
                App.Ops.Status(L.T($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}"));
                App.Ops.RefreshPanes();
            }
            Rebuild();
        };
        dlg.Show();
        return dlg;
    }

    bool _batchRunning;

    /// <summary>
    /// Uruchamia kilka zadań po kolei, bez podglądu (jak harmonogram). Okna zakończone bez błędów zamykają się
    /// same, a okna z błędem albo wstrzymane zabezpieczeniem zostają otwarte.
    /// </summary>
    void RunBatch(IReadOnlyList<SyncJob> jobs, string what)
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
        bool deletes = jobs.Any(j => j.Mode is SyncMode.Mirror or SyncMode.TwoWay);
        if (DialogOwner is not { } owner) return;
        _batchRunning = true; // już przy pytaniu: inaczej z drugiego okna dało się wystartować drugą kolejkę
        if (!Pieces.Confirm(owner, L.T("Synchronizacja"),
                L.T($"Uruchomić {what}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")} po kolei, bez podglądu zmian?\n\n")
                + string.Join("\n", jobs.Select(j => $"• {j.Name} ({SyncRunner.ModeName(j.Mode)})"))
                + (deletes ? L.T("\n\nTryby lustrzany i obustronny usuwają pliki (do kosza). Zabezpieczenia działają jak w harmonogramie: para jest wstrzymywana, gdy źródło nie istnieje albo jedna strona jest nagle pusta.") : ""),
                L.T("Uruchom"), L.T("Anuluj")))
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
                Dispatcher.BeginInvoke(Next);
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

    void EditJob(SyncJob? job, bool isNew = false, string? group = null)
    {
        isNew |= job == null;
        if (job == null && group != null) job = new SyncJob { Excludes = SyncJob.DefaultExcludes(), Group = group };
        var dlg = new SyncJobDialog(job, isNew, _cfg.SyncTargets, _cfg.SyncJobs) { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return;
        var result = dlg.Result;
        if (!SyncRunner.Store(_cfg.SyncJobs, result, isNew))
        {
            if (DialogOwner is not { } w || !Pieces.Confirm(w, L.T("Synchronizacja"),
                    L.T($"Zadanie „{PathUtil.Printable(result.Name)}” usunięto w czasie edycji.\n\nDodać je z powrotem ze zmianami z tego okna?"), L.T("Dodaj z powrotem"), L.T("Anuluj")))
                return;
            SyncRunner.Store(_cfg.SyncJobs, result, isNew: true);
        }
        ApplySchedule(result);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void ApplySchedule(SyncJob job)
    {
        try
        {
            SyncScheduler.Apply(job);
            if (job.IsScheduled) App.Ops.Status(L.T($"„{job.Name}”: {job.DescribeSchedules()} (Harmonogram zadań Windows)"));
        }
        catch (Exception ex)
        {
            try { SyncScheduler.Remove(job); } catch { }
            job.Schedules.Clear();
            Sidebar.Problem(this, L.T("Synchronizacja"), L.T("Nie udało się ustawić harmonogramu (zadanie zapisane bez terminów):\n") + ex.Message,
                L.T("Otwórz zadanie"), () => EditJob(job));
        }
    }

    void EditSyncSettings()
    {
        var dlg = new SyncSettingsDialog(_cfg.SyncTargets) { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return;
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
            Sidebar.Problem(this, L.T("Synchronizacja"), L.T($"Zadanie „{PathUtil.Printable(job.Name)}” ma otwarte okno przebiegu. Zamknij je (trwający przebieg najpierw przerwij) i usuń zadanie ponownie."),
                L.T("Pokaż okno"), () => open.Activate());
            return true;
        }
        using var free = SyncRunner.TryLock(job);
        if (free != null) return false;
        Sidebar.Problem(this, L.T("Synchronizacja"), L.T($"Zadanie „{PathUtil.Printable(job.Name)}” właśnie trwa (np. z harmonogramu). Usuń je, gdy się skończy."),
            L.T("Historia tego zadania…"), () => SyncHistoryDialog.ShowSingle(job.Id));
        return true;
    }

    void DeleteJob(SyncJob job)
    {
        if (Busy(job)) return;
        if (DialogOwner is not { } w || !Pieces.Confirm(w, L.T("Synchronizacja"),
                L.T($"Usunąć zadanie „{PathUtil.Printable(job.Name)}”?\n\nFoldery i pliki zostają nietknięte. Znika tylko zadanie (i jego wpis w harmonogramie)."), L.T("Usuń"), L.T("Anuluj")) || Busy(job))
            return;
        try { SyncScheduler.Remove(job); } catch { }
        SyncRunner.Forget(job);
        _cfg.SyncJobs.Remove(job);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void ShowLog(SyncJob job)
    {
        var text = SyncRunner.ReadLog(job);
        if (text == null)
        {
            App.Ops.Warn(L.T("To zadanie nie ma jeszcze logu."));
            return;
        }
        new ReportDialog(L.T($"Log: {job.Name}"), text, SyncRunner.LogFile(job)).Show();
    }

    void ImportFfs()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Importuj zadania z FreeFileSync"),
            Filter = L.T("Konfiguracja FreeFileSync") + " (*.ffs_gui;*.ffs_batch)|*.ffs_gui;*.ffs_batch",
            Multiselect = true,
        };
        if (dlg.ShowDialog(DialogOwner) != true) return;

        var added = new List<string>();
        var notes = new List<string>();
        bool failed = false;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var imp = FfsImport.Load(file);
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
                notes.AddRange(imp.Warnings.Select(w => $"{imp.Job.Name}: {w}"));
            }
            catch (Exception ex)
            {
                notes.Add($"{Path.GetFileName(file)}: {ex.Message}");
                failed = true;
            }
        }
        if (added.Count > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var msg = added.Count > 0 ? L.T("Zaimportowano:") + "\n" + string.Join("\n", added.Select(a => "• " + a)) : L.T("Nic nie zaimportowano.");
        if (notes.Count > 0) msg += "\n\n" + L.T("Uwagi:") + "\n" + string.Join("\n", notes.Select(n => "• " + n));
        if (failed) msg += "\n\n" + L.T("Plik, którego nie da się wczytać, otwórz we FreeFileSync, zapisz od nowa i zaimportuj jeszcze raz.");
        if (added.Count > 0) msg += L.T("\n\n▶ przy zadaniu pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz po kliknięciu w zadanie.");
        MessageBox.Show(DialogOwner, msg, L.T("Import z FreeFileSync"), MessageBoxButton.OK, notes.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}
