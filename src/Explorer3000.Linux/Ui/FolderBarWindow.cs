using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Services.X11;
using Explorer3000.Services;
using Explorer3000.Services.Portal;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Pasek obok okna „Otwórz / Zapisz” innego programu (X11): kolumny folderów jak w wersji Windows - sekcje paska
/// bocznego (Ten komputer, katalog domowy, Chmura, Sieć), przypięte (z grupami) i otwarte w Explorer3000.
/// Bez ramki, na wierzchu, bez zabierania fokusu przy pokazaniu. Klik w GTK3 przełącza folder okna (XTest),
/// w pozostałych kopiuje ścieżkę do schowka. Gdy kolumny nie mieszczą się obok okna, zawijają się do kolejnego
/// rzędu, a gdy i to za mało - przewijają.
/// </summary>
public sealed class FolderBarWindow : Window
{
    /// <summary>Wysokość wiersza i liczba wierszy kolumny, powyżej której kolumna się przewija.</summary>
    const double RowHeight = 26, RowsPerColumn = 8;
    const double ColumnWidth = 190;

    static readonly IBrush FolderBrush = Look.FolderBrush;

    readonly FolderBarWatcher _watcher;
    readonly WrapPanel _columns = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _hint = Steady.Lines(Look.Text("", 11, muted: true), 3);
    ForeignDialog? _dialog;
    IntPtr _hiddenFor;
    bool _registered;
    string _signature = "";
    bool _sized;

    // Punkty montowania z ostatniego odczytu w tle (odczyt może trwać przy zawieszonym udziale sieciowym).
    List<MountInfo> _mounts = new();
    List<GvfsMount> _gvfs = new();
    bool _loadingMounts;

