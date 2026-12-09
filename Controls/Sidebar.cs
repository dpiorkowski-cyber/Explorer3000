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
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;

namespace Explorer3000.Controls;

/// <summary>
/// Pasek po lewej: Ten komputer (z dyskami), folder użytkownika (z podfolderami) i Przypięte.
/// Kliknięcie otwiera folder w aktywnym panelu. Na każdy folder można upuszczać pliki.
/// </summary>
public sealed class Sidebar : UserControl
{
    const string PinFormat = "Explorer3000.PinnedIndex";

    public event Action<string>? NavigateRequested;
    public event Action<string>? OpenInNewWorkspaceRequested;
    public event Action? ConfigChanged;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new();
    readonly Grid _root = new();
    readonly Popup _dragPopup;
    readonly TextBlock _dragText;

    List<(string Name, string Root)> _drives = new();

    Point _pinPress;
    int _pinPressIndex = -1;

    public Sidebar(AppConfig cfg)
    {
        _cfg = cfg;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rows,
            Padding = new Thickness(4, 6, 4, 8),
        };

        _dragText = new TextBlock { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        var labelBorder = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 4, 9, 4), Child = _dragText };
        labelBorder.SetResourceReference(Border.BackgroundProperty, "E3AccentBrush");
        _dragPopup = new Popup
        {
            PlacementTarget = _root,
            Placement = PlacementMode.Relative,
            AllowsTransparency = true,
            IsHitTestVisible = false,
            StaysOpen = true,
            Child = labelBorder,
        };

        _root.Children.Add(scroll);
        _root.Children.Add(_dragPopup);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(3),
            Child = _root,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        Content = frame;

        DragLeave += (_, _) => HideLabel();
        FilePane.AnyDragFinished += HideLabel;

        Rebuild();
        RefreshDrives();
    }

    // =====================================================================
    // Przypięte - API dla reszty aplikacji
    // =====================================================================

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
        if (from < 0 || from >= _cfg.Pinned.Count || from == to) return;
        var item = _cfg.Pinned[from];
        _cfg.Pinned.RemoveAt(from);
        to = Math.Clamp(to, 0, _cfg.Pinned.Count);
        _cfg.Pinned.Insert(to, item);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Wczytuje listę dysków w tle (dyski sieciowe potrafią odpowiadać wolno).</summary>
    public async void RefreshDrives()
    {
        try
        {
            _drives = await Task.Run(() =>
            {
                var list = new List<(string, string)>();
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        var letter = d.Name.TrimEnd('\\');
                        string type = d.DriveType switch
                        {
                            DriveType.Fixed => "Dysk lokalny",
                            DriveType.Removable => "Dysk wymienny",
                            DriveType.Network => "Dysk sieciowy",
                            DriveType.CDRom => "Napęd CD/DVD",
                            _ => "Dysk",
                        };
                        var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? type : d.VolumeLabel;
                        list.Add(($"{label} ({letter})", d.RootDirectory.FullName));
                    }
                    catch { }
                }
                return list;
            });
            foreach (var (_, root) in _drives) ShellPathIcons.Forget(root);
            Rebuild();
        }
        catch { }
    }

    // =====================================================================
    // Budowanie listy
    // =====================================================================

    public void Rebuild()
    {
        _rows.Children.Clear();

        // --- Ten komputer + dyski
        bool pcOpen = _cfg.SidebarThisPcExpanded;
        var pcRow = MakeRow(0, "Ten komputer", null, SymbolRegular.Desktop24, pcOpen, v =>
        {
            _cfg.SidebarThisPcExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        });
        AttachNavigation(pcRow, KnownPaths.ThisPc, pinnable: false);
        _rows.Children.Add(pcRow);
        if (pcOpen)
        {
            foreach (var (name, root) in _drives)
            {
                var row = MakeRow(1, name, ShellPathIcons.Get(root), null, null, null);
                AttachNavigation(row, root, pinnable: true);
                AttachFileDrop(row, root, name, pinIndex: null);
                _rows.Children.Add(row);
            }
        }

        // --- Folder użytkownika
        bool userOpen = _cfg.SidebarUserExpanded;
        var userRow = MakeRow(0, Environment.UserName, ShellPathIcons.Get(KnownPaths.Profile), null, userOpen, v =>
        {
            _cfg.SidebarUserExpanded = v;
            Rebuild();
            ConfigChanged?.Invoke();
        });
        AttachNavigation(userRow, KnownPaths.Profile, pinnable: true);
        AttachFileDrop(userRow, KnownPaths.Profile, Environment.UserName, pinIndex: null);
        _rows.Children.Add(userRow);
        if (userOpen)
        {
            var children = new (string Name, string Path)[]
            {
                ("AppData", KnownPaths.AppData),
                ("Pobrane", KnownPaths.Downloads),
                ("Pulpit", KnownPaths.Desktop),
                ("Dokumenty", KnownPaths.Documents),
                ("Obrazy", KnownPaths.Pictures),
                ("Muzyka", KnownPaths.Music),
                ("Wideo", KnownPaths.Videos),
            };
            foreach (var (name, path) in children)
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
                var row = MakeRow(1, name, ShellPathIcons.Get(path), null, null, null);
                AttachNavigation(row, path, pinnable: true);
                AttachFileDrop(row, path, name, pinIndex: null);
                _rows.Children.Add(row);
            }
        }

        // --- Przypięte
        var header = new TextBlock
        {
            Text = "Przypięte",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 14, 6, 4),
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var headerBox = new Border { Child = header, Background = Brushes.Transparent };
        AttachPinDropZone(headerBox, header);
        _rows.Children.Add(headerBox);

        for (int i = 0; i < _cfg.Pinned.Count; i++)
        {
            var pin = _cfg.Pinned[i];
            bool exists = Directory.Exists(pin.Path);
            string name = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
            var row = MakeRow(0, name, exists ? ShellPathIcons.Get(pin.Path) : null,
                exists ? null : SymbolRegular.FolderProhibited24, null, null,
                tooltip: exists ? pin.Path : $"{pin.Path}\n(folder niedostępny)");
            if (!exists) row.Opacity = 0.55;
            AttachNavigation(row, pin.Path, pinnable: true, pin: pin);
            AttachFileDrop(row, pin.Path, name, pinIndex: i);
            AttachPinDrag(row, i);
            _rows.Children.Add(row);
        }

        var hint = new TextBlock
        {
            Text = _cfg.Pinned.Count == 0
                ? "Przeciągnij tu folder albo użyj prawego kliku → Przypnij do paska"
                : "Przeciągnij tu folder, aby go przypiąć",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 6, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var zone = new Border { Child = hint, MinHeight = 60, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        AttachPinDropZone(zone, null);
        _rows.Children.Add(zone);
    }

    Border MakeRow(int level, string text, ImageSource? icon, SymbolRegular? symbol,
        bool? expanded, Action<bool>? onToggle, string? tooltip = null)
    {
        var dock = new DockPanel { LastChildFill = true };

        FrameworkElement chevron;
        if (expanded is bool open && onToggle != null)
        {
            var tb = new TextBlock
            {
                Text = open ? "▾" : "▸",
                Width = 16,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            tb.MouseLeftButtonDown += (_, e) => e.Handled = true;
            tb.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onToggle(!open);
            };
            chevron = tb;
        }
        else
        {
            chevron = new FrameworkElement { Width = 16 };
        }
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);

        FrameworkElement iconEl = symbol is SymbolRegular sym
            ? new SymbolIcon { Symbol = sym, FontSize = 16 }
            : new Image { Source = icon, Width = 16, Height = 16 };
        iconEl.Margin = new Thickness(2, 0, 8, 0);
        iconEl.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(iconEl, Dock.Left);
        dock.Children.Add(iconEl);

        var label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + level * 16, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        return row;
    }

    // =====================================================================
    // Klik i menu kontekstowe
    // =====================================================================

    void AttachNavigation(Border row, string path, bool pinnable, PinnedFolder? pin = null)
    {
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!KnownPaths.IsThisPc(path) && !Directory.Exists(path))
            {
                App.Ops.Warn($"Folder jest niedostępny:\n{path}");
                return;
            }
            NavigateRequested?.Invoke(path);
        };

        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };

            void Add(string header, Action action, bool enabled = true)
            {
                var mi = new MenuItem { Header = header, IsEnabled = enabled };
                mi.Click += (_, _) => action();
                cm.Items.Add(mi);
            }

            bool exists = KnownPaths.IsThisPc(path) || Directory.Exists(path);
            Add("Otwórz w aktywnym panelu", () => NavigateRequested?.Invoke(path), exists);
            if (!KnownPaths.IsThisPc(path))
                Add("Otwórz w nowym obszarze", () => OpenInNewWorkspaceRequested?.Invoke(path), exists);

            if (pin != null)
            {
                cm.Items.Add(new Separator());
                Add("Zmień nazwę wyświetlaną…", () => RenamePin(pin));
                Add("Odepnij", () => Unpin(pin.Path));
            }
            else if (pinnable)
            {
                cm.Items.Add(new Separator());
                if (IsPinned(path)) Add("Odepnij z paska", () => Unpin(path));
                else Add("Przypnij do paska", () => Pin(path), exists);
            }

            cm.Items.Add(new Separator());
            Add("Pokaż w Eksploratorze Windows", () =>
            {
                try
                {
                    var args = KnownPaths.IsThisPc(path) ? "shell:MyComputerFolder" : $"\"{path}\"";
                    Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
                }
                catch { }
            }, exists);
            cm.IsOpen = true;
        };
    }

    void RenamePin(PinnedFolder pin)
    {
        var current = string.IsNullOrWhiteSpace(pin.Name) ? PathUtil.DisplayName(pin.Path) : pin.Name!;
        var dlg = new InputDialog("Nazwa na pasku", "Nazwa wyświetlana (puste = nazwa folderu):", current)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var name = dlg.Value.Trim();
        pin.Name = name.Length == 0 || name == PathUtil.DisplayName(pin.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // =====================================================================
    // Upuszczanie plików na foldery z paska
    // =====================================================================

    void AttachFileDrop(Border row, string folder, string name, int? pinIndex)
    {
        row.AllowDrop = true;

        void Over(object sender, DragEventArgs e)
        {
            e.Handled = true;

            if (e.Data.GetDataPresent(PinFormat))
            {
                // Zmiana kolejności przypiętych: tylko na inne przypięte.
                e.Effects = pinIndex != null ? DragDropEffects.Move : DragDropEffects.None;
                if (pinIndex != null) row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
                HideLabel();
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            var effect = ComputeEffect(e, paths, folder);
            e.Effects = effect;
            if (effect == DragDropEffects.None)
            {
                row.Background = Brushes.Transparent;
                HideLabel();
                return;
            }
            row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            ShowLabel(e, (effect == DragDropEffects.Copy ? "Kopiuj do: " : "Przenieś do: ") + name);
        }

        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) =>
        {
            row.Background = Brushes.Transparent;
            HideLabel();
        };
        row.Drop += (_, e) =>
        {
            e.Handled = true;
            row.Background = Brushes.Transparent;
            HideLabel();

            if (e.Data.GetData(PinFormat) is int from)
            {
                if (pinIndex is int to) MovePin(from, to);
                return;
            }
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;

            var effect = ComputeEffect(e, paths, folder);
            if (effect == DragDropEffects.None)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            bool move = effect == DragDropEffects.Move;
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            var list = paths.ToList();
            Dispatcher.InvokeAsync(() => App.Ops.TransferAsync(list, folder, move));
        };
    }

    /// <summary>Nagłówek "Przypięte" i pole pod listą: upuszczony folder zostaje przypięty.</summary>
    void AttachPinDropZone(Border zone, TextBlock? header)
    {
        zone.AllowDrop = true;

        bool Accepts(DragEventArgs e, out string[] folders)
        {
            folders = Array.Empty<string>();
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return false;
            folders = paths.Where(Directory.Exists).Where(p => !IsPinned(p)).ToArray();
            return folders.Length > 0;
        }

        void Over(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetDataPresent(PinFormat))
            {
                e.Effects = DragDropEffects.Move; // przeciągnięcie przypiętego na koniec listy
                zone.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
                HideLabel();
                return;
            }
            if (!Accepts(e, out var folders) || (e.AllowedEffects & (DragDropEffects.Copy | DragDropEffects.Link)) == 0)
            {
                e.Effects = DragDropEffects.None;
                HideLabel();
                return;
            }
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            zone.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            ShowLabel(e, folders.Length == 1 ? "Przypnij do paska" : $"Przypnij {folders.Length} foldery");
        }

        zone.DragEnter += Over;
        zone.DragOver += Over;
        zone.DragLeave += (_, _) =>
        {
            zone.Background = Brushes.Transparent;
            HideLabel();
        };
        zone.Drop += (_, e) =>
        {
            e.Handled = true;
            zone.Background = Brushes.Transparent;
            HideLabel();
            if (e.Data.GetData(PinFormat) is int from)
            {
                MovePin(from, _cfg.Pinned.Count - 1);
                return;
            }
            if (!Accepts(e, out var folders)) return;
            // Przypinanie nie rusza plików - źródło nie może niczego usuwać.
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            foreach (var f in folders)
                _cfg.Pinned.Add(new PinnedFolder { Path = PathUtil.Normalize(f) });
            Rebuild();
            ConfigChanged?.Invoke();
        };
    }

    void AttachPinDrag(Border row, int index)
    {
        row.MouseLeftButtonDown += (_, e) =>
        {
            _pinPress = e.GetPosition(this);
            _pinPressIndex = index;
        };
        row.MouseMove += (_, e) =>
        {
            if (_pinPressIndex != index || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _pinPress.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - _pinPress.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _pinPressIndex = -1;
            try
            {
                // Tylko własny format - przeciągnięcie przypiętego na panel niczego nie przeniesie.
                DragDrop.DoDragDrop(row, new DataObject(PinFormat, index), DragDropEffects.Move);
            }
            finally
            {
                HideLabel();
            }
        };
        row.MouseLeftButtonUp += (_, _) => _pinPressIndex = -1;
    }

    static DragDropEffects ComputeEffect(DragEventArgs e, string[] paths, string target)
    {
        if (!Directory.Exists(target)) return DragDropEffects.None;
        if (paths.Any(p => PathUtil.SamePath(p, target))) return DragDropEffects.None;

        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        var effect = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        if ((e.AllowedEffects & effect) == 0)
        {
            effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move
                : DragDropEffects.None;
        }
        if (effect == DragDropEffects.Move &&
            paths.All(p => PathUtil.SamePath(Path.GetDirectoryName(p.TrimEnd('\\')), target)))
            effect = DragDropEffects.None;
        return effect;
    }

    void ShowLabel(DragEventArgs e, string text)
    {
        _dragText.Text = text;
        var p = e.GetPosition(_root);
        _dragPopup.HorizontalOffset = p.X + 16;
        _dragPopup.VerticalOffset = p.Y + 22;
        if (!_dragPopup.IsOpen) _dragPopup.IsOpen = true;
    }

    void HideLabel()
    {
        if (_dragPopup.IsOpen) _dragPopup.IsOpen = false;
    }
}
