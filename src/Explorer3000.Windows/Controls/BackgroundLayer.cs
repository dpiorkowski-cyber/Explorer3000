using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Tło głównego okna: obrazek użytkownika, przykryty kolorem tła z motywu tak mocno, jak wybrano w ustawieniach, a bez
/// obrazka wzór z motywu (<see cref="WindowPattern"/>), jeśli motyw go ma.
/// </summary>
public sealed class BackgroundLayer : Grid
{
    readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Border _dim = new() { Background = Look.Of(ThemeSlot.Window) };
    readonly Border _tiles = new();
    BitmapSource? _picture;
    (WindowPattern Pattern, Argb Color, double Scale) _drawn;
    int _load;

    public BackgroundLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Children.Add(_image);
        Children.Add(_tiles);
        Children.Add(_dim);
        Look.Changed += Arrange;
        Loaded += (_, _) => Arrange(); // dopiero teraz znana jest skala ekranu
        Arrange();
    }

    /// <summary>Obrazek użytkownika jest wczytany (wzór z motywu się nie liczy).</summary>
    public bool HasPicture => _picture != null;

    bool _tiled;
    /// <summary>Obrazek powtarzany w swoim rozmiarze zamiast jednego na całe okno.</summary>
    public bool Tiled { set { _tiled = value; Arrange(); } }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Arrange();
    }

    void Arrange()
    {
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        var pattern = _picture == null ? Look.Palette.Pattern : WindowPattern.None;
        _image.Visibility = Shown(_picture != null && !_tiled);
        _tiles.Visibility = Shown(_picture != null && _tiled || pattern != WindowPattern.None);
        _dim.Visibility = Shown(_picture != null);
        Visibility = Shown(_picture != null || pattern != WindowPattern.None);
        if (_picture != null)
        {
            _drawn = default;
            _tiles.Background = _tiled ? Repeat(_picture, _picture.PixelWidth, _picture.PixelHeight) : null;
            return;
        }
        if (pattern == WindowPattern.None)
        {
            _drawn = default;
            _tiles.Background = null;
            return;
        }
        var wanted = (Pattern: pattern, Color: Look.Palette[ThemeSlot.Accent], Scale: VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (_drawn == wanted) return;
        _drawn = wanted;
        var tile = WindowPatterns.Render(wanted.Pattern, wanted.Color, wanted.Scale);
        var bitmap = BitmapSource.Create(tile.Width, tile.Height, 96, 96, PixelFormats.Pbgra32, null, tile.Pixels, tile.Stride);
        _tiles.Background = Repeat(bitmap, tile.Width / wanted.Scale, tile.Height / wanted.Scale);
    }

    static ImageBrush Repeat(BitmapSource bitmap, double width, double height)
    {
        var brush = new ImageBrush(bitmap) { TileMode = TileMode.Tile, Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, width, height) };
        brush.Freeze();
        return brush;
    }

    /// <summary>Pokazuje obrazek z ustawień. Zwraca false, gdy pliku nie da się wczytać: tło jest wtedy takie jak bez niego.</summary>
    public async Task<bool> ShowAsync(string path)
    {
        int load = ++_load;
        var bitmap = path.Length == 0 ? null : await Task.Run(() => Load(path));
        if (load != _load) return true; // w trakcie wczytywania wybrano inny
        _image.Source = _picture = bitmap;
        ThemeService.SetPictureShown(bitmap != null);
        Arrange();
        return bitmap != null || path.Length == 0;
    }

    public int Dim { set => _dim.Opacity = value / 100.0; }

    static BitmapSource? Load(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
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
