using System.Diagnostics;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>Stan elementu w porównaniu dwóch folderów (albo dwóch plików).</summary>
public enum CompareState { OnlyLeft, OnlyRight, Different, Same }

/// <summary>
/// Wiersz porównania: ścieżka względem obu folderów, stan, rozmiar i data po obu stronach.
/// Folder tylko po jednej stronie to jeden wiersz z łącznym rozmiarem (bez listy jego zawartości).
/// </summary>
public sealed class CompareRow
{
    public string Relative { get; init; } = "";
    /// <summary>Pozycja w drzewie (folder, jego zawartość, następny folder…) - domyślna kolejność listy.</summary>
    public int Index { get; set; }
    public bool IsDirectory { get; init; }
    public CompareState State { get; set; }
    /// <summary>Folder po obu stronach: jego stan wynika z zawartości, więc w widoku różnic go nie pokazujemy.</summary>
    public bool IsContainer { get; init; }
    public long? LeftSize { get; set; }
    public long? RightSize { get; set; }
    /// <summary>Daty w UTC; do wyświetlania czas lokalny.</summary>
    public DateTime? LeftModified { get; init; }
    public DateTime? RightModified { get; init; }
    public string? Note { get; set; }
    public string LeftPath { get; init; } = "";
    public string RightPath { get; init; } = "";

    public string StateText => State switch
    {
        CompareState.OnlyLeft => L.T("Tylko po lewej"),
        CompareState.OnlyRight => L.T("Tylko po prawej"),
        CompareState.Different => IsContainer ? L.T("Różnice w środku") : L.T("Różne"),
        _ => L.T("Takie same"),
    };

    /// <summary>Kolejność stanów przy sortowaniu po stanie: najpierw różnice.</summary>
    public int Order => State switch
    {
        CompareState.Different => 0,
        CompareState.OnlyLeft => 1,
        CompareState.OnlyRight => 2,
        _ => 3,
    };

    public string LeftSizeText => SizeText(LeftSize, left: true);
    public string RightSizeText => SizeText(RightSize, left: false);
    public string LeftModifiedText => LeftModified is { } m ? Fmt.When(m.ToLocalTime(), seconds: true) : "";
    public string RightModifiedText => RightModified is { } m ? Fmt.When(m.ToLocalTime(), seconds: true) : "";
    /// <summary>Do sortowania po rozmiarze (brak elementu = -1).</summary>
    public long LeftBytes => LeftSize ?? -1;
    public long RightBytes => RightSize ?? -1;
    public DateTime LeftSort => LeftModified ?? DateTime.MinValue;
    public DateTime RightSort => RightModified ?? DateTime.MinValue;

    /// <summary>Ścieżka do listy; folder z separatorem na końcu, żeby odróżniał się od pliku.</summary>
    public string PathText => PathUtil.Printable(IsDirectory ? Relative + Path.DirectorySeparatorChar : Relative);
    public string Tooltip => Note == null ? PathUtil.Printable(Relative) : PathUtil.Printable(Relative) + "\n" + Note;
    /// <summary>Ścieżka do pokazania / skopiowania: po lewej, chyba że element jest tylko po prawej.</summary>
    public string MainPath => State == CompareState.OnlyRight ? RightPath : LeftPath;

    string SizeText(long? size, bool left)
    {
        if (size is not { } s) return State == (left ? CompareState.OnlyRight : CompareState.OnlyLeft) ? L.T("brak") : "";
        // Folder po obu stronach nie ma własnego rozmiaru (tylko foldery po jednej stronie mają sumę).
        if (IsContainer) return L.T("folder");
        return Fmt.Size(s);
    }
}

/// <summary>Postęp porównania (raportowany najwyżej kilka razy na sekundę).</summary>
public sealed record CompareProgress(int Items, string? Current, long BytesDone = 0, long BytesTotal = 0);

public sealed class CompareResult
{
    public required string Left { get; init; }
    public required string Right { get; init; }
    public bool AreFiles { get; init; }
    public bool Deep { get; init; }
    public List<CompareRow> Rows { get; } = new();
    /// <summary>Elementy, których nie udało się odczytać („ścieżka: komunikat”).</summary>
    public List<string> Errors { get; } = new();
    /// <summary>Pliki sprawdzone bajt po bajcie (ten sam rozmiar, inna data).</summary>
    public int DeepChecked { get; set; }
    /// <summary>Dowiązania i junctiony, których nie porównujemy - podsumowanie mówi, że były.</summary>
    public int SkippedLinks { get; set; }

