using System.Reflection;
using System.Text;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Zawartość schowka: ścieżki do wklejenia i adresy, których wkleić się nie da (<see cref="ClipboardUris"/>).</summary>
public sealed record ClipboardFiles(List<string> Paths, bool Cut, List<string> Skipped);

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

    /// <summary>Treść <c>x-special/gnome-copied-files</c>: „copy” albo „cut”, potem URI, każdy w osobnej linii.</summary>
    public static byte[] FormatGnome(IEnumerable<string> paths, bool cut) =>
        Encoding.UTF8.GetBytes((cut ? "cut" : "copy") + "\n" + string.Join("\n", paths.Select(ToUri)));

    /// <summary>Null, gdy to nie jest taka lista albo nie ma w niej żadnego adresu.</summary>
    public static ClipboardFiles? ParseGnome(string text)
    {
        var lines = SplitLines(text);
        if (lines.Count == 0) return null;
        bool cut = lines[0] == "cut";
        if (!cut && lines[0] != "copy") return null;
        var (paths, skipped) = ClipboardUris.Split(lines.Skip(1));
        return paths.Count + skipped.Count > 0 ? new ClipboardFiles(paths, cut, skipped) : null;
    }

    public static ClipboardFiles? ParseUriList(string text, bool cut)
    {
        var (paths, skipped) = ClipboardUris.Split(SplitLines(text).Where(l => !l.StartsWith('#')));
        return paths.Count + skipped.Count > 0 ? new ClipboardFiles(paths, cut, skipped) : null;
    }

    static List<string> SplitLines(string text) =>
        text.Replace("\r", "").Split('\n').Select(l => l.Trim().TrimEnd('\0')).Where(l => l.Length > 0).ToList();

    static readonly DataFormat<byte[]> Gnome = DataFormat.CreateBytesPlatformFormat(GnomeFormat);
    static readonly DataFormat<byte[]> UriList = DataFormat.CreateBytesPlatformFormat(UriListFormat);
    static readonly DataFormat<byte[]> KdeCut = DataFormat.CreateBytesPlatformFormat(KdeCutFormat);
    static readonly DataFormat<byte[]> KdeList = DataFormat.CreateBytesPlatformFormat("application/x-kde4-urilist");

    /// <summary>Pliki z serwera (sftp://): własny format aplikacji plus adresy jako tekst. Inne programy ich nie wkleją.</summary>
    static readonly DataFormat<byte[]> RemoteList = DataFormat.CreateBytesPlatformFormat("application/x-explorer3000-remote");

    public static async Task SetRemoteAsync(IClipboard clipboard, IReadOnlyList<string> uris, bool cut)
    {
        var item = new DataTransferItem();
        item.SetText(string.Join("\n", uris));
        // Rozdzielnik NUL: nazwa w archiwum albo na serwerze może mieć znak nowej linii (rozpadała się na dwie
        // nieistniejące ścieżki i plik po cichu nie był wklejany).
        item.Set(RemoteList, Encoding.UTF8.GetBytes((cut ? "cut" : "copy") + "\0" + string.Join("\0", uris)));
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
        if (cut) item.Set(KdeCut, Encoding.ASCII.GetBytes("1"));
        var data = new DataTransfer();
        data.Add(item);
        foreach (var p in paths) data.Add(UriItem(p));
        await clipboard.SetDataAsync(data);
    }

    /// <summary>
    /// Pozycja listy <c>text/uri-list</c> dla innych programów (schowek i przeciąganie). Avalonia na X11 tworzy tę listę
    /// tylko z obiektów plików: podana jako bajty była ogłaszana, ale pusta, i Dolphin nic nie wklejał. Obiekt folderu
    /// z Avalonii ma adres z „/” na końcu, z którego Dolphin robi folder o nazwie „file:⁄⁄⁄…” - stąd własny obiekt.
    /// </summary>
    public static DataTransferItem UriItem(string path) => DataTransferItem.CreateFile(PathItem.For(path));

    /// <summary>
    /// Sam adres pliku lub folderu, bez pytania dysku. Interfejsu <see cref="IStorageItem"/> Avalonia nie pozwala
    /// zaimplementować wprost, a do listy adresów czyta z niego tylko <c>Path</c> i <c>Name</c>.
    /// </summary>
    public class PathItem : DispatchProxy
    {
        string _path = "";

        public static IStorageItem For(string path)
        {
            var item = Create<IStorageItem, PathItem>();
            ((PathItem)(object)item)._path = path;
            return item;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Path" => new Uri(ToUri(_path)),
            "get_Name" => Path.GetFileName(_path),
            "get_CanBookmark" => false,
            "Dispose" => null,
            _ => throw new NotSupportedException(method?.Name),
        };
    }

    /// <summary>
    /// Pliki ze schowka systemu (skopiowane tutaj albo w innym programie). Null, gdy w schowku nie ma plików ani
    /// adresów. Wyjątek, gdy schowka nie da się odczytać - wtedy zostaje to, co aplikacja wie sama.
    /// </summary>
    public static async Task<ClipboardFiles?> GetAsync(IClipboard clipboard)
    {
        var data = await clipboard.TryGetDataAsync();
        if (data == null) return null;
        try
        {
            if (await ReadText(data, RemoteList) is { } remote)
            {
                var lines = remote.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > 1) return new ClipboardFiles(lines.Skip(1).ToList(), lines[0] == "cut", new List<string>());
            }
            if (await ReadText(data, Gnome) is { } gnome && ParseGnome(gnome) is { } g)
                return g;
            bool kdeCut = (await ReadText(data, KdeCut))?.Trim() == "1";
            if (await ReadText(data, UriList) is { } list)
                return ParseUriList(list, kdeCut);
            // X11: Avalonia nie podaje text/uri-list jako bajtów, tylko jako listę plików (Dolphin i inne programy bez
            // listy GNOME) - i sama odrzuca z niej adresy inne niż file://. O nich wiadomo z listy KDE albo z tekstu.
            var kde = await ReadText(data, KdeList);
            // Lista KDE z samymi plikami lokalnymi wystarcza: dla listy plików Avalonia pyta dysk o każdą pozycję w wątku okna.
            if (kde != null && ParseUriList(kde, kdeCut) is { Skipped.Count: 0 } all) return all;
            if (!data.Contains(DataFormat.File)) return null;
            var local = (await data.TryGetFilesAsync() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()
                .Select(p => p.Length > 1 ? p.TrimEnd('/') : p).ToList();
            var skipped = kde != null
                ? ClipboardUris.Missing(SplitLines(kde), local.Count)
                : ClipboardUris.Foreign(data.Contains(DataFormat.Text) ? await data.TryGetTextAsync() ?? "" : "");
            return local.Count + skipped.Count > 0 ? new ClipboardFiles(local, kdeCut, skipped) : null;
        }
        finally
        {
            (data as IDisposable)?.Dispose();
        }
    }

    static async Task<string?> ReadText(IAsyncDataTransfer data, DataFormat<byte[]> format) =>
        data.Contains(format) && await data.TryGetValueAsync(format) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
}
