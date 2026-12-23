using System.Text;

namespace Explorer3000.Services.Portal;

/// <summary>
/// Ścieżka POSIX ↔ <c>file://</c>. Kodujemy wszystko poza znakami niezastrzeżonymi i <c>/</c>
/// (każdy odbiorca to zdekoduje), bajty UTF-8 jako <c>%XX</c>.
/// </summary>
public static class FileUri
{
    public static string FromPath(string path)
    {
        if (!PosixPath.IsAbsolute(path)) throw new ArgumentException(L.T("Ścieżka musi być bezwzględna."), nameof(path));
        var sb = new StringBuilder("file://", path.Length + 16);
        foreach (var b in Encoding.UTF8.GetBytes(path))
        {
            char c = (char)b;
            bool plain = b < 0x80 && (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '.' or '_' or '~');
            if (plain) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary><c>file:///a%20b</c> → <c>/a b</c>; null dla innych schematów, hosta innego niż pusty / localhost i złych kodów.</summary>
    public static string? ToPath(string uri)
    {
        if (!uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = uri[7..];
        int slash = rest.IndexOf('/');
        if (slash < 0) return null;
        var host = rest[..slash];
        if (host.Length > 0 && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return null;
        var bytes = new List<byte>();
        var p = rest[slash..];
        for (int i = 0; i < p.Length; i++)
        {
            if (p[i] == '%')
            {
                if (i + 2 >= p.Length || !byte.TryParse(p.AsSpan(i + 1, 2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out var b)) return null;
                bytes.Add(b);
                i += 2;
            }
            else if (p[i] < 0x80) bytes.Add((byte)p[i]);
            else
            {
                // Niezakodowany znak spoza ASCII; para zastępcza (np. emoji) musi iść razem.
                int len = char.IsHighSurrogate(p[i]) && i + 1 < p.Length && char.IsLowSurrogate(p[i + 1]) ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(p.Substring(i, len)));
                i += len - 1;
            }
        }
        try
        {
            var path = new UTF8Encoding(false, true).GetString(bytes.ToArray());
            return path.Contains('\0') ? null : path;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
