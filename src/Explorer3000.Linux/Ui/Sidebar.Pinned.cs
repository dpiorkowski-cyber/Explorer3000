using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using PinGroups = Explorer3000.Services.GroupTree<Explorer3000.Models.PinnedFolder>;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Przypięte” na dole paska: foldery w grupach i podgrupach (jak w ulubionych - wspólne <see cref="GroupTree{T}"/>).
/// Przeciąganie: folder na grupę = do niej, na inny folder = przed nim / za nim, na nagłówek = bez grupy na początek;
/// grupa na grupę: górne 30% przed, dolne 30% za, środek = podgrupa. Folder z panelu upuszczony na grupę
/// zostaje przypięty od razu w tej grupie.
/// </summary>
public sealed partial class Sidebar
{
    /// <summary>Przeciągany wiersz przypiętych: „p:indeks” (folder) albo „g:ścieżka” (grupa).</summary>
    static readonly DataFormat<string> PinDragFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-pin-drag");

    PinGroups PinTree => Trees.Pinned(_cfg);

    enum PinDrop { Header, Group, Item, End }

    void PinChanged()
    {
        RebuildPinned();
        ConfigChanged?.Invoke();
    }

    /// <summary>Przypina foldery (pomija już przypięte) - w grupie <paramref name="group"/>, "" = bez grupy.</summary>
    void PinFolders(IEnumerable<string> folders, string group)
    {
        var tree = PinTree;
        var dropped = folders.ToList();
        foreach (var f in dropped)
        {
            if (IsPinned(f) || PinnedPath.ForSaving(f) is not { } saved) continue;
            var pin = new PinnedFolder { Path = saved };
            _cfg.Pinned.Add(pin);
            if (group.Length > 0) tree.MoveItem(pin, group);
        }
        Rebuild();
        ConfigChanged?.Invoke();
        // Zastępuje podpowiedź z przeciągania („Przypnij do paska”), która inaczej zostawała na pasku stanu.
        App.Ops.Status(L.T($"Przypięto: {(dropped.Count == 1 ? PathUtil.DisplayName(dropped[0]) : Fmt.Count(dropped.Count))}"));
    }

    void RebuildPinned()
    {
        // układ: lista stałej wielkości przewijana w środku, wiersze mają jedną wysokość
        _pinRows.Children.Clear();
        var tree = PinTree;

        // Najpierw grupy (z podgrupami i folderami), potem foldery bez grupy - jak w ulubionych.
        void AddNode(GroupNode<PinnedFolder> node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = tree.IsCollapsed(g.Path);
                _pinRows.Children.Add(PinGroupRow(g, level + 1, collapsed));
                if (!collapsed) AddNode(g, level + 1);
            }
            for (int i = 0; i < node.Items.Count; i++)
                _pinRows.Children.Add(PinRow(node.Items[i], node.Path, i + 1 < node.Items.Count ? node.Items[i + 1] : null, level + 1));
        }
        AddNode(tree.Build(), 0);

