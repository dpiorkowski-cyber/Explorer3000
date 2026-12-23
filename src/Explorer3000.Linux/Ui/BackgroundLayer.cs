using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Explorer3000.Services;
using SkiaSharp;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Tło głównego okna: obrazek użytkownika, przykryty kolorem tła z motywu tak mocno, jak wybrano w ustawieniach, a bez
/// obrazka wzór z motywu (<see cref="WindowPattern"/>), jeśli motyw go ma.
/// </summary>
sealed class BackgroundLayer : Panel
{
    readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    readonly Border _dim = new() { Background = Look.Of(ThemeSlot.Window) };
    readonly Border _tiles = new();
    Bitmap? _picture;
    (WindowPattern Pattern, Argb Color, double Scale) _drawn;
    int _load;

    public BackgroundLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        Children.Add(_image);
        Children.Add(_tiles);
        Children.Add(_dim);
        Look.Changed += Arrange;
        Arrange();
    }

    /// <summary>Obrazek użytkownika jest wczytany (wzór z motywu się nie liczy).</summary>
    public bool HasPicture => _picture != null;

    bool _tiled;
    /// <summary>Obrazek powtarzany w swoim rozmiarze zamiast jednego na całe okno.</summary>
    public bool Tiled { set { _tiled = value; Arrange(); } }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } window) window.ScalingChanged += (_, _) => Arrange();
        Arrange();
    }

    void Arrange()
    {
        var pattern = _picture == null ? Look.Palette.Pattern : WindowPattern.None;
        _image.IsVisible = _picture != null && !_tiled;
        _tiles.IsVisible = _picture != null && _tiled || pattern != WindowPattern.None;
        _dim.IsVisible = _picture != null;
        IsVisible = _picture != null || pattern != WindowPattern.None;
        if (_picture != null)
        {
            _drawn = default;
            _tiles.Background = _tiled ? Repeat(_picture, _picture.PixelSize.Width, _picture.PixelSize.Height) : null;
            return;
        }
        if (pattern == WindowPattern.None)
        {
            _drawn = default;
            _tiles.Background = null;
            return;
        }
        var wanted = (Pattern: pattern, Color: Look.Palette[ThemeSlot.Accent], Scale: TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        if (_drawn == wanted) return;
        _drawn = wanted;
        var tile = WindowPatterns.Render(wanted.Pattern, wanted.Color, wanted.Scale);
        _tiles.Background = Repeat(ToBitmap(tile), tile.Width / wanted.Scale, tile.Height / wanted.Scale);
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

    /// <summary>Pokazuje obrazek z ustawień. Zwraca false, gdy pliku nie da się wczytać: tło jest wtedy takie jak bez niego.</summary>
    public async Task<bool> ShowAsync(string path)
    {
        int load = ++_load;
        var bitmap = path.Length == 0 ? null : await Task.Run(() => Load(path));
        if (load != _load) return true; // w trakcie wczytywania wybrano inny
        // Poprzedniego nie zwalniamy ręcznie: może być jeszcze rysowany.
        _image.Source = _picture = bitmap;
        App.SetPictureShown(bitmap != null);
        Arrange();
        return bitmap != null || path.Length == 0;
    }

    public int Dim { set => _dim.Opacity = value / 100.0; }

    static Bitmap? Load(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var codec = SKCodec.Create(new SKManagedStream(file, disposeManagedStream: false));
            if (codec == null) return null;
            var shrink = BackgroundPicture.Shrink(codec.Info.Width, codec.Info.Height);
            file.Position = 0;
            return shrink is { } size ? Bitmap.DecodeToWidth(file, size.Width, BitmapInterpolationMode.HighQuality) : new Bitmap(file);
        }
        // Brak pliku, brak dostępu, uszkodzony plik (Skia zgłasza różne wyjątki): okno bez obrazka.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
