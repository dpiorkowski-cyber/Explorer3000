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

    static readonly DataFormat<byte[]> Gnome = DataFormat.CreateBytesPlatformFormat(GnomeFormat);
    static readonly DataFormat<byte[]> UriList = DataFormat.CreateBytesPlatformFormat(UriListFormat);
    static readonly DataFormat<byte[]> KdeCut = DataFormat.CreateBytesPlatformFormat(KdeCutFormat);

    /// <summary>Pliki z serwera (sftp://): własny format aplikacji plus adresy jako tekst. Inne programy ich nie wkleją.</summary>
    static readonly DataFormat<byte[]> RemoteList = DataFormat.CreateBytesPlatformFormat("application/x-explorer3000-remote");

    public static async Task SetRemoteAsync(IClipboard clipboard, IReadOnlyList<string> uris, bool cut)
    {
        var item = new DataTransferItem();
        item.SetText(string.Join("\n", uris));
        item.Set(RemoteList, Encoding.UTF8.GetBytes((cut ? "cut" : "copy") + "\n" + string.Join("\n", uris)));
        var data = new DataTransfer();
        data.Add(item);
        await clipboard.SetDataAsync(data);
    }

    /// <summary>Wstawia pliki do schowka systemu: dla menedżerów plików, przeglądarek i jako tekst (ścieżki).</summary>
    public static async Task SetAsync(IClipboard clipboard, IReadOnlyList<string> paths, bool cut, string text)
    {
        var item = new DataTransferItem();
        item.SetText(text);
        item.Set(Gnome, FormatGnome(paths, cut));
        item.Set(UriList, FormatUriList(paths));
        if (cut) item.Set(KdeCut, Encoding.ASCII.GetBytes("1"));
        var data = new DataTransfer();
        data.Add(item);
        await clipboard.SetDataAsync(data);
    }

    /// <summary>
    /// Pliki ze schowka systemu (skopiowane tutaj albo w innym programie). Null, gdy w schowku nie ma plików.
    /// Wyjątek, gdy schowka nie da się odczytać - wtedy zostaje to, co aplikacja wie sama.
    /// </summary>
    public static async Task<(List<string> Paths, bool Cut)?> GetAsync(IClipboard clipboard)
    {
        var data = await clipboard.TryGetDataAsync();
        if (data == null) return null;
        try
        {
            if (await ReadText(data, RemoteList) is { } remote)
            {
                var lines = remote.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > 1) return (lines.Skip(1).ToList(), lines[0] == "cut");
            }
            if (await ReadText(data, Gnome) is { } gnome && ParseGnome(gnome) is { } g)
                return g;
            if (await ReadText(data, UriList) is { } list)
            {
                var paths = ParseUriList(list);
                if (paths.Count == 0) return null;
                bool cut = (await ReadText(data, KdeCut))?.Trim() == "1";
                return (paths, cut);
            }
            return null;
        }
        finally
        {
            (data as IDisposable)?.Dispose();
        }
    }

    static async Task<string?> ReadText(IAsyncDataTransfer data, DataFormat<byte[]> format) =>
        data.Contains(format) && await data.TryGetValueAsync(format) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
}