        var hint = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = 60,
            Padding = new Thickness(24, 6, 8, 6),
            Child = Look.Text(_cfg.Pinned.Count == 0 ? L.T("Przeciągnij tu folder albo użyj prawego kliku → Przypnij do paska bocznego") : L.T("Przeciągnij tu folder, aby go przypiąć"), 11, muted: true),
        };
        AttachPinTarget(hint, PinDrop.End, "");
        _pinRows.Children.Add(hint);
    }

    Border PinRow(PinnedFolder pin, string group, PinnedFolder? next, int level)
    {
        bool exists = Available(pin.Path);
        var name = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        // Folder na serwerze ma znak dysku sieciowego, jak udziały w sekcji „Sieć”.
        var icon = RemotePath.IsRemote(pin.Path) ? Look.Symbol(Look.Sym.MapDrive, 16, Look.AccentText) : Look.Icon(Look.FolderGeo, exists ? Look.FolderBrush : Look.Muted);
        var row = MakeRow(level, name, icon, null, null,
            exists ? pin.Path : L.T($"{pin.Path}\n(folder niedostępny)"));
        if (!exists) row.Opacity = 0.55;
        AttachNavigation(row, pin.Path, pinnable: true, pin: pin);
        // Najpierw przestawianie przypiętych (oznacza zdarzenie jako obsłużone), potem upuszczanie plików do folderu.
        AttachPinTarget(row, PinDrop.Item, group, pin, next);
        AttachFileDrop(row, pin.Path, name);
        PinDragSource(row, "p:" + _cfg.Pinned.IndexOf(pin));
        return row;
    }

    /// <summary>Wiersz grupy: kliknięcie zwija / rozwija, prawy klik - menu, można go przeciągać i upuszczać na nim.</summary>
    Border PinGroupRow(GroupNode<PinnedFolder> g, int level, bool collapsed)
    {
        void Toggle() => SetPinGroupCollapsed(g.Path, !collapsed);
        var row = MakeRow(level, g.Name, Look.Icon(Look.FolderGeo, Look.AccentText), !collapsed, _ => Toggle(),
            L.T($"{g.Path.Replace("/", " › ")}\n{FolderCount(g.Total)}\nPrzeciągnij tu folder albo grupę, żeby włożyć do grupy"));
        OnLeft(row, Toggle);
        OnRight(row, () => ShowPinGroupMenu(row, g, collapsed));
        PinDragSource(row, "g:" + g.Path);
        AttachPinTarget(row, PinDrop.Group, g.Path);
        return row;
    }

    static string FolderCount(int n) =>
        n + " " + L.Pl(n, "folder", "foldery", "folderów");

    // ---------------------------------------------------------- menu

    /// <summary>Prawy klik na nagłówku „Przypięte”.</summary>
    void ShowPinnedHeaderMenu(Control anchor)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var none = _cfg.PinnedGroups.Count > 0 ? null : L.T("nie ma jeszcze grup");
        Add(L.T("Nowa grupa…"), () => _ = NewPinGroup(""));
        cm.Items.Add(new Separator());
        Add(L.T("Rozwiń wszystkie grupy"), () => SetAllPinGroups(false), none);
        Add(L.T("Zwiń wszystkie grupy"), () => SetAllPinGroups(true), none);
        cm.Open(anchor);
    }

    void ShowPinGroupMenu(Control anchor, GroupNode<PinnedFolder> g, bool collapsed)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(collapsed ? L.T("Rozwiń") : L.T("Zwiń"), () => SetPinGroupCollapsed(g.Path, !collapsed));
        Add(L.T("Nowa podgrupa…"), () => _ = NewPinGroup(g.Path));
        Add(L.T("Zmień nazwę…"), () => RenamePinGroup(g.Path));
        cm.Items.Add(new Separator());
        Add(g.Total > 0 ? L.T("Usuń grupę (foldery zostają przypięte)") : L.T("Usuń grupę"), () => DeletePinGroup(g.Path));
        cm.Open(anchor);
    }

    /// <summary>„Przenieś do grupy ▸” z listą wszystkich grup (wcięte jak w drzewie) i „Bez grupy”.</summary>
    MenuItem PinMoveToGroupMenu(PinnedFolder pin)
    {
        var parent = new MenuItem { Header = L.T("Przenieś do grupy") };
        var current = pin.Group ?? "";
        void Item(string header, string group)
        {
            // TextBlock, nie tekst: „_” w nazwie grupy nie może zostać skrótem klawiszowym.
            var mi = new MenuItem
            {
                // ✓ mówi, czemu pozycja jest szara: folder już tu jest.
                Header = new TextBlock { Text = current.Equals(group, StringComparison.OrdinalIgnoreCase) ? "✓ " + header : header, Margin = new Thickness(12 * group.Count(c => c == '/'), 0, 0, 0) },
                IsEnabled = !current.Equals(group, StringComparison.OrdinalIgnoreCase),
            };
            mi.Click += (_, _) =>
            {
                if (PinTree.MoveItem(pin, group)) PinChanged();
            };
            parent.Items.Add(mi);
        }
        Item(L.T("Bez grupy"), "");
        if (_cfg.PinnedGroups.Count > 0) parent.Items.Add(new Separator());
        foreach (var g in _cfg.PinnedGroups)
            Item(PinGroups.LeafOf(g), g);
        var create = new MenuItem { Header = L.T("Nowa grupa…") };
        create.Click += async (_, _) =>
        {
            if (await NewPinGroup("") is string g && PinTree.MoveItem(pin, g)) PinChanged();
        };
        parent.Items.Add(new Separator());
        parent.Items.Add(create);
        return parent;
    }

    void MovePinWithin(PinnedFolder pin, int delta)
    {
        if (PinTree.MoveWithinGroup(pin, delta)) PinChanged();
    }

    void SetPinGroupCollapsed(string path, bool collapsed)
    {
        PinTree.SetCollapsed(path, collapsed);
        PinChanged();
    }

    void SetAllPinGroups(bool collapsed)
    {
        PinTree.SetAllCollapsed(collapsed);
        PinChanged();
    }

    /// <summary>Pyta o nazwę i tworzy grupę w <paramref name="parent"/>; zwraca jej ścieżkę albo null.</summary>
    async Task<string?> NewPinGroup(string parent)
    {
        var name = await AskPinGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "", text => PinTree.HasGroup(In(text)));
        if (name == null) return null;
        var path = In(name);
        string In(string leaf) => parent.Length == 0 ? leaf : parent + "/" + leaf;
        if (!PinTree.AddGroup(path)) return null;
        // Nową grupę ma być widać - także gdy całe „Przypięte” było zwinięte.
        if (_cfg.SidebarPinnedCollapsed)
        {
            _cfg.SidebarPinnedCollapsed = false;
            ApplyPinnedLayout();
        }
        PinChanged();
        return _cfg.PinnedGroups.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    async void RenamePinGroup(string path)
    {
        var leaf = PinGroups.LeafOf(path);
        var name = await AskPinGroupName(L.T("Zmień nazwę grupy"), leaf);
        if (name == null || name == leaf) return;
        var parent = PinGroups.ParentOf(path);
        var to = parent.Length == 0 ? name : parent + "/" + name;
        var tree = PinTree;
        bool exists = !to.Equals(path, StringComparison.OrdinalIgnoreCase) && tree.HasGroup(to);
        if (exists && (OwnerWindow is not { } w ||
                       !await Dialogs.Confirm(w, L.T("Przypięte"), L.T($"Grupa „{name}” już tu jest. Połączyć obie grupy?"), L.T("Połącz grupy"), L.T("Anuluj"))))
            return;
        if (tree.RenameGroup(path, to)) PinChanged();
    }

    /// <summary>Usuwa grupę; jej foldery i podgrupy przechodzą poziom wyżej (nic nie zostaje odpięte).</summary>
    async void DeletePinGroup(string path)
    {
        if (OwnerWindow is not { } owner || !await Dialogs.Confirm(owner, L.T("Usuń grupę"),
                L.T($"Usunąć grupę „{PinGroups.LeafOf(path)}”?\nZniknie tylko sama grupa. Jej foldery i podgrupy zostaną przypięte, poziom wyżej."),
                L.T("Usuń grupę"), L.T("Anuluj"))) return;
        PinTree.DeleteGroup(path);
        var parent = PinGroups.ParentOf(path);
        App.Ops.Status(parent.Length == 0
            ? L.T($"Usunięto grupę „{PinGroups.LeafOf(path)}” - jej foldery są teraz bez grupy")
            : L.T($"Usunięto grupę „{PinGroups.LeafOf(path)}” - jej zawartość przeszła do „{PinGroups.LeafOf(parent)}”"));
        PinChanged();
    }

    /// <summary>Nazwa grupy bez „/” (to separator podgrup); null = anulowano.</summary>
    async Task<string?> AskPinGroupName(string title, string current, Func<string, bool>? taken = null)
    {
        if (OwnerWindow is not { } w) return null;
        return (await Dialogs.Input(w, title, L.T("Nazwa grupy:"), current, ok: current.Length == 0 ? L.T("Utwórz") : L.T("Zmień nazwę"), check: text => NameRules.Group(text, taken)))?.Trim();
    }

    // ---------------------------------------------------------- przeciąganie i upuszczanie

    /// <summary>Wiersz folderu albo grupy da się przeciągnąć. Po przeciągnięciu puszczenie nie liczy się jako kliknięcie.</summary>
    static void PinDragSource(Border row, string payload)
    {
        PointerPressedEventArgs? press = null;
        Point start = default;
        bool dragged = false;
        row.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            press = e;
            start = e.GetPosition(row);
            dragged = false;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        row.PointerMoved += async (_, e) =>
        {
            if (press == null || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            var pe = press;
            press = null;
            dragged = true;
            // Tylko własny format - przeciągnięcie przypiętego na panel niczego nie przeniesie.
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(PinDragFormat, payload));
            try { await DragDrop.DoDragDropAsync(pe, data, DragDropEffects.Move); }
            catch { }
        };
        // Tunel idzie przed nawigacją i zwijaniem: puszczenie po przeciągnięciu nie otwiera folderu ani nie zwija grupy.
        row.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            press = null;
            if (!dragged) return;
            dragged = false;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    static string PinGroupLabel(string group) => group.Length == 0 ? L.T("bez grupy") : L.T($"do „{PinGroups.LeafOf(group)}”");

    // Całe zdania (nie „Przenieś ” + etykieta grupy), żeby dało się je przetłumaczyć.
    static string MoveLabel(string group) => group.Length == 0 ? L.T("Przenieś bez grupy") : L.T($"Przenieś do „{PinGroups.LeafOf(group)}”");
    static string MoveGroupLabel(string group) => group.Length == 0 ? L.T("Przenieś grupę bez grupy") : L.T($"Przenieś grupę do „{PinGroups.LeafOf(group)}”");
    static string SubgroupLabel(string group) => group.Length == 0 ? L.T("Zrób podgrupę bez grupy") : L.T($"Zrób podgrupę do „{PinGroups.LeafOf(group)}”");

    /// <summary>
    /// Cel upuszczenia w „Przypiętych”. Przeciągnięty wiersz (folder albo grupa) robi to, co mówi plan; na nagłówek,
    /// grupę i pole pod listą można też upuścić foldery z panelu - zostają przypięte (w grupie, gdy to grupa).
    /// Zdarzenia przeciągania w Avalonii tylko się wynurzają, więc te procedury są dodane przed AttachFileDrop.
    /// </summary>
    void AttachPinTarget(Border row, PinDrop kind, string group, PinnedFolder? pin = null, PinnedFolder? next = null)
    {
        DragDrop.SetAllowDrop(row, true);

        void Mark(int mode) // 0 nic, 1 kreska nad, 2 kreska pod, 3 podświetlenie
        {
            DropLine(row, mode is 1 or 2 ? mode : 0);
            row.Background = mode == 3 ? Look.AccentSoft : Brushes.Transparent;
        }

        // Co zrobi upuszczenie przeciąganego wiersza: opis, znacznik i zmiana konfiguracji; null = tu nie wolno.
        (string Label, int Mark, Func<bool> Apply)? Plan(DragEventArgs e)
        {
            if (e.DataTransfer.TryGetValue(PinDragFormat) is not { Length: > 2 } s) return null;
            var tree = PinTree;
            double y = e.GetPosition(row).Y, h = Math.Max(1, row.Bounds.Height);
            if (s.StartsWith("p:"))
            {
                if (!int.TryParse(s[2..], out var i) || i < 0 || i >= _cfg.Pinned.Count) return null;
                var it = _cfg.Pinned[i];
                switch (kind)
                {
                    case PinDrop.Item:
                    {
                        if (ReferenceEquals(it, pin)) return null;
                        bool below = y > h / 2;
                        var before = below ? next : pin;
                        if (ReferenceEquals(before, it)) return null; // już tam jest
                        return (MoveLabel(group), below ? 2 : 1, () => tree.MoveItem(it, group, before));
                    }
                    case PinDrop.Group:
                        return (MoveLabel(group), 3, () => tree.MoveItem(it, group));
                    case PinDrop.Header:
                    {
                        var first = _cfg.Pinned.FirstOrDefault(f => string.IsNullOrEmpty(f.Group));
                        if (ReferenceEquals(first, it)) return null;
                        return (L.T("Przenieś na początek (bez grupy)"), 3, () => tree.MoveItem(it, "", first));
                    }
                    default:
                        return (L.T("Przenieś na koniec (bez grupy)"), 3, () => tree.MoveItem(it, ""));
                }
            }
            if (!s.StartsWith("g:")) return null;
            var g = s[2..];
            switch (kind)
            {
                case PinDrop.Item:
                    // Na folder w grupie: grupa staje się podgrupą tej grupy.
                    if (group.Length > 0 && PinGroups.CanPlaceGroupInto(g, group) &&
                        !PinGroups.ParentOf(g).Equals(group, StringComparison.OrdinalIgnoreCase))
                        return (MoveGroupLabel(group), 3, () => tree.PlaceGroupInto(g, group));
                    return null;
                case PinDrop.Group:
                    if (g.Equals(group, StringComparison.OrdinalIgnoreCase)) return null;
                    // Górne 30% wiersza = przed, dolne 30% = za, środek = do środka (podgrupa).
                    if (y < h * 0.3 && PinGroups.CanPlaceGroup(g, group))
                        return (L.T($"Przed „{PinGroups.LeafOf(group)}”"), 1, () => tree.PlaceGroup(g, group, after: false));
                    if (y > h * 0.7 && PinGroups.CanPlaceGroup(g, group))
                        return (L.T($"Za „{PinGroups.LeafOf(group)}”"), 2, () => tree.PlaceGroup(g, group, after: true));
                    if (PinGroups.CanPlaceGroupInto(g, group))
                        return (SubgroupLabel(group), 3, () => tree.PlaceGroupInto(g, group));
                    return null;
                case PinDrop.Header:
                {
                    var first = _cfg.PinnedGroups.FirstOrDefault(x => !x.Contains('/'));
                    if (first == null || first.Equals(g, StringComparison.OrdinalIgnoreCase)) return null;
                    return (L.T("Przenieś grupę na początek"), 3, () => tree.PlaceGroup(g, first, after: false));
                }
                default:
                    return PinGroups.CanPlaceGroupInto(g, "")
                        ? (L.T("Przenieś grupę na najwyższy poziom"), 3, () => tree.PlaceGroupInto(g, ""))
                        : null;
            }
        }

        // Foldery z panelu (tylko na nagłówek, grupę i pole pod listą; na folderze działa kopiowanie do niego).
        string[] Folders(DragEventArgs e) => kind == PinDrop.Item
            ? Array.Empty<string>()
            : FilePane.FoldersFrom(e.DataTransfer).Where(p => !IsPinned(p)).ToArray();

        void Over(object? sender, DragEventArgs e)
        {
            if (e.DataTransfer.TryGetValue(PinDragFormat) != null)
            {
                e.Handled = true;
                if (Plan(e) is not { } plan)
                {
                    e.DragEffects = DragDropEffects.None;
                    Mark(0);
                    return;
                }
                e.DragEffects = DragDropEffects.Move;
                Mark(plan.Mark);
                App.Ops.Status(plan.Label);
                return;
            }
            if (kind == PinDrop.Item) return; // pliki na folder - AttachFileDrop
            var allowed = e.DragEffects;
            var folders = Folders(e);
            e.DragEffects = folders.Length > 0 ? ((allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
            Mark(folders.Length > 0 ? 3 : 0);
            var where = kind == PinDrop.Group ? $" ({PinGroupLabel(group)})" : "";
            if (folders.Length > 0) App.Ops.Status((folders.Length == 1 ? L.T("Przypnij do paska bocznego") : L.T($"Przypnij {folders.Length} {L.Pl(folders.Length, "folder", "foldery", "folderów")}")) + where);
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Mark(0));
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.DataTransfer.TryGetValue(PinDragFormat) != null)
            {
                e.Handled = true;
                Mark(0);
                if (Plan(e) is { } plan)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (plan.Apply()) PinChanged();
                    });
                return;
            }
            if (kind == PinDrop.Item) return;
            Mark(0);
            var allowed = e.DragEffects;
            var folders = Folders(e);
            e.Handled = true;
            if (folders.Length == 0) return;
            // Przypinanie nie rusza plików - źródło nie może niczego usuwać.
            e.DragEffects = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            var target = kind == PinDrop.Group ? group : "";
            Dispatcher.UIThread.Post(() => PinFolders(folders, target));
        });
    }
}
