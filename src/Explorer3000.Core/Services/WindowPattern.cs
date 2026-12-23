namespace Explorer3000.Services;

/// <summary>Rysowany wzór w tle głównego okna, który należy do gotowego motywu (<see cref="BuiltInThemes.PatternOf"/>).</summary>
public enum WindowPattern { None, Paws }

/// <summary>
/// Rysuje wzory z tła okna. Każdy to kafelek, którego brzegi pasują do siebie, więc wystarcza jeden mały obrazek na okno
/// dowolnej wielkości. Kolor jest z motywu (<see cref="ThemeSlot.Accent"/>), a obrazek powstaje w skali ekranu.
/// </summary>
public static class WindowPatterns
{
    /// <summary>Gotowy kafelek: piksele BGRA z kolorem przemnożonym przez krycie, wiersz po wierszu.</summary>
    public sealed record Tile(int Width, int Height, byte[] Pixels)
    {
        public int Stride => Width * 4;
    }

    const double MaxScale = 4;

    /// <summary>Największe krycie panelu nad wzorem. Wzór jest delikatniejszy niż zdjęcie, więc panel może przepuszczać więcej.</summary>
    public const byte CardAlpha = 0x66;

    /// <param name="scale">Ile pikseli ekranu ma punkt okna (1, 1,25, 2…).</param>
    public static Tile Render(WindowPattern pattern, Argb color, double scale)
    {
        scale = double.IsFinite(scale) ? Math.Clamp(scale, 0.5, MaxScale) : 1;
        var canvas = pattern switch
        {
            WindowPattern.Paws => Paws(scale),
            _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
        };
        var pixels = new byte[canvas.Width * canvas.Height * 4];
        for (int i = 0; i < canvas.Alpha.Length; i++)
        {
            if (canvas.Alpha[i] <= 0) continue;
            double alpha = canvas.Alpha[i] * color.A / 255.0;
            pixels[i * 4] = (byte)Math.Round(color.B * alpha);
            pixels[i * 4 + 1] = (byte)Math.Round(color.G * alpha);
            pixels[i * 4 + 2] = (byte)Math.Round(color.R * alpha);
            pixels[i * 4 + 3] = (byte)Math.Round(255 * alpha);
        }
        return new Tile(canvas.Width, canvas.Height, pixels);
    }

    /// <summary>Krycie pikseli kafelka. Rysunek wychodzący za brzeg wraca z drugiej strony.</summary>
    sealed class Canvas(double width, double height, double scale)
    {
        public readonly int Width = (int)Math.Round(width * scale), Height = (int)Math.Round(height * scale);
        public float[] Alpha => _alpha ??= new float[Width * Height];
        float[]? _alpha;

        int Index(int x, int y) => ((y % Height + Height) % Height) * Width + (x % Width + Width) % Width;

        /// <summary>Elipsa obrócona o kąt. Zachodzące na siebie elipsy dają jedną plamę, bez ciemniejszej części wspólnej.</summary>
        public void Ellipse(double x, double y, double radiusX, double radiusY, double angle, double alpha)
        {
            double cx = x * scale, cy = y * scale, rx = radiusX * scale, ry = radiusY * scale, reach = Math.Max(rx, ry) + 1;
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            for (int py = (int)Math.Floor(cy - reach); py <= cy + reach; py++)
                for (int px = (int)Math.Floor(cx - reach); px <= cx + reach; px++)
                {
                    double dx = px + 0.5 - cx, dy = py + 0.5 - cy;
                    double u = (dx * cos + dy * sin) / rx, v = (dy * cos - dx * sin) / ry, r = Math.Sqrt(u * u + v * v);
                    // Przybliżona odległość od brzegu w pikselach: pół piksela w każdą stronę to wygładzona krawędź.
                    double part = Math.Clamp(0.5 - (r - 1) * Math.Min(rx, ry), 0, 1);
                    ref float a = ref Alpha[Index(px, py)];
                    a = Math.Max(a, (float)(part * alpha));
                }
        }
    }

    /// <summary>Ślady kocich łap idące na ukos przez okno.</summary>
    static Canvas Paws(double scale)
    {
        const double side = 560;
        const int steps = 8;
        var canvas = new Canvas(side, side, scale);
        for (int i = 0; i < steps; i++)
        {
            // Ślad idzie w górę i w prawo, lewa i prawa łapa na zmianę po dwóch stronach drogi.
            double along = side * (i + 0.5) / steps, away = i % 2 == 0 ? 17 : -17;
            Paw(canvas, along + away * Math.Sqrt(0.5), side - along + away * Math.Sqrt(0.5), Math.PI / 4 + (i % 2 == 0 ? 0.16 : -0.16), 1);
        }
        return canvas;
    }

    /// <summary>Łapa zwrócona palcami w górę i obrócona o kąt: duża poduszka z trzech elips i cztery palce.</summary>
    static void Paw(Canvas canvas, double x, double y, double angle, double size)
    {
        const double alpha = 0.16;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        void Pad(double dx, double dy, double rx, double ry, double turn) =>
            canvas.Ellipse(x + (dx * cos - dy * sin) * size, y + (dx * sin + dy * cos) * size, rx * size, ry * size, angle + turn, alpha);
        Pad(0, 4.5, 7.6, 6.4, 0);
        Pad(-5, 8.2, 5, 4.4, -0.35);
        Pad(5, 8.2, 5, 4.4, 0.35);
        Pad(-11.4, -2.6, 3.3, 4.7, -0.5);
        Pad(-4.5, -8.8, 3.5, 5.2, -0.14);
        Pad(4.5, -8.8, 3.5, 5.2, 0.14);
        Pad(11.4, -2.6, 3.3, 4.7, 0.5);
    }
}
