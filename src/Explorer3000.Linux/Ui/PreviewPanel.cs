using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Okienko podglądu (menu Widok, Alt+P): zaznaczony plik aktywnego panelu. Obrazy wprost, tekst i kod
/// (początek pliku), reszta przez miniaturę z pamięci podręcznej pulpitu (~/.cache/thumbnails, standard
/// freedesktop - tworzą ją Nautilus, Nemo, Dolphin), foldery z liczbą elementów.
/// </summary>
public sealed class PreviewPanel : UserControl
{
    public event Action? CloseRequested;

    readonly ContentControl _view = new();
    readonly StackPanel _info = new() { Margin = new Thickness(12, 8, 12, 12), Spacing = 3 };
    readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    CancellationTokenSource? _cts;
    FileItem? _pending;
    int _pendingCount;
    (string, DateTime, long?)? _shown;

    static (string, DateTime, long?)? Key(FileItem? item) => item == null ? null : (item.FullPath, item.Modified, item.Size);

    public PreviewPanel()
    {
        var close = new Button { Content = "✕", Padding = new Thickness(7, 1), FontSize = 11, Background = Brushes.Transparent };
        ToolTip.SetTip(close, L.T("Zamknij podgląd (Alt+P)"));
        close.Click += (_, _) => CloseRequested?.Invoke();
        var header = new DockPanel { Margin = new Thickness(12, 6, 6, 4) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(Look.Text(L.T("Podgląd"), 13, bold: true, muted: true));

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var infoScroll = new ScrollViewer { Content = _info, MaxHeight = 220 };
        DockPanel.SetDock(infoScroll, Dock.Bottom);
        root.Children.Add(infoScroll);
        root.Children.Add(new Border { Margin = new Thickness(8, 0), Child = _view });

        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Look.Stroke,
            Background = Look.Card,
            Margin = new Thickness(3),
            Child = root,
        };

        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            _ = LoadAsync(_pending, _pendingCount);
        };
        ShowMessage(L.T("Zaznacz plik, aby zobaczyć podgląd."));
    }

    public void Show(FileItem? item, int selectedCount)
    {
        // Zaplanowany inny plik jest już nieaktualny, także gdy wróciło się do pokazanego.
        _delay.Stop();
        if (item != null && Key(item) == _shown && selectedCount == 1) return;
        _pending = item;
        _pendingCount = selectedCount;
        _delay.Start();
    }

    async Task LoadAsync(FileItem? item, int count)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        _info.Children.Clear();
        _shown = Key(item);

        if (item == null || item.IsDrive)
        {
            ShowMessage(count > 1 ? L.T($"Zaznaczono {Fmt.Count(count)}.") : L.T("Zaznacz plik, aby zobaczyć podgląd."));
            return;
        }

        var kind = await Task.Run(() => Preview.KindOf(item.FullPath, item.IsDirectory));
        if (ct.IsCancellationRequested) return;
        AddInfo(L.T("Nazwa"), PathUtil.Printable(item.Name));
        if (item.TypeName.Length > 0) AddInfo(L.T("Typ"), item.TypeName);
        if (!item.IsDirectory && item.Size is long size) AddInfo(L.T("Rozmiar"), $"{Fmt.Size(size)} ({size:N0} B)");
        AddInfo(L.T("Zmodyfikowany"), item.ModifiedText);
        AddInfo("Folder", item.ParentFolder);

        try
        {
            switch (kind)
            {
                case PreviewKind.Image:
                {
                    var bmp = await Task.Run(() => LoadBitmap(item.FullPath, 1200), ct);
                    if (ct.IsCancellationRequested) return;
                    if (bmp == null) goto default;
                    var dims = await Task.Run(() => Preview.ImageSize(item.FullPath), ct);
                    if (dims is { } d) InsertInfo(2, L.T("Wymiary"), $"{d.Width} × {d.Height} px");
                    ShowImage(bmp);
                    break;
                }
                case PreviewKind.Text:
                {
                    var (text, truncated) = await Task.Run(() => Preview.ReadText(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    ShowText(text, truncated);
                    break;
                }
                case PreviewKind.Folder:
                {
                    ShowMessage("📁");
                    var (folders, files, more) = await Task.Run(() => Preview.CountFolder(item.FullPath, ct: ct), ct);
                    if (ct.IsCancellationRequested) return;
                    InsertInfo(1, L.T("Zawiera"), more
                        ? L.T($"ponad {Fmt.Count(folders + files)}: folderów {folders}, plików {files}")
                        : L.T($"{Fmt.Count(folders + files)}: folderów {folders}, plików {files}"));
                    break;
                }
                default:
                {
                    var thumb = await Task.Run(() => CachedThumbnail(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    if (thumb != null) ShowImage(thumb);
                    else ShowMessage(L.T("Brak podglądu dla tego typu pliku."));
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) ShowMessage(L.T("Nie można odczytać pliku:\n") + ex.Message);
        }
    }

    static Bitmap? LoadBitmap(string path, int width)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Bitmap.DecodeToWidth(fs, width, BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Miniatura z pamięci podręcznej pulpitu: nazwa to MD5 adresu file:// pliku, w podfolderach
    /// x-large / large / normal. Tworzy ją systemowy menedżer plików - jeśli jej nie ma, nie ma podglądu.
    /// </summary>
    static Bitmap? CachedThumbnail(string path)
    {
        try
        {
            var uri = new Uri(path).AbsoluteUri;
            var md5 = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant();
            var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x
                ? x
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            foreach (var size in new[] { "xx-large", "x-large", "large", "normal" })
            {
                var file = Path.Combine(cache, "thumbnails", size, md5 + ".png");
                if (File.Exists(file) && File.GetLastWriteTimeUtc(file) >= File.GetLastWriteTimeUtc(path).AddSeconds(-2))
                    return LoadBitmap(file, 512);
            }
        }
        catch { }
        return null;
    }

    void ShowImage(Bitmap bmp) => _view.Content = new Image
    {
        Source = bmp,
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.DownOnly,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    void ShowText(string text, bool truncated) => _view.Content = new TextBox
    {
        Text = truncated ? text + L.T("\n\n… (podgląd pokazuje początek pliku)") : text,
        IsReadOnly = true,
        FontFamily = new FontFamily("monospace"),
        FontSize = 12,
        TextWrapping = TextWrapping.NoWrap,
        AcceptsReturn = true,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
    };

    void ShowMessage(string text)
    {
        var t = Look.Text(text, text.Length <= 2 ? 64 : 13, muted: true);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Margin = new Thickness(16);
        _view.Content = t;
    }

    void AddInfo(string label, string value) => _info.Children.Add(InfoRow(label, value));

    void InsertInfo(int index, string label, string value) => _info.Children.Insert(Math.Min(index, _info.Children.Count), InfoRow(label, value));

    static Control InfoRow(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("96,*") };
        var l = Look.Text(label, 12, muted: true);
        // Zaznaczalne (kopiowanie ścieżki, rozmiaru).
        var v = new SelectableTextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
        return grid;
    }
}
