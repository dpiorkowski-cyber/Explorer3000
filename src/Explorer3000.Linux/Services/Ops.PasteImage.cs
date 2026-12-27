using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

public sealed partial class Ops
{
    /// <summary>„Wklej” w menu, a przy samym obrazku w schowku od razu z informacją, co powstanie.</summary>
    public static string PasteLabel => !ClipboardHasFiles && ClipboardImage.Available ? L.T("Wklej obrazek jako PNG") : L.T("Wklej");

    /// <summary>
    /// Zapisuje obrazek ze schowka jako nowy plik. Droga jest ta sama co przy kopiowaniu plików (z folderu tymczasowego),
    /// więc działa też na serwerze i w folderze administratora, a Ctrl+Z usuwa plik. Fałsz: w schowku nie ma obrazka.
    /// </summary>
    async Task<bool> PasteImageAsync(string targetDir)
    {
        if (SystemClipboard is not { } clip) return false;
        string? temp = null;
        try
        {
            if (await ClipboardImage.ReadPngAsync(clip) is not { } png) return false;
            temp = Directory.CreateTempSubdirectory("explorer3000-obrazek-").FullName;
            var folder = temp;
            var file = await Task.Run(() => PastedImage.Save(folder, png, DateTime.Now, name => PathUtil.Exists(Path.Combine(targetDir, name))));
            await TransferAsync([file], targetDir, isMove: false, temporarySource: true);
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się zapisać obrazka ze schowka: {ex.Message}"));
        }
        finally
        {
            if (temp != null) ArchiveUi.TryDelete(temp);
        }
        return true;
    }
}
