using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Pasek po lewej: Ten komputer (punkty montowania), folder domowy z podfolderami XDG i Przypięte.</summary>
public sealed class Sidebar : UserControl
{
    public event Action<string>? NavigateRequested;
    public event Action<string>? OpenInNewWorkspaceRequested;
    public event Action? ConfigChanged;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new() { Margin = new Thickness(4, 6, 4, 8) };
    List<MountInfo> _mounts = new();
    string _mountsSignature = "";

    public Sidebar(AppConfig cfg)
    {
        _cfg = cfg;
        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Look.Stroke,
            Background = Look.Card,
            Margin = new Thickness(3),
            Child = new ScrollViewer { Content = _rows },
        };
        Rebuild();
        RefreshMounts();
    }

    // ---------------------------------------------------------- przypięte

    public bool IsPinned(string path) => _cfg.Pinned.Any(p => PathUtil.SamePath(p.Path, path));

    public void Pin(string path)
    {
        if (IsPinned(path) || !Directory.Exists(path)) return;
        _cfg.Pinned.Add(new PinnedFolder { Path = PathUtil.Normalize(path) });
        Rebuild();
        ConfigChanged?.Invoke();
    }

    public void Unpin(string path)
    {
        if (_cfg.Pinned.RemoveAll(p => PathUtil.SamePath(p.Path, path)) > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
    }

    void MovePin(int from, int to)
    {
        if (from < 0 || from >= _cfg.Pinned.Count || to < 0 || to >= _cfg.Pinned.Count) return;
        (_cfg.Pinned[from], _cfg.Pinned[to]) = (_cfg.Pinned[to], _cfg.Pinned[from]);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Wczytuje punkty montowania w tle. Zwraca true, gdy lista się zmieniła (np. podłączono pendrive).</summary>
    public async void RefreshMounts()
    {
        try
        {
            var mounts = await Task.Run(() => Mounts.List());
            var sig = string.Join("|", mounts.Select(m => m.Root));
            if (sig == _mountsSignature && _mounts.Count > 0) return;
            _mountsSignature = sig;
            _mounts = mounts;
            Rebuild();
            MountsChanged?.Invoke();
        }
        catch { }
    }

    public event Action? MountsChanged;

    // ---------------------------------------------------------- budowanie

    public void Rebuild()
    {
        _rows.Children.Clear();

        // Ten komputer
        bool pcOpen = _cfg.SidebarThisPcExpanded;
        var pc = MakeRow(0, "Ten komputer", Look.Icon(Look.ComputerGeo, Look.Muted), pcOpen, v =>
        {
            _cfg.SidebarThisPcExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        });
        AttachNavigation(pc, KnownPaths.ThisPc, pinnable: false);
        _rows.Children.Add(pc);
        if (pcOpen)
        {
            foreach (var m in _mounts)
            {
                var row = MakeRow(1, m.Name, Look.Icon(Look.DriveGeo, Look.Muted), null, null, $"{m.Root}\n{Fmt.Size(m.Free)} wolne z {Fmt.Size(m.Total)}");
                AttachNavigation(row, m.Root, pinnable: true);
                AttachFileDrop(row, m.Root, m.Name);
                _rows.Children.Add(row);
            }
        }

        // Folder domowy
        bool homeOpen = _cfg.SidebarUserExpanded;
        var home = MakeRow(0, Environment.UserName, Look.Icon(Look.HomeGeo, Look.Muted), homeOpen, v =>
        {
            _cfg.SidebarUserExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        }, KnownPaths.Profile);
        AttachNavigation(home, KnownPaths.Profile, pinnable: true);
        AttachFileDrop(home, KnownPaths.Profile, Environment.UserName);
        _rows.Children.Add(home);
        if (homeOpen)
        {
            var dirs = new[]
            {
                KnownPaths.Downloads,
                KnownPaths.XdgUserDir("XDG_DESKTOP_DIR") ?? KnownPaths.Desktop,
                KnownPaths.XdgUserDir("XDG_DOCUMENTS_DIR") ?? KnownPaths.Documents,
                KnownPaths.XdgUserDir("XDG_PICTURES_DIR") ?? KnownPaths.Pictures,
                KnownPaths.XdgUserDir("XDG_MUSIC_DIR") ?? KnownPaths.Music,
                KnownPaths.XdgUserDir("XDG_VIDEOS_DIR") ?? KnownPaths.Videos,
                Path.Combine(KnownPaths.Profile, ".config"),
            };
            foreach (var dir in dirs.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct())
            {
                var name = PathUtil.DisplayName(dir);
                var row = MakeRow(1, name, Look.Icon(Look.FolderGeo, Look.BrushFor(new FileItem { Name = name, FullPath = dir, IsDirectory = true })), null, null, dir);
                AttachNavigation(row, dir, pinnable: true);
                AttachFileDrop(row, dir, name);
                _rows.Children.Add(row);
            }
        }

        // Przypięte
        var header = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 14, 6, 4),
            Child = Look.Text("Przypięte", 13, bold: true, muted: true),
        };
        AttachPinDrop(header);
        _rows.Children.Add(header);

        for (int i = 0; i < _cfg.Pinned.Count; i++)
        {
            var pin = _cfg.Pinned[i];
            bool exists = Directory.Exists(pin.Path);
            var name = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
            var row = MakeRow(0, name, Look.Icon(Look.PinGeo, exists ? Look.Accent : Look.Muted), null, null,
                exists ? pin.Path : $"{pin.Path}\n(folder niedostępny)");
            if (!exists) row.Opacity = 0.55;
            AttachNavigation(row, pin.Path, pinnable: true, pin: pin, index: i);
            AttachFileDrop(row, pin.Path, name);
            _rows.Children.Add(row);
        }

        var hint = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = 60,
            Padding = new Thickness(8, 6),
            Child = Look.Text(_cfg.Pinned.Count == 0 ? "Przeciągnij tu folder albo użyj prawego kliku → Przypnij do paska" : "Przeciągnij tu folder, aby go przypiąć", 11, muted: true),
        };
        AttachPinDrop(hint);
        _rows.Children.Add(hint);
    }

    Border MakeRow(int level, string text, Control icon, bool? expanded, Action<bool>? onToggle, string? tip = null)
    {
        var dock = new DockPanel();
        Control chevron;
        if (expanded is bool open && onToggle != null)
        {
            var t = new TextBlock { Text = open ? "▾" : "▸", Width = 16, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
            var hit = new Border { Background = Brushes.Transparent, Child = t };
            hit.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                onToggle(!open);
            };
            chevron = hit;
        }
        else
        {
            chevron = new Border { Width = 16 };
        }
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        icon.Margin = new Thickness(2, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + level * 16, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (tip != null) ToolTip.SetTip(row, tip);
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        return row;
    }

    void AttachNavigation(Border row, string path, bool pinnable, PinnedFolder? pin = null, int index = -1)
    {
        bool pressed = false;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowMenu(row, path, pinnable, pin, index);
                return;
            }
            pressed = props.IsLeftButtonPressed;
        };
        row.PointerReleased += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            if (!KnownPaths.IsThisPc(path) && !Directory.Exists(path))
            {
                App.Ops.Warn($"Folder jest niedostępny:\n{path}");
                return;
            }
            NavigateRequested?.Invoke(path);
        };
    }

    void ShowMenu(Control anchor, string path, bool pinnable, PinnedFolder? pin, int index)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool exists = KnownPaths.IsThisPc(path) || Directory.Exists(path);
        Add("Otwórz w aktywnym panelu", () => NavigateRequested?.Invoke(path), exists);
        if (!KnownPaths.IsThisPc(path)) Add("Otwórz w nowym obszarze", () => OpenInNewWorkspaceRequested?.Invoke(path), exists);
        if (pin != null)
        {
            cm.Items.Add(new Separator());
            Add("Zmień nazwę wyświetlaną…", () => RenamePin(pin));
            Add("Przesuń wyżej", () => MovePin(index, index - 1), index > 0);
            Add("Przesuń niżej", () => MovePin(index, index + 1), index < _cfg.Pinned.Count - 1);
            Add("Odepnij", () => Unpin(pin.Path));
        }
        else if (pinnable)
        {
            cm.Items.Add(new Separator());
            if (IsPinned(path)) Add("Odepnij z paska", () => Unpin(path));
            else Add("Przypnij do paska", () => Pin(path), exists);
        }
        if (!KnownPaths.IsThisPc(path))
        {
            cm.Items.Add(new Separator());
            Add("Otwórz terminal tutaj", () => Desktop.OpenTerminal(path), exists);
            Add("Analizuj zajętość…", () => DiskUsageWindow.ShowFor(path), exists);
        }
        cm.Open(anchor);
    }

    async void RenamePin(PinnedFolder pin)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var current = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        var name = (await Dialogs.Input(w, "Nazwa na pasku", "Nazwa wyświetlana (puste = nazwa folderu):", current))?.Trim();
        if (name == null) return;
        pin.Name = name.Length == 0 || name == PathUtil.DisplayName(pin.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // ---------------------------------------------------------- upuszczanie

    void AttachFileDrop(Border row, string folder, string name)
    {
        DragDrop.SetAllowDrop(row, true);
        void Over(object? sender, DragEventArgs e)
        {
            var allowed = e.DragEffects;
            var paths = FilePane.PathsFrom(e.DataTransfer);
            var effect = paths.Length == 0 ? DragDropEffects.None : FilePane.ComputeEffect(e, allowed, paths, folder);
            e.DragEffects = effect;
            e.Handled = true;
            row.Background = effect == DragDropEffects.None ? Brushes.Transparent : Look.AccentSoft;
            if (effect != DragDropEffects.None)
                App.Ops.Status((effect == DragDropEffects.Copy ? "Kopiuj do: " : "Przenieś do: ") + name);
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => row.Background = Brushes.Transparent);
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            row.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var paths = FilePane.PathsFrom(e.DataTransfer);
            if (paths.Length == 0) return;
            var effect = FilePane.ComputeEffect(e, allowed, paths, folder);
            e.Handled = true;
            if (effect == DragDropEffects.None) return;
            bool move = effect == DragDropEffects.Move;
            e.DragEffects = (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            var list = paths.ToList();
            Dispatcher.UIThread.Post(async () => await App.Ops.TransferAsync(list, folder, move));
        });
    }

    /// <summary>Nagłówek "Przypięte" i pole pod listą: upuszczony folder zostaje przypięty (pliki nie są ruszane).</summary>
    void AttachPinDrop(Border zone)
    {
        DragDrop.SetAllowDrop(zone, true);
        string[] Folders(DragEventArgs e) => FilePane.PathsFrom(e.DataTransfer).Where(Directory.Exists).Where(p => !IsPinned(p)).ToArray();
        void Over(object? sender, DragEventArgs e)
        {
            var allowed = e.DragEffects;
            var folders = Folders(e);
            e.DragEffects = folders.Length > 0 ? ((allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
            zone.Background = folders.Length > 0 ? Look.AccentSoft : Brushes.Transparent;
            if (folders.Length > 0) App.Ops.Status(folders.Length == 1 ? "Przypnij do paska" : $"Przypnij {folders.Length} foldery");
        }
        zone.AddHandler(DragDrop.DragEnterEvent, Over);
        zone.AddHandler(DragDrop.DragOverEvent, Over);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => zone.Background = Brushes.Transparent);
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            zone.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var folders = Folders(e);
            e.Handled = true;
            if (folders.Length == 0) return;
            e.DragEffects = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            foreach (var f in folders) _cfg.Pinned.Add(new PinnedFolder { Path = PathUtil.Normalize(f) });
            Rebuild();
            ConfigChanged?.Invoke();
        });
    }
}
