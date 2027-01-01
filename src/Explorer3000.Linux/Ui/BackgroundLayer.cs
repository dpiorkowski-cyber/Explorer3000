using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Explorer3000.Services;
using SkiaSharp;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Tło głównego okna (<see cref="App.Background"/>): obrazek użytkownika albo z motywu, przykryty kolorem tła z motywu tak
/// mocno, jak wybrano w ustawieniach, albo wzór z motywu (<see cref="WindowPattern"/>).
/// </summary>
sealed class BackgroundLayer : Panel
{
    readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    readonly Border _dim = new() { Background = Look.Of(ThemeSlot.Window) };
    readonly Border _tiles = new();
    object? _source; // skąd jest _picture: ścieżka pliku albo dane z motywu
    Bitmap? _picture;
    (WindowPattern Pattern, Argb Color, double Scale) _drawn;

    public BackgroundLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        Children.Add(_image);
        Children.Add(_tiles);
        Children.Add(_dim);
        Look.Changed += Refresh;
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } window) window.ScalingChanged += (_, _) => Refresh();
        Refresh();
    }

    /// <summary>Wczytuje obrazek od nowa: użytkownik wybrał plik, który mógł się od ostatniego razu zmienić.</summary>
    public void Reload()
    {
        _source = null;
        Refresh();
    }

    /// <summary>Doprowadza tło do tego, co jest w <see cref="App.Background"/>. Nowy obrazek wczytuje się w tle.</summary>
    public void Refresh()
    {
        var background = App.Background;
        object? source = background.IsOwn ? background.Path : background.Picture?.Data;
        if (!Equals(_source, source))
        {
            _source = source;
            _picture = null; // poprzedniego nie zwalniamy ręcznie: może być jeszcze rysowany
            if (source != null) _ = LoadAsync(source);
        }
        bool tiled = background.Tiled;
        _image.Source = _picture;
        // układ: warstwy tła leżą pod całą zawartością okna i niczego w nim nie przesuwają
        _image.IsVisible = _picture != null && !tiled;
        _tiles.IsVisible = _picture != null && tiled || background.Pattern != WindowPattern.None;  // układ: tło, jak wyżej
        _dim.IsVisible = _picture != null;  // układ: tło, jak wyżej
        _dim.Opacity = background.Dim / 100.0;
        IsVisible = _picture != null || background.Pattern != WindowPattern.None;
        if (background.Pattern == WindowPattern.None)
        {
            _drawn = default;
            _tiles.Background = _picture != null && tiled ? Repeat(_picture, _picture.PixelSize.Width, _picture.PixelSize.Height) : null;
            return;
        }
        var wanted = (background.Pattern, Color: Look.Palette[ThemeSlot.Accent], Scale: TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (_drawn == wanted) return;
        _drawn = wanted;
        var tile = WindowPatterns.Render(wanted.Pattern, wanted.Color, wanted.Scale);
        _tiles.Background = Repeat(ToBitmap(tile), tile.Width / wanted.Scale, tile.Height / wanted.Scale);
    }

    async Task LoadAsync(object source)
    {
        var bitmap = await Task.Run(() => Load(source));
        if (!ReferenceEquals(source, _source)) return; // w trakcie wczytywania wybrano inny
        _picture = bitmap;
        if (source is string path) App.SetUnreadablePicture(bitmap == null ? path : null);
        Refresh();
    }

    static ImageBrush Repeat(Bitmap bitmap, double width, double height) => new(bitmap)
    {
        TileMode = TileMode.Tile,
        Stretch = Stretch.Fill,
        DestinationRect = new RelativeRect(0, 0, width, height, RelativeUnit.Absolute),
    };

    static WriteableBitmap ToBitmap(WindowPatterns.Tile tile)
    {
        var bitmap = new WriteableBitmap(new PixelSize(tile.Width, tile.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = bitmap.Lock();
        for (int y = 0; y < tile.Height; y++)
            Marshal.Copy(tile.Pixels, y * tile.Stride, target.Address + y * target.RowBytes, tile.Stride);
        return bitmap;
    }

    static Bitmap? Load(object source)
    {
        try
        {
            using Stream file = source is string path
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : new MemoryStream((byte[])source, writable: false);
            using var codec = SKCodec.Create(new SKManagedStream(file, disposeManagedStream: false));
            if (codec == null || source is byte[] && (long)codec.Info.Width * codec.Info.Height > BackgroundPicture.MaxPixelsInTheme) return null;
            var shrink = BackgroundPicture.Shrink(codec.Info.Width, codec.Info.Height);
            file.Position = 0;
            return shrink is { } size ? Bitmap.DecodeToWidth(file, size.Width, BitmapInterpolationMode.HighQuality) : new Bitmap(file);
        }
        // Brak pliku, brak dostępu, uszkodzony plik (Skia zgłasza różne wyjątki): okno bez obrazka.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
