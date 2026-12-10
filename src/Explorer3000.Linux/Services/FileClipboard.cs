using System.Text;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Pliki w schowku systemu, wspólne z innymi menedżerami plików. Avalonia na X11 nie ma formatu listy plików,
/// ale przepuszcza dowolne formaty jako bajty - zapisujemy i czytamy więc standardowe formaty sami:
/// <c>x-special/gnome-copied-files</c> (Nemo, Nautilus, Caja, Thunar, PCManFM), <c>text/uri-list</c>
/// (przeglądarki, edytory) i <c>application/x-kde-cutselection</c> (wycinanie w Dolphinie).
/// </summary>
public static class FileClipboard
{
    public const string GnomeFormat = "x-special/gnome-copied-files";
    public const string UriListFormat = "text/uri-list";
    public const string KdeCutFormat = "application/x-kde-cutselection";

    /// <summary>Ścieżka -> URI <c>file://</c> z zakodowanymi znakami specjalnymi (spacje, #, %, polskie litery).</summary>
    public static string ToUri(string path) =>
        "file://" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>URI <c>file://</c> (także <c>file://localhost/</c>) -> ścieżka; null dla innych adresów.</summary>
    public static string? FromUri(string uri)
    {
        uri = uri.Trim();
        if (!uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = uri[7..];
        if (rest.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase)) rest = rest[9..];
        if (!rest.StartsWith('/')) return null; // file://inny-komputer/... - nie lokalny plik
        var path = Uri.UnescapeDataString(rest);
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    /// <summary>Treść <c>x-special/gnome-copied-files</c>: „copy” albo „cut”, potem URI, każdy w osobnej linii.</summary>
    public static byte[] FormatGnome(IEnumerable<string> paths, bool cut) =>
        Encoding.UTF8.GetBytes((cut ? "cut" : "copy") + "\n" + string.Join("\n", paths.Select(ToUri)));

    /// <summary>Treść <c>text/uri-list</c> (RFC 2483: wiersze zakończone CRLF).</summary>
    public static byte[] FormatUriList(IEnumerable<string> paths) =>
        Encoding.UTF8.GetBytes(string.Concat(paths.Select(p => ToUri(p) + "\r\n")));

    public static (List<string> Paths, bool Cut)? ParseGnome(string text)
    {
        var lines = SplitLines(text);
        if (lines.Count == 0) return null;
        bool cut = lines[0] == "cut";
        if (!cut && lines[0] != "copy") return null;
        var paths = lines.Skip(1).Select(FromUri).OfType<string>().ToList();
        return paths.Count > 0 ? (paths, cut) : null;
    }

    public static List<string> ParseUriList(string text) =>
        SplitLines(text).Where(l => !l.StartsWith('#')).Select(FromUri).OfType<string>().ToList();

    static List<string> SplitLines(string text) =>
        text.Replace("\r", "").Split('\n').Select(l => l.Trim().TrimEnd('\0')).Where(l => l.Length > 0).ToList();

    /// <summary>Wstawia pliki do schowka systemu: dla menedżerów plików, przeglądarek i jako tekst (ścieżki).</summary>
    public static async Task SetAsync(IClipboard clipboard, IReadOnlyList<string> paths, bool cut, string text)
    {
        var data = new DataObject();
        data.Set(DataFormats.Text, text);
        data.Set(GnomeFormat, FormatGnome(paths, cut));
        data.Set(UriListFormat, FormatUriList(paths));
        if (cut) data.Set(KdeCutFormat, Encoding.ASCII.GetBytes("1"));
        await clipboard.SetDataObjectAsync(data);
    }

    /// <summary>
    /// Pliki ze schowka systemu (skopiowane tutaj albo w innym programie). Null, gdy w schowku nie ma plików.
    /// Wyjątek, gdy schowka nie da się odczytać - wtedy zostaje to, co aplikacja wie sama.
    /// </summary>
    public static async Task<(List<string> Paths, bool Cut)?> GetAsync(IClipboard clipboard)
    {
        var formats = await clipboard.GetFormatsAsync() ?? Array.Empty<string>();
        if (formats.Contains(GnomeFormat) && await ReadText(clipboard, GnomeFormat) is { } gnome && ParseGnome(gnome) is { } g)
            return g;
        if (formats.Contains(UriListFormat) && await ReadText(clipboard, UriListFormat) is { } list)
        {
            var paths = ParseUriList(list);
            if (paths.Count == 0) return null;
            bool cut = formats.Contains(KdeCutFormat) && (await ReadText(clipboard, KdeCutFormat))?.Trim() == "1";
            return (paths, cut);
        }
        return null;
    }

    static async Task<string?> ReadText(IClipboard clipboard, string format) =>
        await clipboard.GetDataAsync(format) switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string s => s,
            _ => null,
        };
}
