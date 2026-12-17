using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Obrazek w widoku miniatur: od razu ikona, potem miniatura z <see cref="Thumbnails"/> (w tle). Element listy jest
/// używany ponownie przy przewijaniu - spóźniona miniatura poprzedniego pliku nie trafia do nowego.
/// </summary>
public sealed class ThumbImage : Image
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(FileItem), typeof(ThumbImage), new PropertyMetadata(null, (d, _) => ((ThumbImage)d).Reload()));

    public static readonly DependencyProperty PixelsProperty = DependencyProperty.Register(
        nameof(Pixels), typeof(int), typeof(ThumbImage), new PropertyMetadata(ViewPrefs.DefaultSize, (d, _) => ((ThumbImage)d).Reload()));

    public static readonly DependencyProperty RemoteAllowedProperty = DependencyProperty.Register(
        nameof(RemoteAllowed), typeof(bool), typeof(ThumbImage), new PropertyMetadata(false, (d, _) => ((ThumbImage)d).Reload()));

    public FileItem? Item
    {
        get => (FileItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    /// <summary>Rozmiar miniatury w pikselach.</summary>
    public int Pixels
    {
        get => (int)GetValue(PixelsProperty);
        set => SetValue(PixelsProperty, value);
    }

    /// <summary>Folder na serwerze z włączonym pobieraniem obrazów na miniatury.</summary>
    public bool RemoteAllowed
    {
        get => (bool)GetValue(RemoteAllowedProperty);
        set => SetValue(RemoteAllowedProperty, value);
    }

    int _version;

    public ThumbImage()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    async void Reload()
    {
        int version = Interlocked.Increment(ref _version);
        var item = Item;
        if (item == null)
        {
            Source = null;
            return;
        }
        int px = Pixels;
        bool remote = RemoteAllowed;
        if (item.IsDrive)
        {
            Source = item.Icon as ImageSource;
            return;
        }
        if (Thumbnails.Cached(item, px, remote) is { } cached)
        {
            ApplySize(cached, px);
            Source = cached;
            return;
        }
        // Na czas ładowania: ikona typu w rozsądnym rozmiarze, nie rozciągnięta 16 px.
        var placeholder = item.Icon as ImageSource;
        Source = placeholder;
        Width = Height = Math.Min(px, 32);
        var img = await Thumbnails.GetAsync(item, px, remote, () => Volatile.Read(ref _version) == version);
        if (version != _version || img == null) return;
        ApplySize(img, px);
        Source = img;
    }

    /// <summary>Małych ikon (48 px) nie powiększamy - rozmyte; miniatury mieszczą się w kwadracie.</summary>
    void ApplySize(ImageSource img, int px)
    {
        double natural = Math.Max(img.Width, img.Height);
        double box = natural > 0 && natural < px * 0.6 ? natural : px;
        Width = Height = box;
    }
}