    public FolderBarWindow(FolderBarWatcher watcher)
    {
        _watcher = watcher;
        Title = L.T("Explorer3000 - foldery");
        WindowDecorations = WindowDecorations.None;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 2 * ColumnWidth + 40;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var header = new DockPanel { Margin = new Thickness(10, 6, 4, 6) };
        var close = new Button { Content = Look.Symbol(Look.Sym.Dismiss, 12), Padding = new Thickness(6, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(close, L.T("Ukryj przy tym oknie"));
        close.Click += (_, _) =>
        {
            _hiddenFor = _dialog?.Xid ?? IntPtr.Zero;
            Hide();
        };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(Look.Text(L.T("Explorer3000: przejdź do folderu"), 11, muted: true));

        _hint.Margin = new Thickness(10, 2, 10, 8);
        _hint.Width = ColumnWidth - 10;
        _hint.HorizontalAlignment = HorizontalAlignment.Left;
        _columns.Margin = new Thickness(4, 0, 4, 0);

        // DockPanel, nie StackPanel: przewijanie kolumn dostaje resztę wysokości (MaxHeight okna), a nie nieskończoność.
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_hint, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(_hint);
        root.Children.Add(new ScrollViewer
        {
            Content = _columns,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        Content = new Border
        {
            BorderBrush = Look.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = root,
        };
        Opened += (_, _) => RegisterHandle();
        // Rozmiar znany dopiero po układzie (zmiana kolumn, zawijanie): pasek ustawia się ponownie przy oknie.
        SizeChanged += (_, _) =>
        {
            if (_dialog != null && IsVisible) Place(_dialog);
        };
        RefreshMounts(); // od razu, żeby pierwszy pasek miał już „Ten komputer”, „Chmurę” i „Sieć”
        FolderProbe.Shared.Changed += OnFoldersChanged;
        Closed += (_, _) => FolderProbe.Shared.Changed -= OnFoldersChanged;
    }

    void OnFoldersChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_dialog is not { } d || d.Xid == _hiddenFor) return;
        Fill();
        if (IsVisible) Place(d);
    });

    void RegisterHandle()
    {
        if (_registered) return;
        if (TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero)
        {
            _watcher.AddOwnWindow(h);
            _registered = true;
        }
    }

    /// <summary>Nowy stan z obserwatora (wątek UI).</summary>
    public void Update(ForeignDialog? dialog)
    {
        if (dialog == null)
        {
            _dialog = null;
            if (IsVisible) Hide();
            return;
        }
        bool sameDialog = _dialog?.Xid == dialog.Xid;
        _dialog = dialog;
        if (dialog.Xid == _hiddenFor) return;
        if (!sameDialog)
        {
            _hiddenFor = IntPtr.Zero;
            _sized = false;
            Fill();
            RefreshMounts();
        }
        if (_columns.Children.Count == 0)
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();
        RegisterHandle();
        Place(dialog);
    }

    /// <summary>Punkty montowania w tle; gdy się zmieniły, kolumny przebudowują się przy otwartym oknie.</summary>
    async void RefreshMounts()
    {
        if (_loadingMounts) return;
        _loadingMounts = true;
        try
        {
            var (mounts, gvfs) = await Task.Run(() => (Mounts.List(), Gvfs.List()));
            _mounts = mounts;
            _gvfs = gvfs;
            if (_dialog is { } d && d.Xid != _hiddenFor)
            {
                Fill();
                if (_columns.Children.Count > 0 && !IsVisible) Show();
                if (IsVisible) Place(d);
            }
        }
        catch
        {
            // lista dysków jest dodatkiem
        }
        finally
        {
            _loadingMounts = false;
        }
    }

    /// <summary>Kolumny w kolejności jak w Windows: sekcje paska bocznego, przypięte, na końcu otwarte w Explorer3000.</summary>
    void Fill()
    {
        var cfg = App.Config;
        var groups = Places.Sections(cfg, _mounts, _gvfs);
        if (Places.Pinned(cfg, FolderProbe.Exists) is { } pinned) groups.Add(pinned);
        if (Places.Open(cfg, FolderProbe.Exists) is { } open) groups.Add(open);

        _hint.Text = _dialog?.Kind == DialogKind.GtkFileChooser
            ? L.T("Klik przełącza folder w oknie.")
            : L.T("Klik kopiuje ścieżkę: wklej ją w polu nazwy (Ctrl+V).");

        var sig = string.Join("|", groups.Select(g => g.Title + ":" + string.Join(";", g.Items.Select(i => i.Sub + ">" + i.Path))));
        if (sig == _signature) return; // bez zmian: nie przebudowujemy (nie miga)
        _signature = sig;
        // układ: pasek ma stałą wielkość od pokazania do zamknięcia okna programu, kolumny przewijają się w środku
        _columns.Children.Clear();
        foreach (var g in groups) _columns.Children.Add(Column(g));
    }

    Control Column(PlaceGroup g)
    {
        var header = Look.Text(g.Title, 12, bold: true, muted: !g.Accent);
        header.TextWrapping = TextWrapping.NoWrap;
        header.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Margin = new Thickness(10, 0, 4, 3);
        if (g.Accent) header.Foreground = Look.AccentText;

        var items = new StackPanel { Spacing = 1 };
        string sub = "";
        foreach (var p in g.Items)
        {
            if (p.Sub != sub)
            {
                sub = p.Sub;
                if (sub.Length > 0)
                {
                    var t = Look.Text(sub, 11, muted: true);
                    t.TextWrapping = TextWrapping.NoWrap;
                    t.TextTrimming = TextTrimming.CharacterEllipsis;
                    t.Margin = new Thickness(10, items.Children.Count == 0 ? 0 : 5, 4, 1);
                    ToolTip.SetTip(t, sub);
                    items.Children.Add(t);
                }
            }
            items.Children.Add(Row(p));
        }
        var column = new StackPanel { Width = ColumnWidth, Margin = new Thickness(0, 0, 6, 8) };
        column.Children.Add(header);
        column.Children.Add(new ScrollViewer
        {
            Content = items,
            MaxHeight = RowHeight * RowsPerColumn,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        return column;
    }

    static Control IconFor(PlaceKind kind) => kind switch
    {
        PlaceKind.Drive => Look.Icon(Look.DriveGeo, Look.Muted, 14),
        PlaceKind.Home => Look.Icon(Look.HomeGeo, Look.Muted, 14),
        PlaceKind.Cloud => Look.Icon(Look.CloudGeo, Look.AccentText, 14),
        PlaceKind.Network => Look.Icon(Look.DriveGeo, Look.AccentText, 14),
        PlaceKind.Pinned => Look.Icon(Look.FolderGeo, FolderBrush, 14),
        _ => Look.Icon(Look.FolderGeo, FolderBrush, 14),
    };

    Control Row(Place p)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(IconFor(p.Kind));
        sp.Children.Add(new TextBlock { Text = p.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = ColumnWidth - 45, VerticalAlignment = VerticalAlignment.Center });
        var b = new Border { Child = sp, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(b, p.Path);
        b.PointerEntered += (_, _) => b.Background = Look.Hover;
        b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
        b.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) _ = Choose(p.Path);
        };
        return b;
    }

    async Task Choose(string path)
    {
        var dialog = _dialog;
        if (dialog == null) return;
        if (dialog.Kind != DialogKind.GtkFileChooser)
        {
            await CopyPath(path, L.T("Skopiowano. Wklej w polu nazwy okna (Ctrl+V) i naciśnij Enter."));
            return;
        }
        _hint.Text = L.T("Przełączam…");
        var tcs = new TaskCompletionSource<FolderBarWatcher.SwitchResult>();
        _watcher.RequestSwitch(dialog, path, r => tcs.TrySetResult(r));
        var result = await tcs.Task;
        switch (result)
        {
            case FolderBarWatcher.SwitchResult.Done:
                _hint.Text = L.T("Klik przełącza folder w oknie.");
                break;
            case FolderBarWatcher.SwitchResult.CapsLock:
                await CopyPath(path, L.T("Włączony Caps Lock - nie wpisuję. Ścieżka jest w schowku (Ctrl+V)."));
                break;
            case FolderBarWatcher.SwitchResult.DialogGone:
                _hint.Text = L.T("Tego okna już nie ma.");
                break;
            default:
                await CopyPath(path, L.T("Nie udało się przełączyć. Ścieżka jest w schowku (Ctrl+V)."));
                break;
        }
    }

    async Task CopyPath(string path, string message)
    {
        if (Clipboard is { } clip) await clip.SetTextAsync(path);
        _hint.Text = message;
    }

    /// <summary>
    /// Wielkość z pierwszej treści przy tym oknie obowiązuje do jego zamknięcia: dysk podłączony później dochodzi w środku,
    /// a pasek nie rośnie komuś pod ręką.
    /// </summary>
    void Fit(double maxWidth, double maxHeight)
    {
        if (_sized) return;
        _sized = true;
        var root = (Control)Content!;
        root.Measure(new Size(maxWidth, maxHeight));
        SizeToContent = SizeToContent.Manual;
        (Width, Height) = (Math.Min(maxWidth, root.DesiredSize.Width), Math.Min(maxHeight, root.DesiredSize.Height));
    }

    /// <summary>
    /// Z prawej strony okna, a gdy tam brak miejsca na kolumnę, z lewej (po stronie z większym miejscem); zawsze
    /// w obrębie ekranu. Szerokość ograniczona do miejsca obok okna (kolumny się zawijają), wysokość do ekranu.
    /// </summary>
    void Place(ForeignDialog d)
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint(d.X + d.Width / 2, d.Y + d.Height / 2)) ?? Screens.Primary;
        var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        double scale = screen?.Scaling ?? 1;
        int gap = (int)(6 * scale);
        int roomRight = area.Right - (d.X + d.Width) - gap;
        int roomLeft = d.X - area.X - gap;
        int minRoom = (int)((ColumnWidth + 30) * scale);
        bool right = roomRight >= minRoom || roomRight >= roomLeft;

        // Ograniczenia w jednostkach okna (DIP); zmiana wywoła nowy układ i SizeChanged → Place jeszcze raz.
        double maxW = Math.Clamp((right ? roomRight : roomLeft) / scale, ColumnWidth + 30, 4 * (ColumnWidth + 6) + 30);
        double maxH = Math.Max(200, area.Height / scale);
        if (Math.Abs(MaxWidth - maxW) > 1) MaxWidth = maxW;
        if (Math.Abs(MaxHeight - maxH) > 1) MaxHeight = maxH;
        Fit(maxW, maxH);

        int w = (int)Math.Ceiling((Bounds.Width > 0 ? Bounds.Width : 220) * scale);
        int h = (int)Math.Ceiling((Bounds.Height > 0 ? Bounds.Height : 300) * scale);
        int x = right ? d.X + d.Width + gap : d.X - w - gap;
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - w));
        int y = Math.Clamp(d.Y, area.Y, Math.Max(area.Y, area.Bottom - h));
        var pos = new PixelPoint(x, y);
        if (Position != pos) Position = pos;
    }
}
