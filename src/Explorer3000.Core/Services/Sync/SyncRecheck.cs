namespace Explorer3000.Services.Sync;

/// <summary>Element folderu widziany tuż przed zmianą. <see cref="IsLink"/>: dowiązanie (albo junction).</summary>
internal readonly record struct SyncListed(string Name, bool IsLink, SyncEngine.Entry Entry);

/// <summary>
/// Sprawdzenie tuż przed zmianą: od analizy mogło minąć dużo czasu (otwarty podgląd, „Usuń mimo to”, długa poprzednia
/// para), a usuwać i nadpisywać wolno tylko to, co nadal wygląda tak jak przy analizie. Czego nie da się sprawdzić
/// (wyjątek), zostaje.
/// </summary>
internal sealed class SyncRecheck(SyncPairPlan pp, SyncSide left, SyncSide right, CancellationToken ct, SyncFilter? filter = null)
{
    readonly Dictionary<(SyncSide, string), List<SyncListed>?> _dirs = new();
    readonly HashSet<(SyncSide, string)> _plainDirs = new();

    /// <summary>Ścieżki, pod którymi po usunięciu powstaje coś nowego (plik w miejsce folderu i odwrotnie).</summary>
    readonly HashSet<string> _replaced = pp.Actions.Where(a => !a.IsDelete && a.Kind != SyncActionKind.Conflict)
        .Select(a => a.Relative).ToHashSet(PathUtil.Comparer);

    static bool ToRight(SyncAction a) => a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteRight;

    (SyncSide Target, SyncSide Other, Dictionary<string, SyncEngine.Entry> Expected) Of(SyncAction a) =>
        ToRight(a) ? (right, left, pp.RightExpected) : (left, right, pp.LeftExpected);

    /// <summary>Powód wstrzymania całej pary: strona, na której coś było, zniknęła albo opustoszała. Null - w porządku.</summary>
    public string? Roots()
    {
        foreach (var (side, had, device) in new[] { (left, pp.LeftHadItems, pp.LeftDevice), (right, pp.RightHadItems, pp.RightDevice) })
        {
            // Pusty folder też mógł zniknąć razem z dyskiem: utworzony od nowa trafiłby na systemowy.
            bool gone = device is { } was && SyncEngine.OtherDevice(SyncEngine.FolderId(side.Root), was);
            if (gone || had && side.List("", ct) is not { Count: > 0 })
                return L.T($"Folder {side.Root} zniknął albo opustoszał od czasu analizy (odłączony dysk?) - nic w tej parze nie zmieniono.");
        }
        return null;
    }

    /// <summary>Usunięcie: null - można; "" - już tego nie ma; inaczej powód, dla którego zostaje.</summary>
    public string? Delete(SyncAction a)
    {
        var (target, other, expected) = Of(a);
        if (ThroughLink(target, a.Relative)) return L.T("ścieżka prowadzi teraz przez dowiązanie - nic nie zmieniono");
        if (Peek(target, a.Relative) is not { } now) return "";
        if (!_replaced.Contains(a.Relative) && Reappeared(other, a.Relative))
            return L.T("po drugiej stronie pojawiło się od czasu analizy - nie usunięto");
        if (now.IsLink || !expected.TryGetValue(a.Relative, out var was) || !Unchanged(now.Entry, was))
            return L.T("zmieniło się od czasu analizy - nie usunięto");
        if (was.IsDir && !SubtreeUnchanged(target, a.Relative, expected))
            return L.T("w folderze pojawiło się od czasu analizy coś nowego albo zmienionego - nie usunięto");
        return null;
    }

    /// <summary>Zapis pliku w miejsce docelowe: null - można; inaczej powód, dla którego to, co tam jest, zostaje.</summary>
    public string? Write(SyncAction a)
    {
        var (target, source, expected) = Of(a);
        if (ThroughLink(target, a.Relative)) return L.T("ścieżka prowadzi teraz przez dowiązanie - nic nie zmieniono");
        // Analiza nie bierze niczego przez dowiązanie; takie, które pojawiło się później, podstawiłoby coś spoza pary.
        if (!source.IsRemote && (ThroughLink(source, a.Relative) || LocalSide.Stat(source.PathOf(a.Relative)) is { IsLink: true }))
            return L.T("źródło to teraz dowiązanie - nie skopiowano");
        if (Peek(target, a.Relative) is not { } now) return null; // nic tam nie ma, więc nic nie przepadnie
        if (!a.Overwrite) return L.T("pojawił się w celu po analizie - nie nadpisano");
        return !now.IsLink && expected.TryGetValue(a.Relative, out var was) && Unchanged(now.Entry, was)
            ? null
            : L.T("zmienił się w celu od czasu analizy - nie nadpisano");
    }

