using System.Text;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

// Losowe testy z modelem: Transfer.Plan / Execute / Cofnij / Ponów na prawdziwych plikach w piaskownicy (/tmp i
// /dev/shm jako drugi system plików). Model sprawdza tylko to, co musi być prawdą niezależnie od sposobu działania
// silnika: treść nie ginie (chyba że wybrano „Zastąp” dla tego pliku), cudze wpisy się nie zmieniają, po udanym
// przeniesieniu cel ma wszystko, Cofnij i Ponów przywracają stany, nie zostają pliki tymczasowe, wynik zgadza się
// z dyskiem, operacja się kończy.

public sealed class AuditRandomTransferTests
{
    [Fact]
    public void Random_transfers_keep_the_invariants()
    {
        if (Sys.IsRoot) return;
        Fuzz.Run("Transfer", 600, (d, t) =>
        {
            using var c = new TransferCase(d, t);
            c.Run();
        });
    }
}

/// <summary>Stan obu pól gry: klucz „A/…” albo „B/…”.</summary>
sealed class World
{
    public SortedDictionary<string, SnapEntry> Entries { get; } = new(StringComparer.Ordinal);

    public static World Take(Sandbox box)
    {
        var w = new World();
        foreach (var (k, v) in Snap.Take(box.A).Entries) w.Entries["A/" + k] = v with { Rel = "A/" + k, HardGroup = v.HardGroup == null ? null : "A/" + v.HardGroup };
        if (box.B != null)
            foreach (var (k, v) in Snap.Take(box.B).Entries) w.Entries["B/" + k] = v with { Rel = "B/" + k, HardGroup = v.HardGroup == null ? null : "B/" + v.HardGroup };
        return w;
    }

    /// <summary>Treść wpisu niezależna od miejsca (foldery nie mają treści).</summary>
    public static string? ContentKey(SnapEntry e) => e.Kind switch
    {
        'f' => $"plik {e.Size} B #{e.Hash}",
        // Windows kopiuje to, na co dowiązanie wskazuje (jak Eksplorator), samo dowiązanie nie jest treścią.
        'l' => OperatingSystem.IsWindows() ? null : $"dowiązanie -> {Trace.Q(e.Link)}",
        'p' => "FIFO",
        _ => null,
    };

    public Dictionary<string, int> Contents()
    {
        var m = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in Entries.Values)
            if (ContentKey(e) is { } k) m[k] = m.GetValueOrDefault(k) + 1;
        return m;
    }

    public static bool Under(string key, string root) => key == root || key.StartsWith(root + "/", StringComparison.Ordinal);

    public IEnumerable<KeyValuePair<string, SnapEntry>> Tree(string root) => Entries.Where(kv => Under(kv.Key, root));

    /// <summary>Czy wpis jest taki sam (bez nazwy, czasu folderu i grupy twardych dowiązań).</summary>
    public static bool SameEntry(SnapEntry a, SnapEntry b, bool times = true, bool dirModes = true) =>
        a.Kind == b.Kind && a.Size == b.Size && a.Hash == b.Hash && a.Link == b.Link
        && (a.Kind != 'f' || !times || a.MtimeTicks == b.MtimeTicks)
        && (a.Kind == 'l' || a.Kind == 'd' && !dirModes || a.Mode == b.Mode);
}

sealed class TransferCase : IDisposable
{
    readonly Dice _d;
    readonly Trace _t;
    readonly Sandbox _box;
    readonly TreeGen _gen;
    readonly string _s, _ta, _tb;
    string _target = "";
    /// <summary>Czy w przypadku są dowiązania (Windows: częściej bez nich, bo tylko wtedy sprawdzany jest cały układ w celu).</summary>
    readonly bool _links;
    int _extra;

    public TransferCase(Dice d, Trace t)
    {
        _d = d;
        _t = t;
        _box = new Sandbox(secondFs: true);
        _links = !OperatingSystem.IsWindows() || d.Chance(40);
        // Czasem pliki większe niż bufor kopiowania (przerwanie w środku pliku) i same złośliwe nazwy.
        _gen = new TreeGen(d, _box, t, new TreeOptions { MaxEntries = 4, MaxDepth = 3, NastyPercent = d.Chance(10) ? 80 : 20, BigFiles = d.Chance(8), Symlinks = _links });
        _s = Path.Combine(_box.A, "s");
        _ta = Path.Combine(_box.A, "t");
        _tb = Path.Combine(_box.B ?? _box.A, "u");
    }

    public void Dispose() => _box.Dispose();

    // ------------------------------------------------------------------ ścieżki

