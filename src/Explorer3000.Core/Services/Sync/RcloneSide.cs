using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Adres remote rclone jako strony pary (D32): <c>rclone:&lt;remote&gt;:&lt;ścieżka&gt;</c>, np. <c>rclone:proton:Kopie/Dom</c>.
/// Ścieżka jak w rclone (bez „/” na początku - względem korzenia remote; z „/” - bezwzględna, np. dla sftp).
/// </summary>
public static class RclonePath
{
    public const string Prefix = "rclone:"; // i18n: bez tłumaczenia (schemat adresu)

    public static bool IsRclone(string? path) =>
        path != null && path.Trim().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && TryParse(path, out _, out _);

    /// <summary>Remote i ścieżka; false, gdy to nie adres rclone albo nazwa remote jest pusta / niepoprawna.</summary>
    public static bool TryParse(string? path, out string remote, out string subPath)
    {
        remote = subPath = "";
        if (path == null) return false;
        var t = path.Trim();
        if (!t.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        t = t[Prefix.Length..];
        int colon = t.IndexOf(':');
        if (colon <= 0) return false;
        remote = t[..colon].Trim();
        if (remote.Length == 0 || remote.StartsWith('-') || remote.Any(c => c is '/' or '\\' or '\0' or '\n')) return false;
        subPath = t[(colon + 1)..].Replace('\\', '/');
        while (subPath.Length > 1 && subPath.EndsWith('/')) subPath = subPath[..^1];
        return true;
    }

    /// <summary>Jedna postać adresu (do porównań, stanu obustronnej i dziennika).</summary>
    public static string Canonical(string path) =>
        TryParse(path, out var r, out var p) ? $"{Prefix}{r}:{p}" : "";

    /// <summary>Argument dla rclone: <c>remote:ścieżka</c>.</summary>
    public static string Arg(string path) => TryParse(path, out var r, out var p) ? $"{r}:{p}" : throw new ArgumentException(path);

    public static string Remote(string path) => TryParse(path, out var r, out _) ? r : "";

    public static string Combine(string root, string relative)
    {
        var rel = relative.Replace('\\', '/').Trim('/');
        if (rel.Length == 0) return Canonical(root);
        TryParse(root, out var r, out var p);
        var sep = p.Length == 0 || p.EndsWith('/') ? "" : "/";
        return $"{Prefix}{r}:{p}{sep}{rel}";
    }

    /// <summary>Czy <paramref name="inner"/> to ten sam adres albo leży w <paramref name="outer"/>.</summary>
    public static bool IsSameOrInside(string inner, string outer)
    {
        var a = Canonical(inner);
        var b = Canonical(outer);
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        return a.StartsWith(b.EndsWith(':') || b.EndsWith('/') ? b : b + "/", StringComparison.Ordinal);
    }
}

/// <summary>Strona serwerowa (SFTP / FTP / WebDAV albo remote rclone): to, czego silnik potrzebuje poza skanowaniem.</summary>
internal interface IServerSide
{
    void Download(string relative, string localFile, Action<long>? progress, CancellationToken ct);
    bool Upload(string localFile, string relative, DateTime? modifiedUtc, Action<long>? progress, CancellationToken ct);
    string MoveToBin(string relative, CancellationToken ct, DateTime? now = null);
    void CleanBin(DateTime? now = null);

    /// <summary>Wysłane pliki, którym nie udało się ustawić daty ze źródła: (ścieżka względna, powód).</summary>
    List<(string Path, string Why)> DateProblems { get; }
}

/// <summary>
/// Remote rclone jako strona pary (D32, sposób b): program woła rclone (<c>lsjson</c>, <c>copyto</c>, <c>moveto</c>,
/// <c>mkdir</c>, <c>purge</c>) z limitami zadania (<c>--tpslimit</c>, <c>--checkers</c>). Usuwane i zastępowane pliki
/// trafiają do kosza synchronizacji w folderze pary, jak na serwerze SFTP.
/// </summary>
internal sealed class RcloneSide : SyncSide, IServerSide
{
    readonly CancellationToken _ct;
    readonly string[] _limits;
    bool? _preserves;

    public List<(string Path, string Why)> DateProblems { get; } = new();

    public RcloneSide(string path, CancellationToken ct, int tpsLimit = SyncJob.DefaultRcloneTpsLimit, int checkers = SyncJob.DefaultRcloneCheckers)
    {
        Root = RclonePath.Canonical(path);
        _ct = ct;
        var l = new List<string>();
        if (tpsLimit > 0) l.AddRange(["--tpslimit", tpsLimit.ToString(CultureInfo.InvariantCulture)]);
        if (checkers > 0) l.AddRange(["--checkers", checkers.ToString(CultureInfo.InvariantCulture)]);
        _limits = l.ToArray();
    }

