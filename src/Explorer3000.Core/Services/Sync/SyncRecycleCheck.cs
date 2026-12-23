namespace Explorer3000.Services.Sync;

/// <summary>Ustawienia Kosza dysku, na którym leży plik (Windows). <paramref name="MaxBytes"/> null = limit nieznany.</summary>
public sealed record RecycleBinSettings(string Drive, bool Disabled, long? MaxBytes = null)
{
    /// <summary>
    /// Z surowych wartości rejestru: BitBucket\Volume\{GUID} (NukeOnDelete, MaxCapacity w MB) i zasady grupy
    /// (NoRecycleFiles, RecycleBinSize w procentach dysku). Bez zapisanego limitu Windows przyjmuje 10% z pierwszych
    /// 40 GB dysku i 5% reszty.
    /// </summary>
    public static RecycleBinSettings From(string drive, long totalBytes, int? nukeOnDelete, int? maxCapacityMb,
        int? noRecycleFiles = null, int? policySizePercent = null)
    {
        const long firstPart = 40L << 30;
        long? max =
            policySizePercent is >= 0 and <= 100 && totalBytes > 0 ? totalBytes / 100 * policySizePercent.Value
            : maxCapacityMb is >= 0 ? (long)maxCapacityMb.Value << 20
            : totalBytes > 0 ? Math.Min(totalBytes, firstPart) / 10 + Math.Max(0, totalBytes - firstPart) / 20
            : null;
        return new(drive, nukeOnDelete == 1 || noRecycleFiles == 1, max);
    }

    /// <summary>Czy element tej wielkości (plik albo cały folder) zostanie usunięty na stałe zamiast trafić do Kosza.</summary>
    public bool Loses(long bytes) => Disabled || MaxBytes is { } max && bytes > max;
}

/// <summary>Usunięcie albo zastąpienie, po którym starej zawartości nie będzie w Koszu.</summary>
/// <param name="Files">Ile plików przepadnie (usuwany folder: wszystkie pliki w nim).</param>
public sealed record SyncPermanentDelete(SyncPairPlan Pair, SyncAction Action, int Files, RecycleBinSettings Bin)
{
    public bool ToRight => Action.Kind is SyncActionKind.DeleteRight or SyncActionKind.CopyToRight;
}

/// <summary>
/// Co z planu synchronizacji zniknie na stałe, choć zadanie używa Kosza: Windows przy wyłączonym Koszu dysku albo
/// pliku (folderze) większym niż jego limit usuwa bez pytania. Ostrzeżenie w podglądzie - zachowanie jest jak w
/// Eksploratorze, bez własnego kosza na dysku stałym.
/// </summary>
public static class SyncRecycleCheck
{
    /// <param name="bins">Ustawienia Kosza dla ścieżki. Null (brak funkcji): system bez limitu Kosza. Null (wynik): dysk
    /// bez Kosza - synchronizacja używa tam własnego kosza w folderze pary, więc nic nie przepada.</param>
    public static List<SyncPermanentDelete> Find(SyncPlan plan, Func<string, RecycleBinSettings?>? bins)
    {
        var found = new List<SyncPermanentDelete>();
        // Z folderem wersji na dysku nic nie idzie do Kosza.
        if (bins == null || plan.Job.Versioning) return found;
        foreach (var pp in plan.Pairs.Where(p => p.Fatal == null))
        {
            foreach (var a in pp.Actions.Where(a => a.IsDelete || a.IsCopy && a.Overwrite))
            {
                bool right = a.Kind is SyncActionKind.DeleteRight or SyncActionKind.CopyToRight;
                var root = right ? pp.Pair.Right : pp.Pair.Left;
                if (SyncSide.IsServerPath(root)) continue; // serwer ma własny kosz synchronizacji
                var expected = right ? pp.RightExpected : pp.LeftExpected;

                long size;
                bool folder = a.IsDelete && a.IsDirectory;
                if (folder) size = a.Bytes;
                else if (expected.TryGetValue(a.Relative, out var old) && !old.IsDir) size = old.Size;
                else continue;

                if (bins(SyncEngine.PathIn(root, a.Relative)) is not { } bin || !bin.Loses(size)) continue;
                int files = 1;
                if (folder)
                {
                    var prefix = a.Relative + Path.DirectorySeparatorChar;
                    files = expected.Count(kv => !kv.Value.IsDir && kv.Key.StartsWith(prefix, PathUtil.Cmp));
                }
                if (files > 0) found.Add(new(pp, a, files, bin));
            }
        }
        return found;
    }
}