    static string RealDir(string path, int depth = 0)
    {
        var full = Path.GetFullPath(path);
        var cur = Path.GetPathRoot(full)!;
        foreach (var part in full[cur.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(cur, part);
            if (depth < 8 && Sys.LStat(next) is { Kind: 'l' } && new FileInfo(next).LinkTarget is { } target)
                cur = RealDir(Path.GetFullPath(Path.Combine(cur, target)), depth + 1);
            else cur = next;
        }
        return cur;
    }

    /// <summary>Ten sam wpis bez dowiązań w folderach nadrzędnych.</summary>
    static string Real(string path) => Path.Combine(RealDir(Path.GetDirectoryName(path)!), Path.GetFileName(path));

    string Key(string abs)
    {
        var real = Real(abs);
        string In(string root) => real[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');
        if (real.StartsWith(_box.A + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return "A/" + In(_box.A);
        if (_box.B != null && real.StartsWith(_box.B + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return "B/" + In(_box.B);
        return "poza/" + real;
    }

    string DirKey(string absDir)
    {
        var real = RealDir(absDir);
        if (real == _box.A) return "A";
        if (real == _box.B) return "B";
        return Key(real);
    }

    string Abs(string key) => key == "A" ? _box.A : key == "B" ? _box.B! : Path.Combine(key[0] == 'A' ? _box.A : _box.B!, key[2..].Replace('/', Path.DirectorySeparatorChar));

    string Show(string abs) => Trace.Q(Key(abs));

    // ------------------------------------------------------------------ świat

    void Generate(string targetRoot)
    {
        Directory.CreateDirectory(_s);
        Directory.CreateDirectory(targetRoot);
        _t.Add("źródła w A/s:");
        _gen.Fill(_s);
        if (Directory.GetFileSystemEntries(_s).Length == 0) _gen.MakeFile(Path.Combine(_s, "a"));
        _t.Add($"cel {Show(targetRoot)}:");
        Mirror(_s, targetRoot, 0);
        if (_d.Chance(40)) _gen.Fill(targetRoot, 1);
    }

    /// <summary>W celu powstają odpowiedniki części źródeł (konflikty, scalanie, dowiązania do źródeł).</summary>
    void Mirror(string from, string to, int depth)
    {
        if (depth > 3) return;
        string[] names;
        try { names = Directory.GetFileSystemEntries(from).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray()!; }
        catch { return; }
        foreach (var name in names)
        {
            if (!_d.Chance(40)) continue;
            var src = Path.Combine(from, name);
            var dst = Path.Combine(to, name);
            if (Sys.LStat(dst) != null || Sys.LStat(src) is not { } st) continue;
            try
            {
                int what = _d.Next(16);
                if (!_links && (what is 7 or 9 or > 9)) what = 0;
                switch (what)
                {
                    case 0 or 1 or 2 or 3 or 4:
                        if (st.Kind == 'd')
                        {
                            Directory.CreateDirectory(dst);
                            _t.Add($"folder {Show(dst)}");
                            Mirror(src, dst, depth + 1);
                        }
                        else _gen.MakeFile(dst);
                        break;
                    case 5: _gen.MakeFile(dst); break;
                    case 6:
                        Directory.CreateDirectory(dst);
                        _t.Add($"folder {Show(dst)}");
                        break;
                    case 7:
                        _box.Symlink(dst, src);
                        _t.Add($"dowiązanie {Show(dst)} -> {Show(src)}");
                        break;
                    case 8:
                        if (st.Kind == 'f' && Sys.LStat(to)!.Value.Dev == st.Dev)
                        {
                            Sys.HardLink(src, dst);
                            _t.Add($"twarde dowiązanie {Show(dst)} = {Show(src)}");
                        }
                        break;
                    case 9:
                        _box.Symlink(dst, from);
                        _t.Add($"dowiązanie {Show(dst)} -> folder {Show(from)}");
                        break;
                    case 11: // dowiązanie do podfolderu źródła
                        if (st.Kind != 'd' || Folders(src) is not { Count: > 0 } inner) break;
                        var sub = _d.Pick(inner);
                        _box.Symlink(dst, sub);
                        _t.Add($"dowiązanie {Show(dst)} -> folder {Show(sub)}");
                        break;
                    case 12 or 13 or 14: // druga nazwa folderu, który w celu już jest (dwie drogi do jednego miejsca)
                        var siblings = Directory.GetDirectories(to).Where(x => Sys.LStat(x) is { Kind: 'd' }).OrderBy(x => x, StringComparer.Ordinal).ToList();
                        if (st.Kind != 'd' || siblings.Count == 0) break;
                        var same = _d.Pick(siblings);
                        _box.Symlink(dst, same);
                        _t.Add($"dowiązanie {Show(dst)} -> folder {Show(same)}");
                        break;
                    default:
                        _box.Symlink(dst, "nie-ma-takiego");
                        _t.Add($"dowiązanie wiszące {Show(dst)}");
                        break;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    string LinkTo(string name, string dir)
    {
        if (!_links) return dir;
        var link = Path.Combine(_box.A, name);
        if (Sys.LStat(link) == null)
        {
            _box.Symlink(link, dir);
            _t.Add($"dowiązanie {Show(link)} -> {Trace.Q(dir == _box.A ? "A" : DirKey(dir))}");
        }
        return link;
    }

    List<string> Folders(string root)
    {
        var list = new List<string>();
        foreach (var (k, v) in Snap.Take(root).Entries)
            if (v.Kind == 'd') list.Add(Path.Combine(root, k.Replace('/', Path.DirectorySeparatorChar)));
        return list;
    }

    string ChooseTarget(int kind, string mirrored)
    {
        switch (kind)
        {
            case 0 or 1: return _ta;
            case 2 or 3: return _tb;
            case 4: return _s;
            case 5:
            {
                var f = Folders(mirrored);
                return f.Count > 0 ? _d.Pick(f) : mirrored;
            }
            case 6:
            {
                var f = Folders(_s);
                return f.Count > 0 ? _d.Pick(f) : _s;
            }
            case 7: return LinkTo("ls", _s);
            case 8: return LinkTo("lt", mirrored);
            default:
            {
                var f = Folders(_s);
                return LinkTo("lf", f.Count > 0 ? _d.Pick(f) : _s);
            }
        }
    }

    List<string> ChooseSources()
    {
        var all = Snap.Take(_s).Entries.Keys.ToList();
        var top = all.Where(k => !k.Contains('/')).ToList();
        var chosen = new List<string>();
        if (top.Count == 0) return chosen;
        foreach (var _ in _d.Many(1, 4, 55))
        {
            var rel = _d.Chance(20) ? _d.Pick(all) : _d.Pick(top);
            var path = Path.Combine(_s, rel.Replace('/', Path.DirectorySeparatorChar));
            // Część zaznaczeń przez dowiązanie do folderu (panel pokazany przez skrót).
            if (_d.Chance(8)) path = Path.Combine(LinkTo("ls", _s), rel.Replace('/', Path.DirectorySeparatorChar));
            chosen.Add(path);
        }
        return chosen;
    }

    void Lock(IReadOnlyList<string> roots)
    {
        if (!_d.Chance(15)) return;
        foreach (var _ in _d.Many(1, 3, 40))
        {
            var root = _d.Pick(roots);
            var folders = Folders(root);
            bool self = folders.Count == 0 || _d.Chance(30);
            var dir = self ? root : _d.Pick(folders);
            int mode = !self && _d.Chance(25) ? 0 : 0x16D;
            try
            {
                Sys.Chmod(dir, mode);
                _t.Add($"prawa {Convert.ToString(mode, 8)} {Trace.Q(DirKey(dir))}");
            }
            catch (IOException) { }
        }
    }

    // ------------------------------------------------------------------ cudze zmiany

    string NewText() => $"zmiana-{++_extra}";

    void WriteNew(string path)
    {
        _box.Guard(path);
        File.WriteAllText(path, NewText());
        File.SetLastWriteTimeUtc(path, new DateTime(2025, 5, 5, 5, 5, _extra % 60, DateTimeKind.Utc));
    }

    /// <summary>Jedna zmiana zrobiona „przez kogoś innego” w okolicy operacji.</summary>
    void Mutate(IReadOnlyList<(string Source, string Dest)> pairs)
    {
        if (pairs.Count == 0) return;
        var (source, dest) = _d.Pick(pairs);
        var files = new List<string>();
        var dirs = new List<string>();
        foreach (var root in new[] { source, dest })
        {
            if (Sys.LStat(root) is not { } st) continue;
            if (st.Kind != 'd') { files.Add(root); continue; }
            dirs.Add(root);
            foreach (var (k, v) in Snap.Take(root).Entries)
                (v.Kind == 'd' ? dirs : files).Add(Path.Combine(root, k.Replace('/', Path.DirectorySeparatorChar)));
        }
        int what = _d.Next(16);
        try
        {
            switch (what)
            {
                case 0: // zmiana treści
                    if (files.Count == 0) return;
                    var f = _d.Pick(files);
                    if (Sys.LStat(f) is not { Kind: 'f' }) return;
                    WriteNew(f);
                    _t.Add($"  zmiana treści {Show(f)}");
                    break;
                case 1: // usunięcie
                    if (files.Count == 0) return;
                    var del = _d.Pick(files);
                    _box.Guard(del);
                    File.Delete(del);
                    _t.Add($"  usunięto {Show(del)}");
                    break;
                case 2: // plik pod nazwą celu
                    if (Sys.LStat(dest) != null) return;
                    WriteNew(dest);
                    _t.Add($"  powstał plik {Show(dest)}");
                    break;
                case 3: // folder pod nazwą celu
                    if (Sys.LStat(dest) != null) return;
                    _box.Guard(dest);
                    Directory.CreateDirectory(dest);
                    WriteNew(Path.Combine(dest, "obcy"));
                    _t.Add($"  powstał folder {Show(dest)} z plikiem „obcy”");
                    break;
                case 4: // cel zamieniony w dowiązanie do źródła
                    if (!_links || Sys.LStat(dest) is { Kind: 'd' } || Sys.LStat(source) == null) return;
                    _box.Guard(dest);
                    File.Delete(dest);
                    _box.Symlink(dest, source);
                    _t.Add($"  {Show(dest)} to teraz dowiązanie do {Show(source)}");
                    break;
                case 5: // nowy plik w folderze
                    if (dirs.Count == 0) return;
                    var dir = _d.Pick(dirs);
                    var added = Path.Combine(dir, _d.Chance(30) ? "a" : "dodany");
                    if (Sys.LStat(added) != null) return;
                    WriteNew(added);
                    _t.Add($"  dodano {Show(added)}");
                    break;
                case 6: // folder bez prawa zapisu
                    if (dirs.Count == 0) return;
                    var ro = _d.Pick(dirs);
                    _box.Guard(ro);
                    Sys.Chmod(ro, 0x16D);
                    _t.Add($"  prawa 555 {Show(ro)}");
                    break;
                case 7: // cel zamieniony w twarde dowiązanie źródła
                    if (Sys.LStat(dest) is { Kind: 'd' } || Sys.LStat(source) is not { Kind: 'f' }) return;
                    _box.Guard(dest);
                    File.Delete(dest);
                    Sys.HardLink(source, dest);
                    _t.Add($"  {Show(dest)} to teraz twarde dowiązanie {Show(source)}");
                    break;
                case 8: // źródło zamienione w potok
                    if (OperatingSystem.IsWindows() || Sys.LStat(source) is not { Kind: 'f' }) return;
                    _box.Guard(source);
                    File.Delete(source);
                    Sys.MkFifo(source);
                    _t.Add($"  {Show(source)} to teraz potok");
                    break;
                case 9: // źródło zamienione w folder
                    if (Sys.LStat(source) is not { Kind: 'f' }) return;
                    _box.Guard(source);
                    File.Delete(source);
                    Directory.CreateDirectory(source);
                    WriteNew(Path.Combine(source, "obcy"));
                    _t.Add($"  {Show(source)} to teraz folder z plikiem „obcy”");
                    break;
                case 10: // cel (plik) zamieniony w folder
                    if (Sys.LStat(dest) is not { Kind: 'f' }) return;
                    _box.Guard(dest);
                    File.Delete(dest);
                    Directory.CreateDirectory(dest);
                    _t.Add($"  {Show(dest)} to teraz folder");
                    break;
                case 12: // folder celu zamieniony w dowiązanie do folderu źródła
                {
                    var dp = Path.GetDirectoryName(dest)!;
                    var sp = Path.GetDirectoryName(source)!;
                    if (!_links || Sys.LStat(dp) is not { Kind: 'd' } || DirKey(dp) == DirKey(_target) || dp == _box.A || dp == _box.B || World.Under(DirKey(sp), DirKey(dp))) return;
                    _box.Guard(dp);
                    Directory.Move(dp, dp + ".stary");
                    _box.Symlink(dp, sp);
                    _t.Add($"  {Show(dp)} przemianowany, w jego miejscu dowiązanie do {Trace.Q(DirKey(sp))}");
                    break;
                }
                case 13: // ktoś zmienia nazwę folderu źródłowego
                {
                    if (Sys.LStat(source) is not { Kind: 'd' }) return;
                    _box.Guard(source);
                    Directory.Move(source, source + ".nowa");
                    _t.Add($"  zmiana nazwy {Show(source)} -> …nowa");
                    break;
                }
                case 14 or 15: // coś nowego pod starą nazwą źródła (albo pod nazwą celu)
                {
                    var free = Sys.LStat(source) == null ? source : dest;
                    if (Sys.LStat(free) != null) return;
                    WriteNew(free);
                    _t.Add($"  powstał plik {Show(free)}");
                    break;
                }
                default: // treść zmieniona, data zachowana (jak kontener albo baza)
                    if (files.Count == 0) return;
                    var k2 = _d.Pick(files);
                    if (Sys.LStat(k2) is not { Kind: 'f' }) return;
                    var time = File.GetLastWriteTimeUtc(k2);
                    _box.Guard(k2);
                    File.WriteAllText(k2, NewText());
                    File.SetLastWriteTimeUtc(k2, time);
                    _t.Add($"  zmiana treści z zachowaną datą {Show(k2)}");
                    break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ niezmienniki

    void NoTemporaries(World now, string when, params World[] references)
    {
        var known = references.SelectMany(r => r.Entries.Keys).Select(k => k[(k.LastIndexOf('/') + 1)..]).ToHashSet(StringComparer.Ordinal);
        foreach (var k in now.Entries.Keys)
        {
            var name = k[(k.LastIndexOf('/') + 1)..];
            if (!name.EndsWith(".e3k-part", StringComparison.Ordinal) && !name.StartsWith(".e3k-", StringComparison.Ordinal)) continue;
            var original = System.Text.RegularExpressions.Regex.Replace(name, @" \(\d+\)(?=(\.[^.]*)?$)", "");
            Fuzz.Check(known.Contains(name) || known.Contains(original), "tymczasowe", $"po „{when}” został plik tymczasowy {Trace.Q(k)}");
        }
    }

    static string Listing(IEnumerable<string> items) => string.Join("\n    ", items);

    static string Dump(World w) => "\n    " + Listing(w.Entries.Values.Select(e => e.ToString()));

    sealed class Hook : IProgress<SyncProgress>
    {
        public Action<int>? On;
        string _last = "";
        int _count;

        public void Report(SyncProgress p)
        {
            if (p.Current.Length == 0 || p.Current == _last) return;
            _last = p.Current;
            On?.Invoke(_count++);
        }
    }

    public void Run()
    {
        int targetKind = _d.Next(10);
        var mirrored = targetKind is 2 or 3 ? _tb : _ta;
        Generate(mirrored);
        _target = ChooseTarget(targetKind, mirrored);
        var sources = ChooseSources();
        if (sources.Count == 0) return;
        bool isMove = _d.Chance(50);
        Lock(new[] { _s, mirrored });
        // Czego użytkownik nie widzi (folder bez praw), tego nie zaznaczy.
        // (Ten sam element dwa razy w zaznaczeniu się nie zdarza.)
        sources = sources.Where(x => Sys.LStat(x) != null).DistinctBy(Real).ToList();
        if (sources.Count == 0) return;
        bool temporary = !isMove && _d.Chance(6);
        _t.Add($"{(isMove ? "PRZENIEŚ" : "KOPIUJ")} [{string.Join(", ", sources.Select(x => Show(x) + (x == Real(x) ? "" : " (przez dowiązanie)")))}] do {Trace.Q(DirKey(_target))}"
               + (RealDir(_target) != _target ? " (przez dowiązanie)" : "") + (temporary ? " (źródła tymczasowe)" : ""));
        _box.Guard(sources);
        _box.Guard(_target);

        var start = World.Take(_box);
        TransferPlan plan;
        try
        {
            plan = Fuzz.Guarded("Plan", () => Transfer.Plan(sources, _target, isMove, default), 8, _box.PokeFifos);
        }
        catch (InvalidOperationException ex)
        {
            _t.Add("Plan odmówił: " + ex.Message);
            var now = World.Take(_box);
            Fuzz.Check(SameWorld(start, now), "plan-rusza-dysk", "Plan odmówił, a dysk się zmienił");
            return;
        }
        plan.TemporarySource = temporary;

        foreach (var s in plan.Steps.Where(s => s.IsConflict))
        {
            int c = _d.Next(4);
            // Wine: zastąpienie dowiązania zostawia jego znacznik i pliku nie da się otworzyć (brak Wine, nie programu).
            if (OperatingSystem.IsWindows() && Sys.LStat(s.Dest) is { Kind: 'l' }) s.Choice = ConflictChoice.KeepBoth;
            else if (c > 0) s.Choice = c switch { 1 => ConflictChoice.Replace, 2 => ConflictChoice.Skip, _ => ConflictChoice.KeepBoth };
        }
        foreach (var s in plan.Steps)
            _t.Add($"  krok {Show(s.Source)} -> {Show(s.Dest)}{(s.IsDirectory ? " [folder]" : "")}{(s.IsConflict ? $" [konflikt: {s.Choice}]" : "")}{(s.AutoKeepBoth ? " [oba]" : "")}{(s.Refusal != null ? " [odmowa: " + s.Refusal + "]" : "")}");

        var pairs = plan.Steps.Select(s => (s.Source, s.Dest)).ToList();
        // Gdzie wolno powstawać nowym wpisom: folder docelowy i (scalanie) prawdziwe foldery celów kroków -
        // „folder o tej nazwie” w celu może być dowiązaniem, wtedy zapis idzie przez nie.
        var writable = plan.Steps.Select(s => DirKey(Path.GetDirectoryName(s.Dest)!)).Append(DirKey(_target)).Distinct().ToList();
        bool mutatedBefore = false;
        if (_d.Chance(10))
        {
            _t.Add("zmiana między planem a wykonaniem:");
            Mutate(pairs);
            mutatedBefore = true;
        }
        var atExec = World.Take(_box);
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var extra = new Dictionary<string, int>(StringComparer.Ordinal);
        var lost = new Dictionary<string, int>(StringComparer.Ordinal);
        if (mutatedBefore) Delta(start, atExec, touched, new(), new());

        var replacedSteps = plan.Steps.Where(s => s.IsConflict && s.Choice == ConflictChoice.Replace && s.Refusal == null).ToList();
        // Nazwy zastępowanych liczone teraz (potem ktoś może podmienić folder na dowiązanie). Cel zwolniony
        // wcześniejszym krokiem (ktoś go przenosi) nie jest zastępowany.
        var replaced = replacedSteps.Where(s => !(isMove && plan.Steps.TakeWhile(x => x != s).Any(x => x.Refusal == null && World.Under(Key(s.Dest), Key(x.Source)))))
            .Select(s => Key(s.Dest)).ToList();
        // Operacja pisze w to, co sama przenosi albo kopiuje, albo ma w celu dowiązanie do folderu (drugą drogę do
        // tego samego): „nic nie ginie” musi być prawdą, ale układu w celu nie da się przewidzieć.
        var aliased = atExec.Tree(DirKey(_target)).Any(kv => kv.Value.Kind == 'l' && Directory.Exists(Abs(kv.Key)))
            || plan.Steps.Any(s => sources.Any(x => World.Under(Key(s.Dest), Key(x))))
            // „a/a” przenoszone o poziom wyżej scala się z własnym rodzicem: jego pusty podfolder „a” trafia na miejsce źródła.
            || sources.Any(x => Key(Path.Combine(_target, Path.GetFileName(x))) is var to && to != Key(x) && World.Under(Key(x), to));
        using var cts = new CancellationTokenSource();
        var hook = new Hook();
        bool cancelAsked = false, mutatedDuring = false;
        World? duringState = null;
        if (_d.Chance(20))
        {
            int at = _d.Next(4);
            int what = _d.Next(3); // 0 przerwanie, 1 cudza zmiana, 2 jedno i drugie
            hook.On = n =>
            {
                if (n != at) return;
                if (what != 0)
                {
                    _t.Add($"zmiana w trakcie (przy {n + 1}. elemencie):");
                    var pre = World.Take(_box);
                    Mutate(pairs);
                    var post = World.Take(_box);
                    Delta(pre, post, touched, extra, lost);
                    duringState = post;
                    mutatedDuring = true;
                }
                if (what != 1)
                {
                    _t.Add($"przerwanie przy {n + 1}. elemencie");
                    cancelAsked = true;
                    cts.Cancel();
                }
            };
        }
        else if (_d.Chance(3))
        {
            _t.Add("przerwanie przed startem");
            cancelAsked = true;
            cts.Cancel();
        }

        Fuzz.Guarded("Measure", () =>
        {
            try { Transfer.Measure(plan, default); }
            catch (OperationCanceledException) { }
        }, 8, _box.PokeFifos);
        var result = Fuzz.Guarded("Execute", () => Transfer.Execute(plan, hook, cts.Token), 10, _box.PokeFifos);
        _t.Add($"wynik: zrobione {result.Done}, pominięte {result.Skipped}{(result.Cancelled ? ", przerwane" : "")}, błędy: {string.Join(" | ", result.Errors)}");
        foreach (var c in result.Completed)
            _t.Add($"  ukończone {Show(c.Source)} -> {Show(c.Dest)}{(c.Overwrote ? " [zastąpiło]" : "")}{(c.SourceKept ? " [źródło zostało]" : "")} utworzone: {c.Created.Count}");
        var after = World.Take(_box);
        bool mutated = mutatedBefore || mutatedDuring;
        var targetKey = DirKey(_target);
        var sourceKeys = sources.Select(x => Key(x)).Distinct().ToList();
        // Folder i coś z jego wnętrza naraz (wyniki wyszukiwania): układ w celu zależy od kolejności - tylko „nic nie ginie”.
        bool nested = sourceKeys.Any(a => sourceKeys.Any(b => a != b && World.Under(a, b)));
        // Cel bez rozróżniania wielkości liter (szukaj.sh z E3K_AUDIT_CASEFOLD=1): nazwy w celu są inne niż w planie,
        // więc sprawdzane jest tylko to, że nic nie ginie i cudze zostaje.
        bool folding = Environment.GetEnvironmentVariable("E3K_AUDIT_CASEFOLD") == "1" && targetKey.StartsWith('B');
        bool clean = result.Errors.Count == 0 && !result.Cancelled && !mutated && !cancelAsked && !nested && !folding && !(OperatingSystem.IsWindows() && _links);

        var known = duringState == null ? new[] { start, atExec } : new[] { start, atExec, duringState };
        NoTemporaries(after, "wykonaj", known);

        if (folding) replaced = replaced.Select(k => atExec.Entries.Keys.FirstOrDefault(x => x == k) ?? atExec.Entries.Keys.FirstOrDefault(x => x.Equals(k, StringComparison.OrdinalIgnoreCase)) ?? k).ToList();
        // „Zastąp” zakończone zapisem obok (patrz CheckComplete): tamten plik został, więc nic nie zastąpiono.
        // Ten sam folder, bo jedno źródło bywa w dwóch krokach (zaznaczone i samo, i razem ze swoim folderem).
        foreach (var x in replacedSteps.Where(x => !result.Completed.Any(c => c.Dest == x.Dest)
            && result.Completed.Any(c => c.Source == x.Source && Path.GetDirectoryName(c.Dest) == Path.GetDirectoryName(x.Dest))))
            replaced.Remove(Key(x.Dest));
        CheckContents(atExec, after, replaced, duringState, touched, extra, lost);
        // Po cudzej podmianie folderu celu na dowiązanie zapis może pójść w stronę źródeł.
        if (mutated) writable = writable.Concat(sources.Select(x => DirKey(Path.GetDirectoryName(x)!))).ToList();
        CheckBystanders(atExec, after, writable, sourceKeys, isMove, replaced, touched);
        if (!mutated && !folding) CheckResult(plan, result, atExec, after, isMove, cancelAsked);
        bool sameFolder = !isMove && sources.All(x => DirKey(Path.GetDirectoryName(x)!) == targetKey);
        if (!mutated && !cancelAsked && !nested && !aliased && !(folding && isMove) && !(OperatingSystem.IsWindows() && _links)) CheckNoNeedlessErrors(result, atExec, sameFolder);
        // „Folder o tej nazwie” w celu bywa dowiązaniem z powrotem do źródeł - scalanie pisze wtedy w to, co samo
        // przenosi. Nic nie może zginąć (sprawdzone wyżej), ale układu w celu nie da się przewidzieć.
        if (clean && !aliased) CheckComplete(plan, result, atExec, after, targetKey, sources, isMove);

        if (result.Completed.Count == 0) return;
        UndoRedo(plan, result, atExec, after, isMove, clean, replaced, temporary);
    }

    static bool SameWorld(World a, World b, bool hardLinks = true) =>
        a.Entries.Count == b.Entries.Count && a.Entries.All(kv => b.Entries.TryGetValue(kv.Key, out var y) && World.SameEntry(kv.Value, y) && (!hardLinks || kv.Value.HardGroup == y.HardGroup));

    static List<string> WorldDiff(World expected, World now, bool dirModes = true)
    {
        var diffs = new List<string>();
        foreach (var k in expected.Entries.Keys.Union(now.Entries.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            expected.Entries.TryGetValue(k, out var a);
            now.Entries.TryGetValue(k, out var b);
            if (a == null) diffs.Add($"nadmiarowe: {b}");
            else if (b == null) diffs.Add($"brakuje: {a}");
            else if (!World.SameEntry(a, b, dirModes: dirModes)) diffs.Add($"inne: powinno {a} | jest {b}");
        }
        return diffs;
    }

    static void Delta(World pre, World post, HashSet<string> touched, Dictionary<string, int> extra, Dictionary<string, int> lost)
    {
        foreach (var k in pre.Entries.Keys.Union(post.Entries.Keys))
        {
            pre.Entries.TryGetValue(k, out var a);
            post.Entries.TryGetValue(k, out var b);
            if (a == null || b == null || !World.SameEntry(a, b)) touched.Add(k);
        }
        var x = pre.Contents();
        var y = post.Contents();
        foreach (var k in x.Keys.Union(y.Keys))
        {
            int diff = y.GetValueOrDefault(k) - x.GetValueOrDefault(k);
            if (diff > 0) extra[k] = extra.GetValueOrDefault(k) + diff;
            if (diff < 0) lost[k] = lost.GetValueOrDefault(k) - diff;
        }
    }

    /// <summary>(a) Każda treść sprzed operacji nadal gdzieś jest - ubyć może tylko tyle, ile wybrano „Zastąp”.</summary>
    void CheckContents(World before, World after, List<string> replaced, World? during, HashSet<string> touched, Dictionary<string, int> extra, Dictionary<string, int> lost)
    {
        var need = before.Contents();
        foreach (var (k, n) in extra) need[k] = need.GetValueOrDefault(k) + n;
        foreach (var (k, n) in lost) need[k] = need.GetValueOrDefault(k) - n;
        foreach (var dk in replaced)
        {
            if (before.Entries.TryGetValue(dk, out var e) && World.ContentKey(e) is { } k) need[k] = need.GetValueOrDefault(k) - 1;
            // Cel zmieniony przez kogoś w trakcie, zanim go zastąpiono: nowa treść też mogła pójść do zastąpienia.
            if (during != null && touched.Contains(dk) && during.Entries.TryGetValue(dk, out var d) && World.ContentKey(d) is { } k2 && (e == null || World.ContentKey(e) != k2))
                need[k2] = need.GetValueOrDefault(k2) - 1;
        }
        var have = after.Contents();
        foreach (var (k, n) in need)
            Fuzz.Check(have.GetValueOrDefault(k) >= n, "treść-zginęła",
                () => $"„{k}”: powinno być co najmniej {n}, jest {have.GetValueOrDefault(k)}\n  przed:{Dump(before)}\n  po:{Dump(after)}");
    }

    /// <summary>Wpisy, których operacja nie dotyczy, zostają nietknięte; nowe powstają tylko w folderze docelowym.</summary>
    void CheckBystanders(World before, World after, List<string> writable, List<string> sourceKeys, bool isMove, List<string> replaced, HashSet<string> touched)
    {
        var dests = replaced.ToHashSet(StringComparer.Ordinal);
        foreach (var (k, v) in before.Entries)
        {
            if (touched.Contains(k) || dests.Contains(k)) continue;
            if (isMove && sourceKeys.Any(s => World.Under(k, s))) continue;
            Fuzz.Check(after.Entries.TryGetValue(k, out var now) && World.SameEntry(v, now), "cudze-zmienione",
                () => $"wpis spoza operacji się zmienił: {v} -> {(after.Entries.TryGetValue(k, out var n) ? n.ToString() : "brak")}");
        }
        foreach (var k in after.Entries.Keys)
        {
            if (before.Entries.ContainsKey(k) || touched.Contains(k)) continue;
            Fuzz.Check(writable.Any(w => k.StartsWith(w + "/", StringComparison.Ordinal)), "nowe-poza-celem", $"nowy wpis poza folderem docelowym {Trace.Q(writable[^1])}: {after.Entries[k]}");
        }
    }

    /// <summary>Ukończone kroki planu (bez osobnego wpisu o usuniętych folderach źródłowych).</summary>
    static List<TransferDone> StepsDone(TransferResult r) => r.Completed.Where(c => c.RemovedFolders.Count == 0).ToList();

    /// <summary>(f) Liczby i lista błędów zgadzają się z dyskiem.</summary>
    void CheckResult(TransferPlan plan, TransferResult r, World before, World after, bool isMove, bool cancelAsked)
    {
        int skips = plan.Steps.Count(s => s.IsConflict && s.Choice == ConflictChoice.Skip && s.Refusal == null);
        Fuzz.Check(!r.Cancelled || cancelAsked, "wynik-przerwane", "wynik mówi „przerwane”, a nikt nie przerywał");
        var done = StepsDone(r);
        var written = done.Select(c => Key(c.Dest)).ToList();
        for (int i = 0; i < done.Count; i++)
        {
            var c = done[i];
            var at = Key(c.Dest);
            // Późniejszy krok mógł to zabrać dalej (scalanie przez dowiązanie do źródeł).
            if (!done.Skip(i + 1).Any(x => World.Under(at, Key(x.Source))))
                Fuzz.Check(Sys.LStat(c.Dest) != null, "wynik-cel", $"ukończony krok, a w celu nic nie ma: {Show(c.Dest)}");
            if (isMove && !c.SourceKept && !written.Any(w => World.Under(w, Key(c.Source)) || World.Under(Key(c.Source), w)))
                Fuzz.Check(Sys.LStat(c.Source) == null, "wynik-źródło", $"przeniesione (bez „źródło zostało”), a źródło jest: {Show(c.Source)}");
        }
        if (r.Cancelled || cancelAsked) return;
        int moved = done.Count(c => !c.SourceKept);
        Fuzz.Check(r.Skipped == skips, "wynik-pominięte", $"pominięte {r.Skipped}, a kroków z „Pomiń” jest {skips}");
        Fuzz.Check(isMove ? r.Done == moved : r.Done == done.Count, "wynik-liczba", $"zrobione {r.Done}, ukończonych kroków {done.Count}, w tym bez źródła {moved}");
        int failed = plan.Steps.Count - skips - r.Done;
        Fuzz.Check(failed >= 0, "wynik-liczba", $"zrobione {r.Done} + pominięte {skips} > kroków {plan.Steps.Count}");
        Fuzz.Check(r.Errors.Count >= failed, "wynik-błędy", $"nieudanych kroków {failed}, a błędów {r.Errors.Count}: {string.Join(" | ", r.Errors)}");
    }

    /// <summary>
    /// Bez zablokowanych praw i potoków operacja nie ma powodu zawieść - poza odmowami chroniącymi przed
    /// skasowaniem danych (ten sam plik inną drogą, dowiązanie do zastępowanego). Kopia w tym samym folderze udaje się zawsze.
    /// </summary>
    void CheckNoNeedlessErrors(TransferResult r, World before, bool sameFolder)
    {
        if (r.Errors.Count == 0) return;
        if (before.Entries.Values.Any(e => e.Kind == 'p' || e.Kind == 'd' && (e.Mode & 0x1C0) != 0x1C0 || e.Kind == 'f' && (e.Mode & 0x100) == 0)) return;
        string[] refusals = ["to to samo", "prowadzi do pliku", "też źródłem", "w kółko", "w celu jest dowiązanie"];
        foreach (var error in r.Errors)
            Fuzz.Check(!sameFolder && refusals.Any(error.Contains), "błąd-bez-powodu", $"nic nie blokuje, a jest błąd: {error}");
    }

    /// <summary>(b) Po operacji bez błędów w celu jest wszystko; po przeniesieniu w źródle zostaje tylko pominięte.</summary>
    void CheckComplete(TransferPlan plan, TransferResult r, World before, World after, string targetKey, List<string> sources, bool isMove)
    {
        var steps = plan.Steps.Where(s => !(s.IsConflict && s.Choice == ConflictChoice.Skip)).ToList();
        var done = StepsDone(r);
        Fuzz.Check(steps.Count == done.Count, "cel-niekompletny", $"bez błędów, a ukończonych kroków {done.Count} z {steps.Count}");
        var taken = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            var c = done[i];
            Fuzz.Check(c.Source == s.Source, "cel-niekompletny", "kolejność ukończonych kroków inna niż w planie");
            var from = Key(s.Source);
            var to = Key(c.Dest);
            // Cel będący twardym dowiązaniem do przeniesionego już źródła silnik zostawia i zapisuje obok (to ten sam
            // plik, co właśnie zapisany) - nic nie ginie.
            // (HardGroup = pierwsza ścieżka o tym samym i-węźle, u niej samej null.)
            bool linked = before.Entries.TryGetValue(Key(s.Dest), out var old)
                && sources.Any(x => before.Tree(Key(x)).Any(e => e.Key != old.Rel && (e.Value.HardGroup ?? e.Key) == (old.HardGroup ?? old.Rel)));
            bool overwrite = s.IsConflict && s.Choice == ConflictChoice.Replace && !(linked && c.Dest != s.Dest);
            if (overwrite) Fuzz.Check(c.Dest == s.Dest && c.Overwrote, "cel-niekompletny", $"„Zastąp” {Show(s.Dest)}, a zapisano {Show(c.Dest)}");
            // Przy przenoszeniu nazwa mogła się zwolnić: wcześniejszy krok zabrał to, co pod nią było.
            else Fuzz.Check((!before.Entries.ContainsKey(to) || isMove && done.Take(i).Any(p => World.Under(to, Key(p.Source)))) && taken.Add(to),
                "nadpisane-bez-zgody", $"bez „Zastąp” zapisano pod zajętą nazwą: {Show(c.Dest)}");
            var src = before.Tree(from).ToList();
            var dst = after.Tree(to).ToList();
            Fuzz.Check(src.Count == dst.Count, "cel-niekompletny",
                () => $"{Trace.Q(from)} -> {Trace.Q(to)}: elementów {src.Count} w źródle, {dst.Count} w celu\n    {Listing(src.Select(x => x.Value.ToString()))}\n  cel:\n    {Listing(dst.Select(x => x.Value.ToString()))}");
            foreach (var (k, v) in src)
            {
                var other = to + k[from.Length..];
                Fuzz.Check(after.Entries.TryGetValue(other, out var w) && World.SameEntry(v, w), "cel-niekompletny",
                    () => $"w celu inne niż w źródle: {v} | {(after.Entries.TryGetValue(other, out var x) ? x.ToString() : "brak " + other)}");
            }
        }
        // Każdy element zaznaczenia należy do jakiegoś kroku albo jest scalanym folderem, który w celu istnieje.
        var covered = plan.Steps.Select(s => Key(s.Source)).ToList();
        var skipped = plan.Steps.Where(s => s.IsConflict && s.Choice == ConflictChoice.Skip).Select(s => Key(s.Source)).ToList();
        foreach (var source in sources)
        {
            var root = Key(source);
            var parent = root[..root.LastIndexOf('/')];
            // Ten sam folder: przeniesienie nic nie robi.
            if (isMove && parent == targetKey) continue;
            foreach (var (k, v) in before.Tree(root))
            {
                if (covered.Any(x => World.Under(k, x))) continue;
                var expected = targetKey + k[parent.Length..];
                Fuzz.Check(v.Kind == 'd', "cel-niekompletny", $"element bez żadnego kroku planu: {v}");
                Fuzz.Check(Directory.Exists(Abs(expected)), "cel-niekompletny", $"scalany folder {Trace.Q(k)} nie ma odpowiednika {Trace.Q(expected)}");
            }
            // Scalanie przez dowiązanie może pisać do samego źródła (folder w celu to dowiązanie do folderu nadrzędnego).
            if (!isMove || done.Any(c => World.Under(Key(c.Dest), root))) continue;
            foreach (var (k, v) in after.Tree(root))
                Fuzz.Check(skipped.Any(x => World.Under(k, x) || World.Under(x, k)), "źródło-zostało", $"po przeniesieniu bez błędów w źródle został: {v}");
        }
    }

    // ------------------------------------------------------------------ Cofnij i Ponów

    void UndoRedo(TransferPlan plan, TransferResult result, World before, World after, bool isMove, bool clean, List<string> replaced, bool temporary)
    {
        var mounted = after;
        bool later = false;
        if (temporary)
        {
            // Jak w oknie: folder z wypakowanymi plikami znika zaraz po kopiowaniu.
            foreach (var s in plan.Steps)
            {
                _box.Guard(s.Source);
                try
                {
                    if (Sys.LStat(s.Source) is { Kind: 'd' }) Directory.Delete(s.Source, true);
                    else File.Delete(s.Source);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            mounted = World.Take(_box);
        }
        var touched = new HashSet<string>(StringComparer.Ordinal);
        if (_d.Chance(30))
        {
            _t.Add("zmiany po operacji:");
            var pairs = StepsDone(result).Select(c => (c.Source, c.Dest)).ToList();
            foreach (var _ in _d.Many(1, 3, 40)) Mutate(pairs);
            later = true;
        }
        var beforeUndo = World.Take(_box);
        if (later) Delta(mounted, beforeUndo, touched, new(), new());

        var undo = Fuzz.Guarded("Cofnij", () => Transfer.Undo(isMove, result.Completed), 10, _box.PokeFifos);
        _t.Add($"Cofnij: {undo.Done}, pominięte {undo.Skipped}, zostawione {undo.Kept}, błędy: {string.Join(" | ", undo.Errors)}");
        var undone = World.Take(_box);
        NoTemporaries(undone, "cofnij", before, beforeUndo);

        // Ani jedna treść nie może zniknąć przez Cofnij (usuwa tylko kopie, których oryginał ma tę samą treść).
        if (!temporary)
        {
            var had = beforeUndo.Contents();
            var has = undone.Contents();
            foreach (var k in had.Keys)
                Fuzz.Check(has.ContainsKey(k), "cofnij-treść", () => $"po Cofnij zniknęła treść „{k}”\n  przed Cofnij:{Dump(beforeUndo)}\n  po:{Dump(undone)}");
        }

        // Wpisy spoza operacji nietknięte.
        var destRoots = StepsDone(result).Select(c => Key(c.Dest)).ToList();
        var srcRoots = StepsDone(result).Select(c => Key(c.Source)).ToList();
        // Cel bez rozróżniania wielkości liter: „G.txt” w kroku to „g.txt” na dysku.
        bool folding = Environment.GetEnvironmentVariable("E3K_AUDIT_CASEFOLD") == "1";
        foreach (var (k, v) in beforeUndo.Entries)
        {
            if (destRoots.Any(x => World.Under(k, x) || folding && World.Under(k.ToUpperInvariant(), x.ToUpperInvariant()))) continue;
            if (isMove && srcRoots.Any(x => World.Under(k, x))) continue;
            Fuzz.Check(undone.Entries.TryGetValue(k, out var now) && World.SameEntry(v, now), "cofnij-cudze",
                () => $"Cofnij ruszyło wpis spoza operacji: {v} -> {(undone.Entries.TryGetValue(k, out var n) ? n.ToString() : "brak")}");
        }
        if (!isMove)
        {
            // Cofnięcie kopiowania tylko usuwa - niczego nie dodaje ani nie zmienia.
            foreach (var (k, v) in undone.Entries)
                Fuzz.Check(beforeUndo.Entries.TryGetValue(k, out var was) && World.SameEntry(was, v), "cofnij-cudze",
                    () => $"Cofnij kopiowania coś dodało albo zmieniło: {v}");
            // To, co zmieniono albo dodano po kopiowaniu, zostaje.
            foreach (var k in touched)
                if (beforeUndo.Entries.TryGetValue(k, out var v) && v.Kind == 'f')
                    Fuzz.Check(undone.Entries.ContainsKey(k), "cofnij-nowsze", $"Cofnij usunęło plik zmieniony po kopiowaniu: {v}");
        }

        if (clean && !later && !temporary)
        {
            // Stan sprzed operacji; zastąpionych plików nie da się przywrócić.
            var expected = new World();
            foreach (var (k, v) in before.Entries) expected.Entries[k] = v;
            foreach (var dk in replaced)
            {
                if (isMove) expected.Entries.Remove(dk);
                else if (after.Entries.TryGetValue(dk, out var now)) expected.Entries[dk] = now;
            }
            var diffs = WorldDiff(expected, undone);
            Fuzz.Check(diffs.Count == 0, "cofnij-stan", () => $"Cofnij nie przywróciło stanu:\n    {Listing(diffs)}\n  (błędy Cofnij: {string.Join(" | ", undo.Errors)})");
            Fuzz.Check(undo.Errors.Count == 0, "cofnij-błędy", "Cofnij przywróciło stan, ale zgłosiło błędy: " + string.Join(" | ", undo.Errors));
        }

        if (undo.Completed.Count == 0) return;
        if (_d.Chance(25))
        {
            _t.Add("zmiany po Cofnij:");
            Mutate(StepsDone(undo).Select(c => (c.Source, c.Dest)).ToList());
            later = true;
            undone = World.Take(_box);
        }
        var redo = Fuzz.Guarded("Ponów", () => Transfer.Redo(isMove, undo.Completed), 10, _box.PokeFifos);
        _t.Add($"Ponów: {redo.Done}, pominięte {redo.Skipped}, błędy: {string.Join(" | ", redo.Errors)}");
        var redone = World.Take(_box);
        NoTemporaries(redone, "ponów", before, beforeUndo, undone);
        var h = undone.Contents();
        var g = redone.Contents();
        foreach (var k in h.Keys)
            Fuzz.Check(g.ContainsKey(k), "ponów-treść", () => $"po Ponów zniknęła treść „{k}”\n  przed:{Dump(undone)}\n  po:{Dump(redone)}");

        if (!(clean && !later && !temporary)) return;
        var again = WorldDiff(after, redone);
        Fuzz.Check(again.Count == 0, "ponów-stan", () => $"Ponów nie daje tego, co operacja:\n    {Listing(again)}");
        Fuzz.Check(redo.Errors.Count == 0, "ponów-błędy", string.Join(" | ", redo.Errors));
        if (redo.Completed.Count == 0) return;
        var undo2 = Fuzz.Guarded("Cofnij 2", () => Transfer.Undo(isMove, redo.Completed), 10, _box.PokeFifos);
        var third = World.Take(_box);
        var d3 = WorldDiff(undone, third);
        Fuzz.Check(d3.Count == 0, "cofnij2-stan", () => $"drugie Cofnij nie daje tego, co pierwsze:\n    {Listing(d3)}\n  (błędy: {string.Join(" | ", undo2.Errors)})");
    }
}