    public int Count(CompareState state) => Rows.Count(r => !r.IsContainer && r.State == state);
    public bool Identical => Errors.Count == 0 && Rows.All(r => r.State == CompareState.Same);
}

/// <summary>
/// Porównanie dwóch folderów (rekurencyjnie) albo dwóch plików. Pliki różnią się, gdy mają inny rozmiar
/// albo inną datę modyfikacji (z tolerancją 2 s jak w synchronizacji - FAT zapisuje czas co 2 s).
/// Z <c>deep</c> pliki o tym samym rozmiarze i innej dacie są porównywane bajt po bajcie.
/// Dowiązań symbolicznych i junctionów nie odwiedzamy (jak synchronizacja). Wywoływać w tle.
/// </summary>
public static class FolderCompare
{
    const int Chunk = 1 << 20;

    public enum Filter { Differences, All, OnlyLeft, OnlyRight, Different }

    /// <summary>Przyciski filtra w oknie porównania (wspólne dla Windows i Linuxa).</summary>
    public static readonly (Filter Filter, string Label)[] Filters =
    {
        (Filter.Differences, L.T("Tylko różnice")),
        (Filter.All, L.T("Wszystko")),
        (Filter.OnlyLeft, L.T("Tylko po lewej")),
        (Filter.OnlyRight, L.T("Tylko po prawej")),
        (Filter.Different, L.T("Różne")),
    };

    public static bool Matches(CompareRow r, Filter f) => f switch
    {
        Filter.All => true,
        Filter.OnlyLeft => r.State == CompareState.OnlyLeft,
        Filter.OnlyRight => r.State == CompareState.OnlyRight,
        Filter.Different => r.State == CompareState.Different && !r.IsContainer,
        _ => r.State != CompareState.Same && !r.IsContainer,
    };

    public static int Count(IEnumerable<CompareRow> rows, Filter f) => rows.Count(r => Matches(r, f));

    /// <summary>Ile zajmują pliki, które są tylko po jednej stronie; null dla pozostałych przycisków filtra.</summary>
    public static long? Bytes(IEnumerable<CompareRow> rows, Filter f) => f switch
    {
        Filter.OnlyLeft => rows.Where(r => Matches(r, f) && !r.IsContainer).Sum(r => r.LeftSize ?? 0),
        Filter.OnlyRight => rows.Where(r => Matches(r, f) && !r.IsContainer).Sum(r => r.RightSize ?? 0),
        _ => null,
    };

    /// <summary>Wynik jednym zdaniem. Liczby stoją na przyciskach nad listą, więc tu ich nie ma.</summary>
    public static string Verdict(CompareResult r)
    {
        if (!r.AreFiles) return r.Identical ? L.T("Foldery są takie same.") : r.Rows.All(x => x.State == CompareState.Same) ? L.T("Nie znaleziono różnic w tym, co dało się odczytać.") : L.T("Foldery się różnią.");
        var row = r.Rows[0];
        if (row.State == CompareState.Same) return L.T("Pliki są takie same (ta sama zawartość).");
        long more = (row.RightSize ?? 0) - (row.LeftSize ?? 0);
        return more > 0 ? L.T($"Pliki się różnią: prawy jest większy o {Fmt.Size(more)}.") : more < 0 ? L.T($"Pliki się różnią: lewy jest większy o {Fmt.Size(-more)}.")
            : L.T($"Pliki się różnią: {row.Note?.ToLowerInvariant()}.");
    }

    /// <summary>To, czego z listy nie widać: porównana zawartość, pominięte dowiązania, nieodczytane elementy. Pusty, gdy nie ma o czym mówić.</summary>
    public static string Remarks(CompareResult r)
    {
        var parts = new List<string>();
        if (r.Errors.Count > 0) parts.Add(L.T($"nie udało się odczytać {r.Errors.Count} {SyncPreview.Pl(r.Errors.Count, "elementu", "elementów", "elementów")}"));
        // Bez tej wzmianki „takie same” zachęca do usunięcia jednej strony, choć dowiązanie może być tylko w niej.
        if (r.SkippedLinks > 0) parts.Add(L.T($"pominięto {r.SkippedLinks} {SyncPreview.Pl(r.SkippedLinks, "dowiązanie", "dowiązania", "dowiązań")}"));
        if (r.DeepChecked > 0) parts.Add(L.T($"porównano zawartość {r.DeepChecked} {SyncPreview.Pl(r.DeepChecked, "pliku", "plików", "plików")}"));
        var text = string.Join(" · ", parts);
        return text.Length == 0 ? "" : char.ToUpper(text[0]) + text[1..] + ".";
    }