    public override string Root { get; }
    public override bool IsRemote => true;
    public override string ScanKey => RclonePath.Prefix + RclonePath.Remote(Root);
    public override bool CaseInsensitive => false;
    public override bool IsFat => false;

    /// <summary>Daty z dokładnością do 2 s i możliwość ich ustawienia (<c>rclone backend features</c>, pole Precision w ns).</summary>
    public override bool PreservesTimes => _preserves ??= ReadPreservesTimes();

    /// <summary>Backend bez dat podaje Precision ≈ 100 lat; daty co do sekundy wystarczą (porównanie ma tolerancję 2 s).</summary>
    bool ReadPreservesTimes()
    {
        try
        {
            using var doc = JsonDocument.Parse(Rc(["backend", "features", RclonePath.Remote(Root) + ":"], _ct));
            return doc.RootElement.TryGetProperty("Precision", out var p) && p.TryGetInt64(out var ns) && ns <= 2_000_000_000;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    string Arg(string uri) => RclonePath.Arg(uri);

    public string UriOf(string relative) => RclonePath.Combine(Root, relative);

    public override string PathOf(string relative) => UriOf(relative);

    string Rc(IEnumerable<string> args, CancellationToken ct) => RcloneCli.Run(args.Concat(_limits), ct);

    /// <summary>Wpis pod adresem albo null (brak). Inne błędy (brak sieci, zła konfiguracja) - wyjątek.</summary>
    JsonElement? Stat(string uri, CancellationToken ct)
    {
        try
        {
            var json = Rc(["lsjson", "--stat", "--no-mimetype", Arg(uri)], ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch (RcloneException e) when (e.NotFound)
        {
            return null;
        }
    }

    public override bool Exists() => Stat(Root, _ct) is { } e && e.TryGetProperty("IsDir", out var d) && d.GetBoolean();

    public override bool CanCreate() => true;

    public override void EnsureRoot() => Rc(["mkdir", Arg(Root)], _ct);

    public override void CreateDirectory(string relative, CancellationToken ct) => Rc(["mkdir", Arg(UriOf(relative))], ct);

    public override List<SyncListed>? List(string relativeDir, CancellationToken ct)
    {
        var uri = UriOf(relativeDir);
        if (Stat(uri, ct) == null) return null;
        return ParseListing(Rc(["lsjson", "--no-mimetype", Arg(uri)], ct))
            .Select(i => new SyncListed(i.Path, false, new SyncEngine.Entry(i.IsDir, i.IsDir ? 0 : i.Size, i.IsDir ? default : i.ModifiedUtc)))
            .ToList();
    }

    public override Dictionary<string, SyncEngine.Entry> Scan(SyncFilter filter, SyncScanNotes notes, CancellationToken ct,
        SyncEngine.ScanCounter? counter = null)
    {
        if (counter != null) counter.Current = Root;
        var (code, json, log) = RcloneCli.RunRaw(new[] { "lsjson", "-R", "--no-mimetype", Arg(Root) }.Concat(_limits), ct);
        if (code != 0) throw new RcloneException(code, RcloneCli.Describe(code, log));
        var items = ParseListing(json);
        var result = BuildEntries(items, filter, notes.Errors, counter, notes.Unread, notes.ForLocal, notes);
        NoteLinks(SkippedLinks(log), filter, notes);
        return result;
    }

    /// <summary>
    /// Dowiązania, których rclone (remote „local”) nie pokazuje na liście, a tylko o nich pisze w dzienniku:
    /// „NOTICE: ścieżka: Can't follow symlink without -L/--copy-links”.
    /// </summary>
    internal static List<string> SkippedLinks(string log) =>
        Regex.Matches(log, @"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d NOTICE: (.+): Can't follow symlink without -L/--copy-links\r?$", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToList();

    /// <summary>Jak dowiązanie na serwerze SFTP: nie synchronizujemy, po drugiej stronie nic się nie zmienia; wpis w raporcie.</summary>
    void NoteLinks(IEnumerable<string> links, SyncFilter filter, SyncScanNotes notes)
    {
        foreach (var path in links)
        {
            var parts = path.Split('/');
            if (SyncVersions.IsServiceFolder(parts[0])) continue;
            var rel = path.Replace('/', Path.DirectorySeparatorChar);
            var folders = Enumerable.Range(1, parts.Length - 1).Select(n => string.Join(Path.DirectorySeparatorChar, parts[..n]));
            if (folders.Any(f => filter.IsExcluded(f, true))) continue; // w wykluczonym folderze
            if (filter.IsExcluded(rel, false) || filter.IsExcluded(rel, true))
            {
                notes.Hide(rel, isDirectory: false);
                continue;
            }
            notes.Links.Add(rel);
            notes.SkippedLinks.Add(RclonePath.Combine(Root, path));
        }
    }

    internal sealed record Item(string Path, bool IsDir, long Size, DateTime ModifiedUtc);

    internal static List<Item> ParseListing(string json)
    {
        var list = new List<Item>();
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var path = e.GetProperty("Path").GetString() ?? "";
            bool dir = e.TryGetProperty("IsDir", out var d) && d.GetBoolean();
            long size = e.TryGetProperty("Size", out var s) && s.TryGetInt64(out var n) ? Math.Max(0, n) : 0;
            var mod = e.TryGetProperty("ModTime", out var m) && DateTimeOffset.TryParse(m.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.UtcDateTime : default;
            if (path.Length > 0) list.Add(new Item(path, dir, size, mod));
        }
        return list;
    }

    /// <summary>
    /// Wpisy pary z płaskiej listy <c>lsjson -R</c>: te same pominięcia co na serwerze (foldery usługowe, znacznik celu,
    /// pliki tymczasowe), wykluczenia z zawartością i ochrona folderów z wykluczonymi elementami.
    /// </summary>
    internal static Dictionary<string, SyncEngine.Entry> BuildEntries(List<Item> items, SyncFilter filter, List<string> errors, SyncEngine.ScanCounter? counter,
        HashSet<string>? unread = null, bool forLocal = false, SyncScanNotes? hidden = null)
    {
        var result = new Dictionary<string, SyncEngine.Entry>(PathUtil.Comparer);
        var protectedDirs = new HashSet<string>(PathUtil.Comparer);
        var skippedDirs = new List<string>();
        // Rodzic przed dziećmi: porządek porządkowy („a” < „a/b”).
        foreach (var item in items.OrderBy(i => i.Path, StringComparer.Ordinal))
        {
            var slash = item.Path.LastIndexOf('/');
            var name = slash < 0 ? item.Path : item.Path[(slash + 1)..];
            var parent = slash < 0 ? "" : item.Path[..slash];
            if (skippedDirs.Any(d => item.Path.StartsWith(d + "/", StringComparison.Ordinal))) continue;
            bool top = parent.Length == 0;
            if (name.EndsWith(SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase)
                || (item.IsDir && top && SyncVersions.IsServiceFolder(name))
                || (!item.IsDir && top && name.Equals(SyncTargets.MarkerName, StringComparison.OrdinalIgnoreCase)))
            {
                if (item.IsDir) skippedDirs.Add(item.Path);
                continue;
            }
            var rel = item.Path.Replace('/', Path.DirectorySeparatorChar);
            var relParent = parent.Replace('/', Path.DirectorySeparatorChar);
            if (filter.IsExcluded(rel, item.IsDir))
            {
                if (relParent.Length > 0) protectedDirs.Add(relParent);
                if (item.IsDir) skippedDirs.Add(item.Path);
                hidden?.Hide(rel, item.IsDir);
                continue;
            }
            if (forLocal && !RemotePath.IsSafeLocalName(name))
            {
                errors.Add(SyncEngine.UnsafeName(parent, name));
                if (name.IndexOf(Path.DirectorySeparatorChar) < 0) unread?.Add(rel);
                else if (relParent.Length > 0) protectedDirs.Add(relParent);
                if (item.IsDir) skippedDirs.Add(item.Path);
                continue;
            }
            if (result.ContainsKey(rel))
            {
                errors.Add(L.T($"{item.Path}: nazwa różni się od innej tylko wielkością liter - pominięto"));
                unread?.Add(rel);
                continue;
            }
            result[rel] = item.IsDir ? new SyncEngine.Entry(true, 0, default) : new SyncEngine.Entry(false, item.Size, item.ModifiedUtc);
            if (!item.IsDir) counter?.Add(item.Size);
        }
        filter.ApplyIncludes(result, protectedDirs, hidden);
        SyncEngine.MarkProtected(result, protectedDirs);
        return result;
    }

    // ---------------------------------------------------------------- kopie i kosz

    public void Download(string relative, string localFile, Action<long>? progress, CancellationToken ct)
    {
        Rc(["copyto", Arg(UriOf(relative)), localFile], ct);
        if (File.Exists(localFile)) progress?.Invoke(new FileInfo(localFile).Length);
    }

    /// <summary>
    /// Wysyła plik. Stara wersja najpierw kopiowana po stronie serwera do kosza synchronizacji (gdy wysyłanie się nie
    /// uda, plik na miejscu zostaje nietknięty), potem <c>copyto</c> - rclone podmienia obiekt dopiero po pełnym wysłaniu.
    /// </summary>
    public bool Upload(string localFile, string relative, DateTime? modifiedUtc, Action<long>? progress, CancellationToken ct)
    {
        var dst = UriOf(relative);
        bool replaced = false;
        if (Stat(dst, ct) is { } old && !(old.TryGetProperty("IsDir", out var d) && d.GetBoolean()))
        {
            CopyNew(Arg(dst), Arg(BinTarget(relative, ct, null)), ct);
            replaced = true;
        }
        // Nowy plik: gdyby w międzyczasie ktoś utworzył go w celu, rclone ma odmówić zamiast nadpisać.
        if (replaced) Rc(["copyto", localFile, Arg(dst)], ct);
        else CopyNew(localFile, Arg(dst), ct);
        // Plik z innego serwera (przez plik tymczasowy) ma datę pobrania - ustawiamy datę źródła.
        if (modifiedUtc is { } m && m != default && Math.Abs((FileDate.Utc(localFile) - m).TotalSeconds) > 2)
        {
            try { Rc(["touch", "--no-create", "--timestamp", m.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture), Arg(dst)], ct); }
            catch (RcloneException e) { DateProblems.Add((relative, e.Message)); } // plik jest, tylko z inną datą
        }
        progress?.Invoke(new FileInfo(localFile).Length);
        return replaced;
    }

    /// <summary>
    /// Kopia pod nazwę, której przed chwilą nie było; plik, który zdążył się tam pojawić, zostaje (wyjątek).
    /// <c>--immutable</c> tego nie daje: przy <c>copyto</c> rclone (1.60-1.73) nadpisuje plik mimo tej opcji.
    /// </summary>
    void CopyNew(string source, string target, CancellationToken ct)
    {
        const int nothingTransferred = 9; // --error-on-no-transfer
        try { Rc(["copyto", "--ignore-existing", "--error-on-no-transfer", source, target], ct); }
        catch (RcloneException e) when (e.ExitCode == nothingTransferred) { throw Appeared(); }
    }

    static IOException Appeared() => new(L.T("pojawił się w celu po analizie - nie nadpisano"));

    /// <summary>Wolne miejsce w koszu: <c>.explorer3000-kosz/&lt;dzień&gt;/&lt;ścieżka&gt;</c>, z „ (2)” przy powtórce.</summary>
    string BinTarget(string relative, CancellationToken ct, DateTime? now)
    {
        var day = (now ?? DateTime.Now).ToString("yyyy-MM-dd");
        var target = RclonePath.Combine(Root, $"{SyncBin.Name}/{day}/{relative.Replace(Path.DirectorySeparatorChar, '/')}");
        if (Stat(target, ct) == null) return target;
        int slash = target.LastIndexOf('/');
        var parent = target[..slash];
        var name = target[(slash + 1)..];
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        for (int i = 2; ; i++)
        {
            var candidate = $"{parent}/{stem} ({i}){ext}";
            if (Stat(candidate, ct) == null) return candidate;
        }
    }

    public string MoveToBin(string relative, CancellationToken ct, DateTime? now = null)
    {
        var target = BinTarget(relative, ct, now);
        var source = UriOf(relative);
        // Gdy miejsce w koszu ktoś właśnie zajął: z --immutable rclone (1.60-1.73) kasuje źródło bez kopii, a z --ignore-existing
        // zostawia oba pliki. Kod wyjścia to w obu razach 0, więc sprawdzamy, czy plik zniknął. Po folderze mogą zostać puste
        // podfoldery (serwer bez przenoszenia folderów), dlatego dotyczy to tylko plików.
        Rc(["moveto", "--ignore-existing", Arg(source), Arg(target)], ct);
        if (Stat(source, ct) is { } left && !(left.TryGetProperty("IsDir", out var d) && d.GetBoolean())) throw Appeared();
        return target;
    }

    public void CleanBin(DateTime? now = null)
    {
        try
        {
            var bin = RclonePath.Combine(Root, SyncBin.Name);
            if (Stat(bin, _ct) == null) return;
            var limit = (now ?? DateTime.Now).Date.AddDays(-SyncBin.KeepDays);
            var days = ParseListing(Rc(["lsjson", "--dirs-only", "--no-mimetype", Arg(bin)], _ct));
            int left = days.Count;
            foreach (var d in days)
            {
                if (DateTime.TryParseExact(d.Path, "yyyy-MM-dd", null, DateTimeStyles.None, out var day) && day < limit)
                {
                    try
                    {
                        Rc(["purge", Arg(RclonePath.Combine(bin, d.Path))], _ct);
                        left--;
                    }
                    catch { }
                }
            }
            if (left == 0) Rc(["rmdirs", Arg(bin)], _ct);
        }
        catch { }
    }
}
