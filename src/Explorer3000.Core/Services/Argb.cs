using System.Globalization;

namespace Explorer3000.Services;

/// <summary>Kolor niezależny od systemu okien (Avalonia i WPF mają własne typy). Zapis: „#RRGGBB” albo „#AARRGGBB”.</summary>
public readonly record struct Argb(byte A, byte R, byte G, byte B)
{
    public static readonly Argb White = new(255, 255, 255, 255), Black = new(255, 0, 0, 0);

    public static bool TryParse(string? text, out Argb color)
    {
        color = default;
        var s = text?.Trim().TrimStart('#') ?? "";
        if (s.Length == 3) s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
        if (s.Length is not (6 or 8) || !uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return false;
        color = new((byte)(s.Length == 6 ? 255 : v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static Argb Parse(string text) => TryParse(text, out var c) ? c : throw new FormatException(text);

    public override string ToString() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    public Argb WithAlpha(byte a) => new(a, R, G, B);

    /// <summary>Ta sama barwa z przezroczystością pomnożoną przez <paramref name="factor"/> (najwyżej pełne krycie).</summary>
    public Argb Fade(double factor) => WithAlpha((byte)Math.Clamp(Math.Round(A * factor), 0, 255));

    /// <summary>Kolor widoczny po nałożeniu na nieprzezroczyste tło.</summary>
    public Argb Over(Argb background)
    {
        double a = A / 255.0;
        return new(255, Blend(background.R, R, a), Blend(background.G, G, a), Blend(background.B, B, a));
    }

    /// <summary>Mieszanka: 0 = ten kolor, 1 = <paramref name="other"/>.</summary>
    public Argb Mix(Argb other, double amount) =>
        new(Blend(A, other.A, amount), Blend(R, other.R, amount), Blend(G, other.G, amount), Blend(B, other.B, amount));

    static byte Blend(byte from, byte to, double amount) => (byte)Math.Clamp(Math.Round(from + (to - from) * amount), 0, 255);

    /// <summary>Jasność względna według WCAG (0 czarny, 1 biały), bez przezroczystości.</summary>
    public double Luminance
    {
        get
        {
            static double C(byte v)
            {
                double x = v / 255.0;
                return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * C(R) + 0.7152 * C(G) + 0.0722 * C(B);
        }
    }

    /// <summary>Kontrast według WCAG: od 1 (nie widać) do 21 (czarny na białym).</summary>
    public static double Contrast(Argb a, Argb b)
    {
        double x = a.Luminance, y = b.Luminance;
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>
    /// Kolor napisu czytelny na tym tle. Biały, dopóki daje się go czytać (tak wyglądają przyciski programu),
    /// na jasnych tłach prawie czarny.
    /// </summary>
    public Argb TextOn() => Contrast(this, White) >= 3 ? White : new(255, 0x1B, 0x1B, 0x1B);

    /// <summary>Barwa 0-360, nasycenie i jasność 0-1 (wybór koloru w oknie).</summary>
    public (double H, double S, double V) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h < 0 ? h + 360 : h, max == 0 ? 0 : d / max, max);
    }

    public static Argb FromHsv(double h, double s, double v, byte a = 255)
    {
        h = (h % 360 + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static byte B(double value) => (byte)Math.Clamp(Math.Round(value * 255), 0, 255);
        return new(a, B(r + m), B(g + m), B(b + m));
    }
}
