using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Tło głównego okna (<see cref="ThemeService.Background"/>): obrazek użytkownika albo z motywu, przykryty kolorem tła z
/// motywu tak mocno, jak wybrano w ustawieniach, albo wzór z motywu (<see cref="WindowPattern"/>).
/// </summary>
public sealed class BackgroundLayer : Grid
{
    readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _dim = new() { Background = Look.Of(ThemeSlot.Window) };
    readonly Border _tiles = new();
    object? _source; // skąd jest _picture: ścieżka pliku albo dane z motywu
    BitmapSource? _picture;
    (WindowPattern Pattern, Argb Color, double Scale) _drawn;

    public BackgroundLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Children.Add(_image);
        Children.Add(_tiles);
        Children.Add(_dim);
        Look.Changed += Refresh;
        Loaded += (_, _) => Refresh(); // dopiero teraz znana jest skala ekranu
        Refresh();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Refresh();
    }

    /// <summary>Wczytuje obrazek od nowa: użytkownik wybrał plik, który mógł się od ostatniego razu zmienić.</summary>
    public void Reload()
    {
        _source = null;
        Refresh();
    }

    /// <summary>Doprowadza tło do tego, co jest w <see cref="ThemeService.Background"/>. Nowy obrazek wczytuje się w tle.</summary>
    public void Refresh()
    {
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        var background = ThemeService.Background;
        object? source = background.IsOwn ? background.Path : background.Picture?.Data;
        if (!Equals(_source, source))
        {
            _source = source;
            _picture = null;
            if (source != null) _ = LoadAsync(source);
        }
        bool tiled = background.Tiled;
        _image.Source = _picture;
        _image.Visibility = Shown(_picture != null && !tiled); // układ: warstwa tła pod zawartością okna
        _tiles.Visibility = Shown(_picture != null && tiled || background.Pattern != WindowPattern.None); // układ: warstwa tła pod zawartością okna
        _dim.Visibility = Shown(_picture != null); // układ: warstwa tła pod zawartością okna
        _dim.Opacity = background.Dim / 100.0;
        Visibility = Shown(_picture != null || background.Pattern != WindowPattern.None);
        if (background.Pattern == WindowPattern.None)
        {
            _drawn = default;
            _tiles.Background = _picture != null && tiled ? Repeat(_picture, _picture.PixelWidth, _picture.PixelHeight) : null;
            return;
        }
        var wanted = (background.Pattern, Color: Look.Palette[ThemeSlot.Accent], Scale: VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (_drawn == wanted) return;
        _drawn = wanted;
        var tile = WindowPatterns.Render(wanted.Pattern, wanted.Color, wanted.Scale);
        var bitmap = BitmapSource.Create(tile.Width, tile.Height, 96, 96, PixelFormats.Pbgra32, null, tile.Pixels, tile.Stride);
        _tiles.Background = Repeat(bitmap, tile.Width / wanted.Scale, tile.Height / wanted.Scale);
    }

    async Task LoadAsync(object source)
    {
        var bitmap = await Task.Run(() => Load(source));
        if (!ReferenceEquals(source, _source)) return; // w trakcie wczytywania wybrano inny
        _picture = bitmap;
        if (source is string path) ThemeService.SetUnreadablePicture(App.Config, bitmap == null ? path : null);
        Refresh();
    }

    static ImageBrush Repeat(BitmapSource bitmap, double width, double height)
    {
        var brush = new ImageBrush(bitmap) { TileMode = TileMode.Tile, Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, width, height) };
        brush.Freeze();
        return brush;
    }

    static BitmapSource? Load(object source)
    {
        try
        {
            using Stream file = source is string path
                ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : new MemoryStream((byte[])source, writable: false);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            if (source is byte[] && (long)frame.PixelWidth * frame.PixelHeight > BackgroundPicture.MaxPixelsInTheme) return null;
            var shrink = BackgroundPicture.Shrink(frame.PixelWidth, frame.PixelHeight);
            file.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad; // plik zamknięty od razu - nie blokuje zmiany nazwy ani usuwania
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (shrink is { } size) bitmap.DecodePixelWidth = size.Width;
            bitmap.StreamSource = file;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        // Brak pliku, brak dostępu, uszkodzony plik albo format bez kodeka (WPF zgłasza różne wyjątki): okno bez obrazka.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