    public static CompareResult Compare(string left, string right, bool deep = false,
        IProgress<CompareProgress>? progress = null, CancellationToken ct = default)
    {
        if (File.Exists(left) && File.Exists(right)) return CompareFiles(left, right, progress, ct);
        // Jeden z dwóch plików zniknął albo został przeniesiony.
        if (File.Exists(left) || File.Exists(right))
        {
            var gone = File.Exists(left) ? right : left;
            if (!Directory.Exists(gone)) throw new FileNotFoundException(L.T($"Nie ma już pliku „{Path.GetFileName(gone)}”."));
        }
        foreach (var side in new[] { left, right })
            if (!Directory.Exists(side)) throw new DirectoryNotFoundException(L.T($"Folder nie istnieje: {side}"));

        var result = new CompareResult { Left = left, Right = right, Deep = deep };
        var ctx = new Ctx(result, deep, progress, ct);
        CompareOnDeepStack(ctx, left, right);
        for (int i = 0; i < result.Rows.Count; i++) result.Rows[i].Index = i;
        ctx.Report(null, force: true);
        return result;
    }

    // =====================================================================
    // Dwa pliki
    // =====================================================================

    static CompareResult CompareFiles(string left, string right, IProgress<CompareProgress>? progress, CancellationToken ct)
    {
        var result = new CompareResult { Left = left, Right = right, AreFiles = true, Deep = true };
        // Rozmiar i data z celu dowiązania (sam link ma swoje), nazwy i ścieżki te, które podał użytkownik.
        var l = Target(left);
        var r = Target(right);
        var ln = Path.GetFileName(left);
        var rn = Path.GetFileName(right);
        var row = new CompareRow
        {
            Relative = string.Equals(ln, rn, PathUtil.Cmp) ? ln : $"{ln}  ↔  {rn}",
            LeftSize = l.Length,
            RightSize = r.Length,
            LeftModified = FileDate.Utc(l),
            RightModified = FileDate.Utc(r),
            LeftPath = left,
            RightPath = right,
        };
        if (l.Length != r.Length)
        {
            row.State = CompareState.Different;
            row.Note = L.T("Inny rozmiar");
        }
        else if (!CompareSpecial(row, left, right))
        {
            var ctx = new Ctx(result, true, progress, ct);
            bool same = SameContent(ctx, left, right, l.Length);
            result.DeepChecked = 1;
            row.State = same ? CompareState.Same : CompareState.Different;
            row.Note = same ? L.T("Ta sama zawartość") : L.T("Inna zawartość (ten sam rozmiar)");
        }
        result.Rows.Add(row);
        return result;
    }

    static FileInfo Target(string path)
    {
        var file = new FileInfo(path);
        return file.LinkTarget != null && file.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target ? target : file;
    }

    /// <summary>Potok, gniazdo albo urządzenie (rodzaj z <c>st_mode</c>); 0 - zwykły plik.</summary>
    static uint SpecialKind(string path) =>
        !OperatingSystem.IsWindows() && UnixNative.Stat(path, follow: true, out var st) && st.IsSpecial ? st.Mode & 0xF000 : 0;

    /// <summary>
    /// Potoku nie wolno otworzyć do porównania: czeka na piszącego bez końca i anulowanie nie pomaga.
    /// Gdy któraś strona jest plikiem specjalnym, porównujemy tylko rodzaj. False - obie strony to zwykłe pliki.
    /// </summary>
    static bool CompareSpecial(CompareRow row, string left, string right)
    {
        uint l = SpecialKind(left), r = SpecialKind(right);
        if (l == 0 && r == 0) return false;
        row.State = l == r ? CompareState.Same : CompareState.Different;
        row.Note = L.T("Plik specjalny (potok, gniazdo albo urządzenie) - zawartości nie porównano");
        return true;
    }

    // =====================================================================
    // Foldery
    // =====================================================================

