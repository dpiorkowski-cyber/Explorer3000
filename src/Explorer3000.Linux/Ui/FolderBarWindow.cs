using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services.X11;
using Explorer3000.Services;
using Explorer3000.Services.Portal;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Mały pasek obok okna „Otwórz / Zapisz” innego programu (X11): foldery otwarte w panelach i przypięte.
/// Bez ramki, na wierzchu, bez zabierania fokusu przy pokazaniu. Klik w GTK3 przełącza folder okna (XTest),
/// w pozostałych kopiuje ścieżkę do schowka.
/// </summary>
public sealed class FolderBarWindow : Window
{
    const int MaxItems = 12;
    readonly FolderBarWatcher _watcher;
    readonly StackPanel _list = new() { Spacing = 1 };
    readonly TextBlock _hint = Look.Text("", 11, muted: true);
    ForeignDialog? _dialog;
    IntPtr _hiddenFor;
    bool _registered;

    public FolderBarWindow(FolderBarWatcher watcher)
    {
        _watcher = watcher;
        Title = "Explorer3000 - foldery";
        WindowDecorations = WindowDecorations.None;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxWidth = 280;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var header = new DockPanel { Margin = new Thickness(8, 6, 4, 4) };
        var close = new Button { Content = "✕", Padding = new Thickness(6, 0), FontSize = 11, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(close, "Ukryj przy tym oknie");
        close.Click += (_, _) =>
        {
            _hiddenFor = _dialog?.Xid ?? IntPtr.Zero;
            Hide();
        };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(Look.Text("Explorer3000", 12, bold: true));

        _hint.Margin = new Thickness(8, 4, 8, 6);
        _hint.MaxWidth = 250;
        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(_list);
        root.Children.Add(_hint);
        Content = new Border
        {
            BorderBrush = Look.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = root,
        };
        Opened += (_, _) => RegisterHandle();
    }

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
            Fill();
        }
        if (_list.Children.Count == 0)
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();
        RegisterHandle();
        Place(dialog);
    }

    void Fill()
    {
        _list.Children.Clear();
        var cfg = App.Config;
        var folders = new List<(string Path, string Name, bool Pinned)>();
        foreach (var p in OpenFolders.FromConfig(cfg, Directory.Exists, MaxItems))
            folders.Add((p, PathUtil.DisplayName(p), false));
        foreach (var (p, name) in OpenFolders.Pinned(cfg, Directory.Exists))
            if (folders.Count < MaxItems && !folders.Any(f => f.Path == p.TrimEnd('/')))
                folders.Add((p, name, true));
        foreach (var f in folders.Take(MaxItems)) _list.Children.Add(Row(f.Path, f.Name, f.Pinned));
        _hint.Text = _dialog?.Kind == DialogKind.GtkFileChooser
            ? "Klik przełącza folder w oknie."
            : "Klik kopiuje ścieżkę: wklej ją w polu nazwy (Ctrl+V).";
    }

    Control Row(string path, string name, bool pinned)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        sp.Children.Add(Look.Icon(pinned ? Look.PinGeo : Look.FolderGeo, pinned ? Look.Accent : new SolidColorBrush(Color.Parse("#E0A23A")), 14));
        sp.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center });
        var b = new Border { Child = sp, Padding = new Thickness(10, 5), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(b, path);
        b.PointerEntered += (_, _) => b.Background = Look.Hover;
        b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
        b.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) _ = Choose(path);
        };
        return b;
    }

    async Task Choose(string path)
    {
        var dialog = _dialog;
        if (dialog == null) return;
        if (dialog.Kind != DialogKind.GtkFileChooser)
        {
            await CopyPath(path, "Skopiowano. Wklej w polu nazwy okna (Ctrl+V) i naciśnij Enter.");
            return;
        }
        _hint.Text = "Przełączam…";
        var tcs = new TaskCompletionSource<FolderBarWatcher.SwitchResult>();
        _watcher.RequestSwitch(dialog, path, r => tcs.TrySetResult(r));
        var result = await tcs.Task;
        switch (result)
        {
            case FolderBarWatcher.SwitchResult.Done:
                _hint.Text = "Klik przełącza folder w oknie.";
                break;
            case FolderBarWatcher.SwitchResult.CapsLock:
                await CopyPath(path, "Włączony Caps Lock - nie wpisuję. Ścieżka jest w schowku (Ctrl+V).");
                break;
            case FolderBarWatcher.SwitchResult.DialogGone:
                _hint.Text = "Tego okna już nie ma.";
                break;
            default:
                await CopyPath(path, "Nie udało się przełączyć. Ścieżka jest w schowku (Ctrl+V).");
                break;
        }
    }

    async Task CopyPath(string path, string message)
    {
        if (Clipboard is { } clip) await clip.SetTextAsync(path);
        _hint.Text = message;
    }

    /// <summary>Z prawej strony okna, a gdy brak miejsca, z lewej; zawsze w obrębie ekranu.</summary>
    void Place(ForeignDialog d)
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint(d.X + d.Width / 2, d.Y + d.Height / 2)) ?? Screens.Primary;
        var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        double scale = screen?.Scaling ?? 1;
        int w = (int)Math.Ceiling((Bounds.Width > 0 ? Bounds.Width : 220) * scale);
        int h = (int)Math.Ceiling((Bounds.Height > 0 ? Bounds.Height : 300) * scale);
        int gap = (int)(6 * scale);
        int x = d.X + d.Width + gap;
        if (x + w > area.Right) x = d.X - w - gap;
        if (x < area.X) x = Math.Max(area.X, area.Right - w);
        int y = Math.Clamp(d.Y, area.Y, Math.Max(area.Y, area.Bottom - h));
        Position = new PixelPoint(x, y);
    }
}