    /// <summary>
    /// Utworzenie folderu: null - można; inaczej powód. Dowiązanie, które od analizy pojawiło się po drodze albo na
    /// miejscu, zaprowadziłoby nowe foldery poza parę.
    /// </summary>
    public string? CreateDirectory(SyncAction a)
    {
        var (target, _, _) = Of(a);
        return ThroughLink(target, a.Relative) || !target.IsRemote && LocalSide.Stat(target.PathOf(a.Relative)) is { IsLink: true }
            ? L.T("ścieżka prowadzi teraz przez dowiązanie - nic nie zmieniono")
            : null;
    }

    /// <summary>
    /// Element usunięty przez synchronizację znika z zapamiętanej listy folderu. Sama lista zostaje: pobierana od nowa po
    /// każdym usunięciu trwałaby na serwerze dłużej niż cała synchronizacja.
    /// </summary>
    public void Removed(SyncAction a)
    {
        if (!_dirs.TryGetValue((Of(a).Target, Path.GetDirectoryName(a.Relative) ?? ""), out var items) || items == null) return;
        var name = Path.GetFileName(a.Relative);
        items.RemoveAll(i => PathUtil.Comparer.Equals(i.Name, name));
    }

    bool Unchanged(SyncEngine.Entry now, SyncEngine.Entry was) =>
        now.IsDir == was.IsDir && (was.IsDir || now.Size == was.Size && (pp.SizeOnly || (now.Modified - was.Modified).Duration() <= SyncEngine.TimeTolerance));

    bool SubtreeUnchanged(SyncSide side, string dir, Dictionary<string, SyncEngine.Entry> expected)
    {
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            foreach (var i in side.List(d, ct) ?? [])
            {
                // Niedokończona kopia po przerwanym przebiegu nie jest danymi (skan też ją pomija).
                if (i.Name.EndsWith(SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                var rel = d + Path.DirectorySeparatorChar + i.Name;
                if (i.IsLink || !expected.TryGetValue(rel, out var was) || !Unchanged(i.Entry, was)) return false;
                if (was.IsDir) stack.Push(rel);
            }
        }
        return true;
    }

    /// <summary>Stan elementu: na dysku prosto z systemu, na serwerze z listy folderu (jednej na folder).</summary>
    SyncListed? Peek(SyncSide side, string relative) => side.IsRemote ? Find(side, relative, cached: true) : LocalSide.Stat(side.PathOf(relative));

    SyncListed? Find(SyncSide side, string relative, bool cached)
    {
        var parent = Path.GetDirectoryName(relative) ?? "";
        List<SyncListed>? items;
        if (!cached || !_dirs.TryGetValue((side, parent), out items))
            _dirs[(side, parent)] = items = side.List(parent, ct);
        var name = Path.GetFileName(relative);
        foreach (var i in items ?? [])
            if (PathUtil.Comparer.Equals(i.Name, name)) return i;
        return null;
    }

    /// <summary>
    /// Czy po drugiej stronie jest element o dokładnie tej nazwie (dysk bez rozróżniania wielkości liter nie myli).
    /// Pomijany przez filtry zadania się nie liczy - analiza też go nie widziała (wykluczony folder w miejscu pliku,
    /// opróżniony folder, z którego „uwzględnij” nic nie bierze).
    /// </summary>
    bool Reappeared(SyncSide side, string relative)
    {
        var found = side.IsRemote ? Find(side, relative, cached: true)
            : LocalSide.Stat(side.PathOf(relative)) != null ? Find(side, relative, cached: false) : null;
        return found is { } item && Seen(side, relative, item);
    }

    /// <summary>Czy skan z filtrami zadania wziąłby ten element (folder spoza „uwzględnij”: gdy coś w środku).</summary>
    bool Seen(SyncSide side, string relative, SyncListed item)
    {
        if (filter == null) return true;
        if (filter.IsExcluded(relative, item.Entry.IsDir)) return false;
        if (item.IsLink || Included(relative, item.Entry.IsDir)) return true;
        return item.Entry.IsDir && (side.List(relative, ct) ?? []).Any(i => !i.IsLink &&
            !i.Name.EndsWith(SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase) &&
            Seen(side, relative + Path.DirectorySeparatorChar + i.Name, i));
    }

    /// <summary>Element sam pasuje do „uwzględnij” albo leży w pasującym folderze.</summary>
    bool Included(string relative, bool isDirectory)
    {
        if (filter!.MatchesInclude(relative, isDirectory)) return true;
        for (var d = Path.GetDirectoryName(relative) ?? ""; d.Length > 0; d = Path.GetDirectoryName(d) ?? "")
            if (filter.MatchesInclude(d, true)) return true;
        return false;
    }

    /// <summary>Czy któryś folder nad elementem (poniżej folderu pary) jest dowiązaniem - zapis poszedłby poza parę.</summary>
    bool ThroughLink(SyncSide side, string relative)
    {
        if (side.IsRemote) return false;
        for (var d = Path.GetDirectoryName(relative) ?? ""; d.Length > 0; d = Path.GetDirectoryName(d) ?? "")
        {
            if (_plainDirs.Contains((side, d))) break;
            if (LocalSide.Stat(side.PathOf(d)) is not { } e) continue;
            if (e.IsLink) return true;
            _plainDirs.Add((side, d));
        }
        return false;
    }
}