    /// <summary>
    /// Porównanie na osobnym wątku z większym stosem: głębokie drzewo (do ok. 2000 poziomów - tyle mieści limit
    /// długości ścieżki, np. rozpakowane złośliwe archiwum) przepełniało stos wątku w tle i zabijało program.
    /// </summary>
    static void CompareOnDeepStack(Ctx ctx, string left, string right)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { CompareDir(ctx, left, right, ""); }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
        }, 16 * 1024 * 1024) { IsBackground = true };
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    sealed class Ctx
    {
        public readonly CompareResult Result;
        public readonly bool Deep;
        public readonly IProgress<CompareProgress>? Progress;
        public readonly CancellationToken Ct;
        public int Items;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        long _last = -1000;

        public Ctx(CompareResult result, bool deep, IProgress<CompareProgress>? progress, CancellationToken ct)
        {
            Result = result;
            Deep = deep;
            Progress = progress;
            Ct = ct;
        }

        public void Report(string? current, long done = 0, long total = 0, bool force = false)
        {
            if (Progress == null) return;
            var now = _clock.ElapsedMilliseconds;
            if (!force && now - _last < 120) return;
            _last = now;
            Progress.Report(new CompareProgress(Items, current, done, total));
        }
    }

    static readonly EnumerationOptions Opts = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>Dowiązania i junctiony pomijamy. Pliki chmurowe (OneDrive) mają ReparsePoint bez celu - te zostają.</summary>
    static bool IsLink(FileSystemInfo item) =>
        (item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null;

    /// <summary>Zawartość folderu (nazwa → element) albo null, gdy nie da się go odczytać.</summary>
    static Dictionary<string, FileSystemInfo>? List(Ctx ctx, string dir)
    {
        try
        {
            var map = new Dictionary<string, FileSystemInfo>(PathUtil.Comparer);
            foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Opts))
            {
                try
                {
                    if (IsLink(item))
                    {
                        ctx.Result.SkippedLinks++;
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    ctx.Result.Errors.Add($"{item.FullName}: {ex.Message}");
                    continue;
                }
                map[item.Name] = item;
            }
            return map;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.Result.Errors.Add($"{dir}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Porównuje zawartość dwóch folderów. Zwraca true, gdy są takie same.</summary>
    static bool CompareDir(Ctx ctx, string left, string right, string prefix)
    {
        ctx.Ct.ThrowIfCancellationRequested();
        ctx.Report(prefix.Length == 0 ? left : prefix);
        var l = List(ctx, left);
        var r = List(ctx, right);
        if (l == null || r == null) return false;

        var names = l.Keys.Union(r.Keys, PathUtil.Comparer).ToList();
        // Najpierw foldery, potem pliki, w obu grupach naturalnie po nazwie.
        names.Sort((a, b) =>
        {
            bool da = (l.TryGetValue(a, out var x) ? x : r[a]) is DirectoryInfo;
            bool db = (l.TryGetValue(b, out var y) ? y : r[b]) is DirectoryInfo;
            return da != db ? (da ? -1 : 1) : NaturalComparer.Compare(a, b);
        });

        bool same = true;
        foreach (var name in names)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            ctx.Items++;
            var rel = prefix.Length == 0 ? name : prefix + Path.DirectorySeparatorChar + name;
            l.TryGetValue(name, out var li);
            r.TryGetValue(name, out var ri);
            var lp = Path.Combine(left, name);
            var rp = Path.Combine(right, name);

            if (li == null || ri == null)
            {
                same = false;
                var only = li ?? ri!;
                bool isDir = only is DirectoryInfo;
                long size = isDir ? SizeOf(ctx, (DirectoryInfo)only) : ((FileInfo)only).Length;
                ctx.Result.Rows.Add(new CompareRow
                {
                    Relative = rel,
                    IsDirectory = isDir,
                    State = li != null ? CompareState.OnlyLeft : CompareState.OnlyRight,
                    LeftSize = li != null ? size : null,
                    RightSize = ri != null ? size : null,
                    LeftModified = li is FileInfo ? FileDate.Utc(li) : null,
                    RightModified = ri is FileInfo ? FileDate.Utc(ri) : null,
                    LeftPath = lp,
                    RightPath = rp,
                });
                continue;
            }

            if (li is DirectoryInfo ld && ri is DirectoryInfo rd)
            {
                var row = new CompareRow { Relative = rel, IsDirectory = true, IsContainer = true, LeftPath = lp, RightPath = rp };
                ctx.Result.Rows.Add(row);
                bool inner = CompareDir(ctx, ld.FullName, rd.FullName, rel);
                row.State = inner ? CompareState.Same : CompareState.Different;
                if (!inner) same = false;
                continue;
            }

            if (li is FileInfo lf && ri is FileInfo rf)
            {
                var row = new CompareRow
                {
                    Relative = rel,
                    LeftSize = lf.Length,
                    RightSize = rf.Length,
                    LeftModified = FileDate.Utc(lf),
                    RightModified = FileDate.Utc(rf),
                    LeftPath = lp,
                    RightPath = rp,
                };
                ctx.Result.Rows.Add(row);
                CompareFile(ctx, row, lf, rf);
                if (row.State != CompareState.Same) same = false;
                continue;
            }

            // Po jednej stronie folder, po drugiej plik o tej samej nazwie.
            same = false;
            bool leftDir = li is DirectoryInfo;
            ctx.Result.Rows.Add(new CompareRow
            {
                Relative = rel,
                IsDirectory = leftDir,
                State = CompareState.Different,
                LeftSize = li is FileInfo lfi ? lfi.Length : SizeOf(ctx, (DirectoryInfo)li),
                RightSize = ri is FileInfo rfi ? rfi.Length : SizeOf(ctx, (DirectoryInfo)ri),
                LeftModified = li is FileInfo ? FileDate.Utc(li) : null,
                RightModified = ri is FileInfo ? FileDate.Utc(ri) : null,
                Note = leftDir ? L.T("Po lewej folder, po prawej plik") : L.T("Po lewej plik, po prawej folder"),
                LeftPath = lp,
                RightPath = rp,
            });
        }
        return same;
    }

    static void CompareFile(Ctx ctx, CompareRow row, FileInfo l, FileInfo r)
    {
        if (l.Length != r.Length)
        {
            row.State = CompareState.Different;
            row.Note = L.T("Inny rozmiar");
            return;
        }
        if ((FileDate.Utc(l) - FileDate.Utc(r)).Duration() <= SyncEngine.TimeTolerance)
        {
            row.State = CompareState.Same;
            return;
        }
        if (!ctx.Deep)
        {
            row.State = CompareState.Different;
            row.Note = L.T("Inna data modyfikacji");
            return;
        }
        try
        {
            if (CompareSpecial(row, l.FullName, r.FullName)) return;
            bool same = SameContent(ctx, l.FullName, r.FullName, l.Length, row.Relative);
            ctx.Result.DeepChecked++;
            row.State = same ? CompareState.Same : CompareState.Different;
            row.Note = same ? L.T("Ta sama zawartość, inna data modyfikacji") : L.T("Inna zawartość (ten sam rozmiar)");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            row.State = CompareState.Different;
            row.Note = L.T($"Inna data modyfikacji; nie udało się porównać zawartości: {ex.Message}");
            ctx.Result.Errors.Add($"{row.Relative}: {ex.Message}");
        }
    }

    /// <summary>Łączny rozmiar plików w folderze (bez dowiązań).</summary>
    static long SizeOf(Ctx ctx, DirectoryInfo dir)
    {
        long total = 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            try
            {
                foreach (var item in d.EnumerateFileSystemInfos("*", Opts))
                {
                    if (IsLink(item)) continue;
                    if (item is DirectoryInfo sub) stack.Push(sub);
                    else if (item is FileInfo f) total += f.Length;
                    ctx.Items++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ctx.Result.Errors.Add($"{d.FullName}: {ex.Message}");
            }
            ctx.Report(d.FullName);
        }
        return total;
    }

    /// <summary>Porównanie bajt po bajcie (pliki o tym samym rozmiarze), z możliwością przerwania.</summary>
    static bool SameContent(Ctx ctx, string left, string right, long length, string? label = null)
    {
        const FileShare share = FileShare.ReadWrite | FileShare.Delete;
        using var a = new FileStream(left, FileMode.Open, FileAccess.Read, share, 1, FileOptions.SequentialScan);
        using var b = new FileStream(right, FileMode.Open, FileAccess.Read, share, 1, FileOptions.SequentialScan);
        var bufA = new byte[Chunk];
        var bufB = new byte[Chunk];
        long done = 0;
        while (true)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            int na = ReadFull(a, bufA);
            int nb = ReadFull(b, bufB);
            if (na != nb) return false;
            if (na == 0) return true;
            if (!bufA.AsSpan(0, na).SequenceEqual(bufB.AsSpan(0, nb))) return false;
            done += na;
            ctx.Report(label ?? Path.GetFileName(left), done, length);
        }
    }

    static int ReadFull(Stream s, byte[] buf)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = s.Read(buf, total, buf.Length - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
