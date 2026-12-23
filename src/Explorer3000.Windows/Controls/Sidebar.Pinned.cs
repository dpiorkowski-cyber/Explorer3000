using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using PinGroups = Explorer3000.Services.GroupTree<Explorer3000.Models.PinnedFolder>;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Explorer3000.Controls;

/// <summary>
/// „Przypięte” na dole paska: foldery w grupach i podgrupach (jak w ulubionych - wspólne <see cref="GroupTree{T}"/>).
/// Przeciąganie: folder na grupę = do niej, na inny folder = przed nim / za nim, na nagłówek = bez grupy na początek;
/// grupa na grupę: górne 30% przed, dolne 30% za, środek = podgrupa. Folder z panelu upuszczony na grupę
/// zostaje przypięty od razu w tej grupie.
/// </summary>
public sealed partial class Sidebar
{
    /// <summary>Przeciągany wiersz przypiętych: „p:indeks” (folder) albo „g:ścieżka” (grupa).</summary>
    const string PinFormat = "Explorer3000.PinnedDrag";

    Point _pinPress;
    Border? _pinPressRow;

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
        foreach (var f in folders)
        {
            if (IsPinned(f)) continue;
            var pin = new PinnedFolder { Path = PathUtil.Normalize(f) };
            _cfg.Pinned.Add(pin);
            if (group.Length > 0) tree.MoveItem(pin, group);
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void RebuildPinned()
    {
        _pinRows.Children.Clear();
        var tree = PinTree;

        // Najpierw grupy (z podgrupami i folderami), potem foldery bez grupy - jak w ulubionych.
        void AddNode(GroupNode<PinnedFolder> node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = tree.IsCollapsed(g.Path);
                _pinRows.Children.Add(PinGroupRow(g, level, collapsed));
                if (!collapsed) AddNode(g, level + 1);
            }
            for (int i = 0; i < node.Items.Count; i++)
                _pinRows.Children.Add(PinRow(node.Items[i], node.Path, i + 1 < node.Items.Count ? node.Items[i + 1] : null, level));
        }
        AddNode(tree.Build(), 0);

        var hint = new TextBlock
        {
            Text = _cfg.Pinned.Count == 0
                ? L.T("Przeciągnij tu folder albo użyj prawego kliku → Przypnij do paska")
                : L.T("Przeciągnij tu folder, aby go przypiąć"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 6, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var zone = new Border { Child = hint, MinHeight = 60, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        AttachPinTarget(zone, PinDrop.End, "");
        _pinRows.Children.Add(zone);
    }

    Border PinRow(PinnedFolder pin, string group, PinnedFolder? next, int level)
    {
        bool exists = Available(pin.Path);
        string name = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        // Ikona powłoki dla ścieżki sieciowej odpytuje serwer - zamiast niej symbol. Tak samo, póki dysk nie
        // odpowiedział (dysk sieciowy z literą).
        bool net = IsNetwork(pin.Path);
        bool iconLater = !net && !KnownPaths.IsThisPc(pin.Path) && !FolderProbe.Shared.Known(pin.Path);
        var row = MakeRow(level, name, exists && !net && !iconLater ? ShellPathIcons.Get(pin.Path) : null,
            !exists ? SymbolRegular.FolderProhibited24 : net ? SymbolRegular.FolderGlobe20 : iconLater ? SymbolRegular.Folder24 : null, null, null,
            tooltip: exists ? pin.Path : L.T($"{pin.Path}\n(folder niedostępny)"));
        if (!exists) row.Opacity = 0.55;
        AttachNavigation(row, pin.Path, pinnable: true, pin: pin);
        // Najpierw przestawianie przypiętych (oznacza zdarzenie jako obsłużone), potem upuszczanie plików do folderu.
        AttachPinTarget(row, PinDrop.Item, group, pin, next);
        AttachFileDrop(row, pin.Path, name);
        AttachPinDrag(row, "p:" + _cfg.Pinned.IndexOf(pin));
        return row;
    }

    /// <summary>Wiersz grupy: kliknięcie zwija / rozwija, prawy klik - menu, można go przeciągać i upuszczać na nim.</summary>
    Border PinGroupRow(GroupNode<PinnedFolder> g, int level, bool collapsed)
    {
        void Toggle() => SetPinGroupCollapsed(g.Path, !collapsed);
        var row = MakeRow(level, g.Name, null, collapsed ? SymbolRegular.Folder24 : SymbolRegular.FolderOpen24, !collapsed, _ => Toggle(),
            tooltip: L.T($"{g.Path.Replace("/", " › ")}\n{FolderCount(g.Total)}\nPrzeciągnij tu folder albo grupę, żeby włożyć do grupy"));
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Toggle();
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowPinGroupMenu(row, g, collapsed);
        };
        AttachPinDrag(row, "g:" + g.Path);
        AttachPinTarget(row, PinDrop.Group, g.Path);
        return row;
    }

    static string FolderCount(int n) =>
        n + " " + L.Pl(n, "folder", "foldery", "folderów");

    // =====================================================================
    // Menu
    // =====================================================================

    /// <summary>Prawy klik na nagłówku „Przypięte”.</summary>
    void ShowPinnedHeaderMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool any = _cfg.PinnedGroups.Count > 0;
        Add(L.T("Nowa grupa…"), () => NewPinGroup(""));
        cm.Items.Add(new Separator());
        Add(L.T("Rozwiń wszystkie grupy"), () => SetAllPinGroups(false), any);
        Add(L.T("Zwiń wszystkie grupy"), () => SetAllPinGroups(true), any);
        cm.IsOpen = true;
    }

    void ShowPinGroupMenu(FrameworkElement anchor, GroupNode<PinnedFolder> g, bool collapsed)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(collapsed ? L.T("Rozwiń") : L.T("Zwiń"), () => SetPinGroupCollapsed(g.Path, !collapsed));
        Add(L.T("Nowa podgrupa…"), () => NewPinGroup(g.Path));
        Add(L.T("Zmień nazwę…"), () => RenamePinGroup(g.Path));
        cm.Items.Add(new Separator());
        Add(g.Total > 0 ? L.T("Usuń grupę (foldery zostają przypięte)") : L.T("Usuń grupę"), () => DeletePinGroup(g.Path));
        cm.IsOpen = true;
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
                Header = new TextBlock { Text = header, Margin = new Thickness(12 * group.Count(c => c == '/'), 0, 0, 0) },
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
        create.Click += (_, _) =>
        {
            if (NewPinGroup("") is string g && PinTree.MoveItem(pin, g)) PinChanged();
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
    string? NewPinGroup(string parent)
    {
        var name = AskPinGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "");
        if (name == null) return null;
        var path = parent.Length == 0 ? name : parent + "/" + name;
        if (!PinTree.AddGroup(path))
        {
            App.Ops.Warn(L.T($"Grupa „{name}” już tu jest."));
            return null;
        }
        // Nowa grupa ma być widać - także gdy całe „Przypięte” było zwinięte.
        if (_cfg.SidebarPinnedCollapsed)
        {
            _cfg.SidebarPinnedCollapsed = false;
            ApplyPinnedLayout();
        }
        PinChanged();
        return _cfg.PinnedGroups.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    void RenamePinGroup(string path)
    {
        var leaf = PinGroups.LeafOf(path);
        var name = AskPinGroupName(L.T("Nazwa grupy"), leaf);
        if (name == null || name == leaf) return;
        var parent = PinGroups.ParentOf(path);
        var to = parent.Length == 0 ? name : parent + "/" + name;
        var tree = PinTree;
        bool exists = !to.Equals(path, StringComparison.OrdinalIgnoreCase) && tree.HasGroup(to);
        if (exists && MessageBox.Show(Window.GetWindow(this), L.T($"Grupa „{name}” już tu jest. Połączyć obie grupy?"),
                L.T("Przypięte"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (tree.RenameGroup(path, to)) PinChanged();
    }

    /// <summary>Usuwa grupę; jej foldery i podgrupy przechodzą poziom wyżej (nic nie zostaje odpięte).</summary>
    void DeletePinGroup(string path)
    {
        PinTree.DeleteGroup(path);
        var parent = PinGroups.ParentOf(path);
        App.Ops.Status(parent.Length == 0
            ? L.T($"Usunięto grupę „{PinGroups.LeafOf(path)}” - jej foldery są teraz bez grupy")
            : L.T($"Usunięto grupę „{PinGroups.LeafOf(path)}” - jej zawartość przeszła do „{PinGroups.LeafOf(parent)}”"));
        PinChanged();
    }

    /// <summary>Nazwa grupy bez „/” (to separator podgrup); null = anulowano.</summary>
    string? AskPinGroupName(string title, string current)
    {
        while (true)
        {
            var dlg = new InputDialog(title, L.T("Nazwa grupy:"), current) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return null;
            var name = dlg.Value.Trim();
            if (name.Length == 0) return null;
            if (!name.Contains('/') && !name.Contains('\\')) return name;
            App.Ops.Warn(L.T("Nazwa grupy nie może zawierać znaków / ani \\.\nPodgrupę zrobisz z menu grupy albo przeciągając grupę na grupę."));
            current = name.Replace("/", " ").Replace("\\", " ");
        }
    }

    // =====================================================================
    // Przeciąganie i upuszczanie
    // =====================================================================

    void AttachPinDrag(Border row, string payload)
    {
        row.MouseLeftButtonDown += (_, e) =>
        {
            _pinPress = e.GetPosition(this);
            _pinPressRow = row;
        };
        row.MouseMove += (_, e) =>
        {
            if (_pinPressRow != row || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _pinPress.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _pinPress.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _pinPressRow = null;
            try
            {
                // Tylko własny format - przeciągnięcie przypiętego na panel niczego nie przeniesie.
                DragDrop.DoDragDrop(row, new DataObject(PinFormat, payload), DragDropEffects.Move);
            }
            finally
            {
                HideLabel();
            }
        };
        row.MouseLeftButtonUp += (_, _) => _pinPressRow = null;
    }

    static string PinGroupLabel(string group) => group.Length == 0 ? L.T("bez grupy") : L.T($"do „{PinGroups.LeafOf(group)}”");

    // Całe zdania (nie „Przenieś ” + etykieta grupy), żeby dało się je przetłumaczyć.
    static string MoveLabel(string group) => group.Length == 0 ? L.T("Przenieś bez grupy") : L.T($"Przenieś do „{PinGroups.LeafOf(group)}”");
    static string MoveGroupLabel(string group) => group.Length == 0 ? L.T("Przenieś grupę bez grupy") : L.T($"Przenieś grupę do „{PinGroups.LeafOf(group)}”");
    static string SubgroupLabel(string group) => group.Length == 0 ? L.T("Zrób podgrupę bez grupy") : L.T($"Zrób podgrupę do „{PinGroups.LeafOf(group)}”");

    /// <summary>
    /// Cel upuszczenia w „Przypiętych”. Przeciągnięty wiersz (folder albo grupa) robi to, co mówi plan; na nagłówek,
    /// grupę i pole pod listą można też upuścić foldery z panelu - zostają przypięte (w grupie, gdy to grupa).
    /// </summary>
    void AttachPinTarget(Border row, PinDrop kind, string group, PinnedFolder? pin = null, PinnedFolder? next = null)
    {
        row.AllowDrop = true;
        var basePadding = row.Padding;

        void Mark(int mode) // 0 nic, 1 kreska nad, 2 kreska pod, 3 podświetlenie
        {
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
            row.Background = Brushes.Transparent;
            if (mode == 0) return;
            if (mode == 3)
            {
                row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
                return;
            }
            row.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
            bool up = mode == 1;
            row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            row.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }

        // Co zrobi upuszczenie przeciąganego wiersza: opis, znacznik i zmiana konfiguracji; null = tu nie wolno.
        (string Label, int Mark, Func<bool> Apply)? Plan(DragEventArgs e)
        {
            if (e.Data.GetData(PinFormat) is not string s || s.Length < 3) return null;
            var tree = PinTree;
            double y = e.GetPosition(row).Y, h = Math.Max(1, row.ActualHeight);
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
        bool Accepts(DragEventArgs e, out string[] folders)
        {
            folders = Array.Empty<string>();
            if (kind == PinDrop.Item || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return false;
            folders = paths.Where(Directory.Exists).Where(p => !IsPinned(p)).ToArray();
            return folders.Length > 0;
        }

        void Over(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(PinFormat))
            {
                e.Handled = true;
                if (Plan(e) is not { } plan)
                {
                    e.Effects = DragDropEffects.None;
                    Mark(0);
                    HideLabel();
                    return;
                }
                e.Effects = DragDropEffects.Move;
                Mark(plan.Mark);
                ShowLabel(e, plan.Label);
                return;
            }
            if (kind == PinDrop.Item) return; // pliki na folder - AttachFileDrop
            e.Handled = true;
            if (!Accepts(e, out var folders) || (e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Link)) == 0)
            {
                e.Effects = DragDropEffects.None;
                Mark(0);
                HideLabel();
                return;
            }
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            Mark(3);
            var where = kind == PinDrop.Group ? $" ({PinGroupLabel(group)})" : "";
            ShowLabel(e, (folders.Length == 1 ? L.T("Przypnij do paska") : L.T($"Przypnij {folders.Length} {L.Pl(folders.Length, "folder", "foldery", "folderów")}")) + where);
        }

        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) =>
        {
            Mark(0);
            HideLabel();
        };
        row.Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(PinFormat))
            {
                e.Handled = true;
                Mark(0);
                HideLabel();
                if (Plan(e) is { } plan)
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (plan.Apply()) PinChanged();
                    });
                return;
            }
            if (kind == PinDrop.Item) return;
            e.Handled = true;
            Mark(0);
            HideLabel();
            if (!Accepts(e, out var folders)) return;
            // Przypinanie nie rusza plików - źródło nie może niczego usuwać.
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            var target = kind == PinDrop.Group ? group : "";
            Dispatcher.InvokeAsync(() => PinFolders(folders, target));
        };
    }
}
