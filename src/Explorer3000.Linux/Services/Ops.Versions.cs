using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Przywracanie wcześniejszych wersji: zwykła operacja z kolejką i Ctrl+Z, a zastąpiony plik idzie do kosza.</summary>
public sealed partial class Ops
{
    const UnixFileMode OnlyOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <param name="extracted">Wersja wydobyta wcześniej do podglądu.</param>
    /// <param name="beside">Obok obecnego pliku, pod nazwą z datą.</param>
    /// <returns>Gdzie leży przywrócona wersja; null: nie przywrócono.</returns>
    public async Task<string?> RestoreVersionAsync(FileVersion version, string? extracted, string path, bool beside)
    {
        var folder = Path.GetDirectoryName(path)!;
        var abort = new CancellationTokenSource();
        using var busy = Busy(abort.Cancel);
        string? temp = null;
        bool near = false;
        try
        {
            var source = version.Path ?? extracted;
            if (source == null)
            {
                // Obok celu: gotowy plik tylko zmienia miejsce, zamiast zapisywać się drugi raz. Do folderu bez prawa zapisu
                // kopiuje dopiero administrator, o którego zapyta sama operacja.
                near = TreeDelete.CanChange(folder);
                temp = near ? TempFiles.Beside(folder, "wersja") : Path.Combine(Archives.TempRoot, "wersja-" + Guid.NewGuid().ToString("N")[..8]); // i18n: bez tłumaczenia (nazwa folderu)
                source = await ExtractVersionAsync(version, temp, abort.Token);
            }
            var plan = await Task.Run(() => FileVersions.RestorePlan(version, source, path, abort.Token));
            plan.TakesSource = near;
            var copy = plan.Steps[0].Dest;
            var what = L.T($"wcześniejsza wersja „{Path.GetFileName(path)}”");
            return await RunAsync(new Run(plan, [source], what, abort) { Kind = TransferKind.Restore, InPlaceOf = beside ? null : path }) ? beside ? copy : path : null;
        }
        catch (OperationCanceledException) { return null; }
        finally
        {
            if (temp != null) ArchiveUi.TryDelete(temp);
        }
    }

    /// <returns>Komunikat o cofnięciu.</returns>
    static async Task<string> PutBackAsync(IReadOnlyList<TrashItem> trashed, List<string> errors)
    {
        var back = new List<string>();
        foreach (var old in trashed)
            try { back.Add(await Task.Run(() => Trash.Restore(old))); }
            catch (Exception ex) { errors.Add($"{old.Name}: {ex.Message}"); }
        return L.T($"Cofnięto przywrócenie wersji. Z kosza: {string.Join(", ", back.Select(Path.GetFileName))}");
    }

    /// <summary>Wydobywa wersję do nowego folderu, do którego zajrzy tylko właściciel.</summary>
    public async Task<string> ExtractVersionAsync(FileVersion version, string into, CancellationToken abort)
    {
        using var card = _w.StartProgress(L.T("Wydobywanie wcześniejszej wersji"), delayMs: 400);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(abort, card.Token);
        try
        {
            return await Task.Run(() =>
            {
                Directory.CreateDirectory(into, OnlyOwner);
                return version.Extract!(into, either.Token);
            });
        }
        catch
        {
            ArchiveUi.TryDelete(into);
            throw;
        }
    }
}
