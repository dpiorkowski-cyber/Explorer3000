using System.Diagnostics;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Losowe drzewa po obu stronach, losowe zmiany i synchronizacje we wszystkich rodzajach; po każdym przebiegu
/// sprawdzane niezmienniki (przede wszystkim: żadna treść nie ginie) i wynik modelu. Długie szukanie:
/// <c>E3K_SYNC_FUZZ=2000 E3K_SYNC_FUZZ_SEED=1000 tools/test-core.sh SyncFuzz</c>. W Windows bez dowiązań, potoków
/// i odbierania praw (sprawdzane pod Wine).
/// </summary>
[Collection("SyncState")]
public sealed class SyncFuzzTests : SyncTestBase
{
    /// <summary>Stałe ziarna w zwykłym zestawie (razem ok. 2 s).</summary>
    const int FixedCases = 100;

    static bool Skip => OperatingSystem.IsLinux() && Environment.UserName == "root";

    static long Env(string name, long fallback) =>
        long.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    [Fact]
    public void Random_trees_and_runs_keep_the_invariants()
    {
        if (Skip) return;
        long count = Env("E3K_SYNC_FUZZ", FixedCases), first = Env("E3K_SYNC_FUZZ_SEED", 1);
        var runner = new SyncFuzzRunner(Root);
        var found = new Dictionary<string, string>();
        var seen = new Dictionary<string, int>();
        var watch = Stopwatch.StartNew();
        long done = 0;
        for (long seed = first; seed < first + count && found.Count < 6; seed++, done++)
        {
            var generated = SyncFuzzGenerator.Make((ulong)seed);
            if (runner.Run(generated) is not { } failure) continue;
            seen[failure.Id] = seen.GetValueOrDefault(failure.Id) + 1;
            if (found.ContainsKey(failure.Id)) continue;
            var (small, why) = runner.Shrink(generated, failure);
            found[failure.Id] = $"=== [{failure.Id}] ziarno {seed}\n{SyncFuzzRunner.Describe(small)}{why.Message}\n";
        }
        var summary = $"Przypadki: {done} (ziarna {first}..{first + done - 1}), synchronizacji: {runner.Syncs}, czas {watch.Elapsed.TotalSeconds:0.0} s; "
            + string.Join(", ", runner.Modes.OrderBy(m => m.Key).Select(m => $"{m.Key} {m.Value}"))
            + $"; przerwanych {runner.Cancelled}, z błędem kosza {runner.TrashFailed}, ze zmianami po analizie {runner.Changed}, z folderem lub plikiem nie do odczytu {runner.Locked}, z odłączeniem w trakcie {runner.Unplugged}";
        var log = Environment.GetEnvironmentVariable("E3K_SYNC_FUZZ_LOG");
        if (Environment.GetEnvironmentVariable("E3K_AUDIT_OUT") is { Length: > 0 } dir) log ??= Path.Combine(dir, $"SyncFuzz-{first}.stats");
        if (log is { Length: > 0 } && Path.GetDirectoryName(Path.GetFullPath(log)) is { } folder) Directory.CreateDirectory(folder);
        if (log is { Length: > 0 })
            File.AppendAllText(log, summary + "; porażki: " + string.Join(", ", seen.Select(s => $"{s.Key} {s.Value}")) + "\n");
        Assert.True(found.Count == 0, summary + "\n" + string.Join(", ", seen.Select(s => $"{s.Key}: {s.Value}")) + "\n" + string.Join("\n", found.Values));
    }
}

sealed class SyncFuzzFailure(string id, string message) : Exception($"[{id}] {message}")
{
    public string Id { get; } = id;
}

static class SyncFuzzGenerator
{
    static readonly string[] Names = ["a", "b", "c", "x.txt", "y.log"];
    // Windows: bez nazw różniących się wielkością liter (tam to ten sam plik) i takich, których nie da się zapisać.
    static readonly string[] Rare = OperatingSystem.IsWindows() ? ["ą", " a", "b c", "ż", "zażółć.txt", "x.y.txt", "a b", "-n", "a%41#"]
        : ["A", " a", "a ", "ż", "zażółć.txt", "X.TXT", "a b", "-n", "a%41#"];
    static readonly string[] Long = [new string('d', 251) + ".txt", OperatingSystem.IsWindows() ? new string('e', 250) : string.Concat(Enumerable.Repeat("ż", 127))];
    static readonly string[] Excludes = [@"*\y.log", "*.log", @"\b\", @"*\c\", "b", @"*\x.txt"];
    static readonly string[] Includes = ["*.txt", @"\a\", @"*\b\", "c"];

    public static FzCase Make(ulong seed)
    {
        var rng = new Random(unchecked((int)(seed * 2654435761UL)));
        bool Chance(int percent) => rng.Next(100) < percent;

        var config = new FzConfig(
            Pairs: Chance(15) ? 2 : 1,
            Versioning: rng.Next(100) switch { < 60 => 0, < 85 => 1, _ => 2 },
            KeepDays: rng.Next(0, 4),
            Gfs: Chance(20),
            Excludes: Chance(55) ? [] : Enumerable.Range(0, rng.Next(1, 3)).Select(_ => Excludes[rng.Next(Excludes.Length)]).Distinct().ToArray(),
            Includes: Chance(80) ? [] : Enumerable.Range(0, rng.Next(1, 3)).Select(_ => Includes[rng.Next(Includes.Length)]).Distinct().ToArray(),
            HourShift: Chance(10),
            MaxDelete: Chance(80) ? 0 : 20,
            RootViaLink: Chance(5),
            MaxMB: Chance(15) ? 1 : 0);

        FzSide Side() => Chance(50) ? FzSide.L : FzSide.R;
        int Pair() => rng.Next(config.Pairs);
        string Name() => Chance(85) ? Names[rng.Next(Names.Length)] : Rare[rng.Next(Rare.Length)];
        string At()
        {
            int depth = rng.Next(100) switch { < 45 => 1, < 80 => 2, _ => 3 };
            var parts = Enumerable.Range(0, depth).Select(_ => Name()).ToArray();
            // Bardzo długie nazwy nie mieszczą się w folderze wersji z datą (znane ograniczenie) - tylko bez wersji.
            if (config.Versioning == 0 && Chance(4)) parts[^1] = Long[rng.Next(Long.Length)];
            return string.Join('/', parts);
        }
        int Content() => config.MaxMB > 0 && config.Versioning > 0 && Chance(25) ? SyncFuzzWorld.Big + rng.Next(3) : rng.Next(7);
        FzOp Change() => rng.Next(100) switch
        {
            < 30 => new FzFile(Pair(), Side(), At(), Content(), rng.Next(SyncFuzzWorld.Times.Length)),
            < 39 => new FzDir(Pair(), Side(), At()),
            < 56 => new FzDelete(Pair(), Side(), At()),
            < 62 => new FzRename(Pair(), Side(), At(), At()),
            < 84 => new FzCopy(Pair(), Side(), At()),
            < 89 => new FzLink(Pair(), Side(), At(), rng.Next(6)),
            < 91 => new FzFifo(Pair(), Side(), At()),
            < 95 => new FzHard(Pair(), Side(), At(), Side(), At()),
            < 96 => new FzClear(Pair(), Side()),
            _ => new FzFile(Pair(), Side(), At(), rng.Next(7), rng.Next(SyncFuzzWorld.Times.Length)),
        };

        var ops = new List<FzOp>();
        for (int i = rng.Next(3, 14); i > 0; i--) ops.Add(Change());
        if (Chance(50))
            for (int pair = 0; pair < config.Pairs; pair++)
                foreach (var name in Names)
                    if (Chance(70)) ops.Add(new FzCopy(pair, FzSide.L, name));

        var mode = (SyncMode)rng.Next(4);
        for (int block = rng.Next(2, 5); block > 0; block--)
        {
            var between = Chance(20) ? Enumerable.Range(0, rng.Next(1, 4)).Select(_ => Change()).ToArray() : [];
            int cancel = Chance(12) ? rng.Next(1, 9) * (Chance(30) ? -1 : 1) : 0;
            int trashFail = config.Versioning == 0 && Chance(12) ? rng.Next(1, 100) : 0;
            var unreadable = Chance(10)
                ? Enumerable.Range(0, rng.Next(1, 3)).Select(_ => (Pair(), Side(), Chance(70) ? Name() : Name() + "/" + Name())).ToArray()
                : [];
            var over = (Chance(30) ? SyncOverride.EmptySide : SyncOverride.None) | (Chance(20) ? SyncOverride.DeleteThreshold : SyncOverride.None);
            (int, FzSide, int)? unplug = Chance(6) ? (Pair(), Side(), rng.Next(1, 8)) : null;
            ops.Add(new FzSync(Chance(85) ? mode : (SyncMode)rng.Next(4), between, cancel, trashFail, unreadable, over,
                LockLate: unreadable.Length > 0 && Chance(30), Unplug: unplug));
            for (int i = rng.Next(0, 6); i > 0; i--) ops.Add(Change());
        }
        ops.Add(new FzSync(mode, [], 0, 0, [], SyncOverride.None));
        var made = new FzCase(seed, config, ops);
        return OperatingSystem.IsWindows() ? ForWindows(made) : made;
    }

    /// <summary>Bez dowiązań (Wine gubi je przy zmianie nazwy), potoków i odbierania praw.</summary>
    static FzCase ForWindows(FzCase c) => c with
    {
        Config = c.Config with { RootViaLink = false },
        Ops = c.Ops.Where(o => o is not (FzLink or FzFifo)).Select(o => o is FzSync s
            ? s with { Between = s.Between.Where(b => b is not (FzLink or FzFifo)).ToArray(), Unreadable = [], LockLate = false } : o).ToList(),
    };
}

/// <summary>Wykonuje przypadek na dysku, sprawdza niezmienniki i zmniejsza przypadek z błędem.</summary>
sealed class SyncFuzzRunner(string root)
{
    int _case;
    public int Syncs, Cancelled, TrashFailed, Changed, Locked, Unplugged;
    public readonly Dictionary<SyncMode, int> Modes = new();

    // ------------------------------------------------------------------ przypadek

    public SyncFuzzFailure? Run(FzCase c)
    {
        try
        {
            var states = Execute(c);
            // Po przerwaniu (i błędzie kosza) i ponownym uruchomieniu wynik ma być taki jak bez nich.
            var syncs = c.Ops.OfType<FzSync>().ToList();
            static bool Broken(FzSync s) => s.Cancel != 0 || s.TrashFail != 0 || s.Unplug != null;
            // Bez limitów (liczą się od tego, co akurat jest) i bez odbierania praw: ponowny przebieg trafiłby na nie także
            // w folderach, które utworzył dopiero przerwany.
            if (syncs.Any(Broken) && c.Config is { MaxDelete: 0, MaxMB: 0 } && syncs.All(s => !Broken(s) || s.Between.Count == 0 && s.Unreadable.Count == 0))
            {
                var calm = c with { Ops = c.Ops.Select(o => o is FzSync s ? s with { Cancel = 0, TrashFail = 0, Unplug = null } : o).ToList() };
                var expected = Execute(calm);
                for (int i = 0; i < states.Count; i++)
                {
                    if (states[i] != expected[i])
                        return new SyncFuzzFailure("równoważność", $"po synchronizacji nr {i + 1} wynik z przerwaniem różni się od wyniku bez niego.\nz przerwaniem:\n{states[i]}\nbez:\n{expected[i]}");
                }
            }
            return null;
        }
        catch (SyncFuzzFailure f) { return f; }
        catch (Exception ex) { return new SyncFuzzFailure("wyjątek " + ex.GetType().Name, ex.ToString()); }
    }

    public (FzCase Case, SyncFuzzFailure Failure) Shrink(FzCase c, SyncFuzzFailure failure)
    {
        bool Try(FzCase candidate)
        {
            if (Run(candidate) is not { } f || f.Id != failure.Id) return false;
            c = candidate;
            failure = f;
            return true;
        }
        var watch = Stopwatch.StartNew();
        for (bool progress = true; progress && watch.Elapsed.TotalSeconds < 40;)
        {
            progress = false;
            var cfg = c.Config;
            foreach (var smaller in new[]
            {
                cfg with { Versioning = 0 }, cfg with { Excludes = [] }, cfg with { Includes = [] }, cfg with { Pairs = 1 },
                cfg with { HourShift = false }, cfg with { MaxDelete = 0 }, cfg with { RootViaLink = false }, cfg with { Gfs = false },
                cfg with { MaxMB = 0 },
            })
                if (!Equals(smaller, c.Config) && Try(c with { Config = smaller })) progress = true;

            for (int i = c.Ops.Count - 1; i >= 0; i--)
            {
                if (i >= c.Ops.Count) continue;
                if (Try(c with { Ops = c.Ops.Where((_, n) => n != i).ToList() })) progress = true;
            }
            for (int i = 0; i < c.Ops.Count; i++)
            {
                if (c.Ops[i] is not FzSync s) continue;
                FzCase With(FzSync changed) => c with { Ops = c.Ops.Select((o, n) => n == i ? changed : o).ToList() };
                if (s.Cancel != 0 && Try(With(s with { Cancel = 0 }))) { progress = true; continue; }
                if (s.Unplug != null && Try(With(s with { Unplug = null }))) { progress = true; continue; }
                if (s.LockLate && Try(With(s with { LockLate = false }))) { progress = true; continue; }
                if (s.TrashFail != 0 && Try(With(s with { TrashFail = 0 }))) { progress = true; continue; }
                if (s.Unreadable.Count > 0 && Try(With(s with { Unreadable = [] }))) { progress = true; continue; }
                if (s.Override != SyncOverride.None && Try(With(s with { Override = SyncOverride.None }))) { progress = true; continue; }
                for (int k = 0; k < s.Between.Count; k++)
                    if (Try(With(s with { Between = s.Between.Where((_, n) => n != k).ToList() }))) { progress = true; break; }
            }
        }
        return (c, failure);
    }

    public static string Describe(FzCase c)
    {
        var sb = new StringBuilder();
        var cfg = c.Config;
        sb.AppendLine($"  par {cfg.Pairs}, wersje {cfg.Versioning} (dni {cfg.KeepDays}, gfs {cfg.Gfs}, MB {cfg.MaxMB}), wyklucz [{string.Join(" ; ", cfg.Excludes)}], uwzględnij [{string.Join(" ; ", cfg.Includes)}], godzina {cfg.HourShift}, limit {cfg.MaxDelete}, korzeń przez dowiązanie {cfg.RootViaLink}");
        string Short(object op) => System.Text.RegularExpressions.Regex.Replace(op.ToString()!, @"d{20,}|ż{20,}", m => m.Value[0] + "…×" + m.Length);
        foreach (var op in c.Ops)
        {
            if (op is FzSync s)
            {
                sb.AppendLine($"  SYNC {s.Mode}, przerwij {s.Cancel}, kosz {s.TrashFail}, pomiń {s.Override}, nieczytelne [{string.Join(", ", s.Unreadable.Select(u => $"{u.Side}{u.Pair}:{u.Path}"))}]{(s.LockLate ? " (po analizie)" : "")}, odłącz {s.Unplug}");
                foreach (var b in s.Between) sb.AppendLine("      po analizie: " + Short(b));
            }
            else sb.AppendLine("  " + Short(op));
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ wykonanie

    sealed class State
    {
        public required SyncFuzzWorld World;
        public required FzConfig Config;
        public required string JobId;
        public required Dictionary<string, SyncFuzzNode>[] Base;
    }

    List<string> Execute(FzCase c)
    {
        var dir = Path.Combine(root, "p" + _case++);
        var state = new State
        {
            World = new SyncFuzzWorld(dir, c.Config),
            Config = c.Config,
            JobId = $"los{_case}",
            Base = Enumerable.Range(0, c.Config.Pairs).Select(_ => new Dictionary<string, SyncFuzzNode>(StringComparer.Ordinal)).ToArray(),
        };
        var states = new List<string>();
        try
        {
            foreach (var op in c.Ops)
            {
                if (op is not FzSync s)
                {
                    state.World.Apply(op);
                    continue;
                }
                Sync(state, s);
                // Po zakłóconym przebiegu zwykły: nic nie może wrócić ani zniknąć drugi raz.
                if (s.Between.Count > 0 || s.Cancel != 0 || s.TrashFail != 0 || s.LockLate || s.Unplug != null)
                    Sync(state, s with { Between = [], Cancel = 0, TrashFail = 0, LockLate = false, Unplug = null });
                states.Add(Visible(state.World));
            }
            return states;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static Dictionary<string, SyncFuzzNode>[][] SnapshotPairs(SyncFuzzWorld w) =>
        Enumerable.Range(0, w.Config.Pairs)
            .Select(i => new[] { SyncFuzzWorld.Snapshot(w.Left[i]), SyncFuzzWorld.Snapshot(w.Right[i]) }).ToArray();

    static string Visible(SyncFuzzWorld w)
    {
        var sb = new StringBuilder();
        var pairs = SnapshotPairs(w);
        for (int i = 0; i < pairs.Length; i++)
            for (int s = 0; s < 2; s++)
                foreach (var rel in SyncFuzzPaths.Ordered(pairs[i][s].Keys).Where(k => !SyncFuzzPaths.IsService(k)))
                    sb.AppendLine($"  {(s == 0 ? 'L' : 'R')}{i}:{rel} {Show(pairs[i][s][rel], w)}");
        return sb.ToString();
    }

    static string Show(SyncFuzzNode? n, SyncFuzzWorld? w = null) => n == null ? "(nic)" : n.Kind switch
    {
        'f' => $"plik {n.Data.TrimEnd('.')} {new DateTime(n.Ticks, DateTimeKind.Utc):MM-dd HH:mm:ss}",
        'l' => "dowiązanie " + (w == null ? n.Data : n.Data.Replace(w.Root, "*")),
        'd' => "folder",
        _ => "potok",
    };

    static SyncJob Job(State state, SyncMode mode)
    {
        var w = state.World;
        var cfg = state.Config;
        var job = new SyncJob
        {
            Id = state.JobId,
            Name = "losowe",
            Mode = mode,
            Excludes = cfg.Excludes.ToList(),
            Includes = cfg.Includes.ToList(),
            Versioning = cfg.Versioning > 0,
            VersioningFolder = cfg.Versioning == 2 ? w.Versions : null,
            VersionKeepDays = cfg.KeepDays,
            VersionGfs = cfg.Gfs,
            VersionMaxMB = cfg.MaxMB,
            IgnoreHourShift = cfg.HourShift,
            MaxDeletePercent = cfg.MaxDelete,
        };
        for (int i = 0; i < cfg.Pairs; i++) job.Pairs.Add(new SyncPair { Left = w.Left[i], Right = w.Right[i] });
        return job;
    }

    static List<string> Lock(SyncFuzzWorld w, FzSync s)
    {
        var locked = new List<string>();
        foreach (var u in s.Unreadable.OrderByDescending(u => u.Path.Count(ch => ch == '/')))
        {
            try
            {
                if (SyncFuzzWorld.Real(w.Side(u.Pair, u.Side), u.Path) is not { } p || new FileInfo(p).LinkTarget != null) continue;
                if (locked.Contains(p) || UnixNative.Stat(p, follow: false, out var st) && st.IsSpecial) continue;
                File.SetUnixFileMode(p, UnixFileMode.None);
                locked.Add(p);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return locked;
    }

    static void Unlock(SyncFuzzWorld w, List<string> locked)
    {
        for (int i = locked.Count - 1; i >= 0; i--)
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try { File.SetUnixFileMode(locked[i], Directory.Exists(locked[i]) ? mode | UnixFileMode.UserExecute : mode); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (locked.Count > 0) RestoreMoved(w.Root);
    }

    /// <summary>Coś bez praw, co synchronizacja przeniosła (kosz, wersje), też musi dać się potem przeczytać.</summary>
    static void RestoreMoved(string folder)
    {
        foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList())
        {
            if (item.LinkTarget != null) continue;
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            if (item is DirectoryInfo) mode |= UnixFileMode.UserExecute;
            if (item.UnixFileMode == UnixFileMode.None) File.SetUnixFileMode(item.FullName, mode);
            if (item is DirectoryInfo) RestoreMoved(item.FullName);
        }
    }

    static IEnumerable<(FzSide, string)> LockedIn(SyncFuzzWorld w, int pair, List<string> locked)
    {
        foreach (var side in new[] { FzSide.L, FzSide.R })
            foreach (var p in locked.Where(p => p.StartsWith(w.Side(pair, side) + "/", StringComparison.Ordinal)))
                yield return (side, p[(w.Side(pair, side).Length + 1)..]);
    }

    void Sync(State state, FzSync s)
    {
        var w = state.World;
        var cfg = state.Config;
        var job = Job(state, s.Mode);
        var filter = new SyncFuzzFilter(cfg.Excludes, cfg.Includes);
        bool clean = s.Between.Count == 0 && s.Cancel == 0 && s.TrashFail == 0 && !s.LockLate && s.Unplug == null;
        Syncs++;
        Modes[s.Mode] = Modes.GetValueOrDefault(s.Mode) + 1;
        if (s.Cancel != 0) Cancelled++;
        if (s.TrashFail != 0) TrashFailed++;
        if (s.Between.Count > 0) Changed++;
        bool unplugged = false;

        var before = SnapshotPairs(w);
        var locked = s.LockLate ? [] : Lock(w, s);
        if (locked.Count > 0) Locked++;
        // Plik bez praw to błąd kopiowania - wynik modelu nie obowiązuje, niezmienniki tak.
        if (locked.Any(File.Exists)) clean = false;
        Dictionary<string, SyncFuzzNode>[][] atExec, after;
        Dictionary<string, SyncFuzzNode> outside;
        SyncPlan plan;
        SyncResult result;
        List<(FzSide, string)>[] unreadable;
        try
        {
            unreadable = Enumerable.Range(0, cfg.Pairs).Select(i => LockedIn(w, i, locked).ToList()).ToArray();
            plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: s.Override & SyncOverride.EmptySide));
            if (s.Override.HasFlag(SyncOverride.DeleteThreshold)) plan.ReleaseDeleteLimit();
            Unlock(w, locked);
            foreach (var op in s.Between) w.Apply(op);
            atExec = SnapshotPairs(w);
            outside = SyncFuzzWorld.Snapshot(w.Outside);
            locked = Lock(w, s);
            using var cancel = new CancellationTokenSource();
            var trash = new SyncFuzzTrash(w.Trash, s.TrashFail, s.Cancel < 0 ? -s.Cancel : 0, cancel);
            string? gone = null;
            var progress = new SyncFuzzProgress((s.Cancel > 0 ? s.Cancel : 0, cancel.Cancel), (s.Unplug?.At ?? 0, () =>
            {
                // Tylko strona, na której coś było: pusta już przy analizie niczym nie różni się od nowej, a to, co
                // by na niej „zostało” po odłączeniu, test musiałby wyrzucić razem z zapamiętanym stanem.
                var (pair, side, _) = s.Unplug!.Value;
                var pp = plan.Pairs[pair % plan.Pairs.Count];
                if (side == FzSide.L ? !pp.LeftHadItems : !pp.RightHadItems) return;
                gone = w.Side(pair, side);
                if (!SyncFuzzNative.Rename(gone, gone + ".odłączony"))
                {
                    gone = null; // Windows: akurat otwarty plik nie pozwala ruszyć folderu
                    return;
                }
                Directory.CreateDirectory(gone);
            }));
            string[] written = [];
            try { result = SyncEngine.Execute(plan, trash, progress, cancel.Token); }
            finally
            {
                if (gone != null)
                {
                    unplugged = true;
                    Unplugged++;
                    written = Directory.GetFileSystemEntries(gone);
                    Directory.Delete(gone, true);
                    SyncFuzzNative.Rename(gone + ".odłączony", gone);
                }
            }
            if (written.Length > 0) throw new SyncFuzzFailure("po odłączeniu", $"{s.Mode}: w pustym folderze po odłączonym dysku powstało: {string.Join(", ", written)}");
        }
        finally { Unlock(w, locked); }
        after = SnapshotPairs(w);

        var log = () => $"\nraport: {result.Summary()}\n  " + string.Join("\n  ", result.Log.Select(e => $"{e.Action} {e.Path.Replace(w.Root, "*")} {e.Error}")
            .Concat(plan.All.Where(a => a.Kind == SyncActionKind.Conflict).Select(a => $"konflikt {a.Relative}: {a.Note}")));
        SyncFuzzFailure Fail(string id, string message) => new(id, $"{s.Mode}: {message}{log()}");

        // ------------------------------------------ niezmienniki niezależne od rodzaju

        var need = new Dictionary<string, string>();
        foreach (var (pair, i) in atExec.Select((p, i) => (p, i)))
            for (int side = 0; side < 2; side++)
                foreach (var (rel, n) in pair[side].Where(kv => kv.Value.Kind == 'f' && !SyncFuzzPaths.IsService(kv.Key)))
                    need[n.Data] = $"{(side == 0 ? 'L' : 'R')}{i}:{rel}";
        foreach (var snapshot in after.SelectMany(p => p).Append(SyncFuzzWorld.Snapshot(w.Versions)).Append(SyncFuzzWorld.Snapshot(w.Trash)))
            foreach (var n in snapshot.Values.Where(n => n.Kind == 'f'))
                need.Remove(n.Data);
        if (need.Count > 0)
            throw Fail("zginęła treść", string.Join(", ", need.Select(x => $"{x.Value} ({x.Key.TrimEnd('.')})")));

        var outsideNow = SyncFuzzWorld.Snapshot(w.Outside);
        if (outside.Count != outsideNow.Count || outside.Any(kv => outsideNow.GetValueOrDefault(kv.Key) != kv.Value))
            throw Fail("poza parą", "zmieniło się coś poza folderami pary: " + string.Join(", ", outsideNow.Keys.Except(outside.Keys).Concat(outside.Keys.Except(outsideNow.Keys))));

        for (int i = 0; i < cfg.Pairs; i++)
        {
            var pp = plan.Pairs[i];
            var sides = new SyncFuzzSides(before[i][0], before[i][1], filter, unreadable[i]);
            var exec = new SyncFuzzSides(atExec[i][0], atExec[i][1], filter, unreadable[i]);
            var (A, Z) = (atExec[i], after[i]);
            var baseState = s.Mode == SyncMode.TwoWay ? state.Base[i] : new(StringComparer.Ordinal);
            var expected = new SyncFuzzExpected(sides, s.Mode, baseState, cfg.HourShift);

            var temps = Z.SelectMany((z, side) => z.Keys.Where(k => k.EndsWith(SyncEngine.TempSuffix, StringComparison.Ordinal) && !A[side].ContainsKey(k))).ToList();
            if (temps.Count > 0 && !unplugged) throw Fail("plik tymczasowy", string.Join(", ", temps));

            // Pomijane, dowiązania, potoki i nieodczytane - nietknięte.
            foreach (var rel in A[0].Keys.Union(A[1].Keys).Union(Z[0].Keys).Union(Z[1].Keys).Where(k => !SyncFuzzPaths.IsService(k)))
            {
                bool blocked = SyncFuzzPaths.IsAtOrUnder(sides.Blocked, rel);
                for (int side = 0; side < 2; side++)
                {
                    var was = A[side].GetValueOrDefault(rel);
                    var now = Z[side].GetValueOrDefault(rel);
                    if (was == now) continue;
                    if (blocked || exec.View[side].Hidden.Contains(rel) || was is { Kind: 'l' or 'p' })
                        throw Fail("nietykalne", $"{(side == 0 ? 'L' : 'R')}{i}:{rel} było {Show(was)}, jest {Show(now)}");
                }
            }

            // Wstrzymana przy wykonaniu: strona zniknęła albo opustoszała od analizy - w tej parze nic się nie dzieje.
            if (pp.Fatal == null && Held(w, result, i))
            {
                if (Changes(A, Z) is { Length: > 0 } held) throw Fail("zmiana mimo blokady", "para wstrzymana przy wykonaniu\n" + held);
                if (s.Between.Count == 0 && s.Unplug == null) throw Fail("blokada", "para wstrzymana przy wykonaniu bez żadnej zmiany od analizy");
                continue;
            }

            if (pp.Fatal != null)
            {
                if (Changes(A, Z) is { Length: > 0 } diff) throw Fail("zmiana mimo blokady", pp.Fatal + "\n" + diff);
                var (l, r) = (sides.View[0].Items.Count, sides.View[1].Items.Count);
                bool justified = pp.Block switch
                {
                    SyncBlock.DeleteThreshold => cfg.MaxDelete > 0,
                    SyncBlock.EmptySide => s.Mode == SyncMode.Mirror ? l == 0 && r > 0 : s.Mode == SyncMode.TwoWay && baseState.Count > 0 && l == 0 != (r == 0),
                    _ => false,
                };
                if (!justified) throw Fail("blokada", $"para wstrzymana bez powodu ({pp.Block}, lewa {l}, prawa {r}, zapamiętanych {baseState.Count}): {pp.Fatal}");
                continue;
            }

            // Czego dany rodzaj nigdy nie robi.
            if (s.Mode is SyncMode.Mirror or SyncMode.Update)
            {
                var left = Z[0].Keys.Union(A[0].Keys).Where(k => !SyncFuzzPaths.IsService(k) && A[0].GetValueOrDefault(k) != Z[0].GetValueOrDefault(k)).ToList();
                if (left.Count > 0) throw Fail("lewa zmieniona", string.Join(", ", left));
            }
            if (s.Mode is SyncMode.Update or SyncMode.Merge)
            {
                for (int side = 0; side < 2; side++)
                    foreach (var (rel, n) in A[side])
                        if (!SyncFuzzPaths.IsService(rel) && !rel.EndsWith(SyncEngine.TempSuffix, StringComparison.Ordinal) && Z[side].GetValueOrDefault(rel)?.Kind != n.Kind)
                            throw Fail("usunięte", $"rodzaj {s.Mode} nie usuwa, a zniknęło {(side == 0 ? 'L' : 'R')}{i}:{rel}");
            }

            // Zwykły przebieg: wynik jak w modelu i bez nieoczekiwanych błędów.
            if (clean)
            {
                for (int side = 0; side < 2; side++)
                {
                    var diffs = Z[side].Keys.Union(expected.Full[side].Keys)
                        .Where(k => !SyncFuzzPaths.IsService(k) && !k.EndsWith(SyncEngine.TempSuffix, StringComparison.Ordinal))
                        .Where(k => Z[side].GetValueOrDefault(k) != expected.Full[side].GetValueOrDefault(k))
                        .Select(k => $"{(side == 0 ? 'L' : 'R')}{i}:{k} jest {Show(Z[side].GetValueOrDefault(k))}, powinno być {Show(expected.Full[side].GetValueOrDefault(k))}")
                        .ToList();
                    if (diffs.Count > 0) throw Fail("model", string.Join("\n", diffs));
                }
            }
        }

        if (clean)
        {
            var expectedErrors = plan.Pairs.SelectMany(p => p.ScanErrors.Concat(p.Fatal is { } fatal ? [fatal] : [])).ToList();
            var unexpected = result.Errors.Where(e => !expectedErrors.Any(e.Contains)).ToList();
            if (unexpected.Count > 0) throw Fail("błędy", string.Join("\n", unexpected));
        }

        // Stan obustronnej w modelu.
        if (s.Mode == SyncMode.TwoWay)
        {
            for (int i = 0; i < cfg.Pairs; i++)
            {
                if (plan.Pairs[i].Fatal != null || Held(w, result, i)) continue;
                var sides = new SyncFuzzSides(before[i][0], before[i][1], filter, unreadable[i]);
                var now = new SyncFuzzSides(after[i][0], after[i][1], filter, unreadable[i]);
                var conflicts = new SyncFuzzExpected(sides, s.Mode, state.Base[i], cfg.HourShift).Conflicts;
                // Przerwany, zanim cokolwiek zrobił w tej parze (np. w poprzedniej): zostaje poprzedni stan.
                if (result.Cancelled && Changes(atExec[i], after[i]).Length == 0) continue;
                var exec = new SyncFuzzSides(atExec[i][0], atExec[i][1], filter, unreadable[i]);
                state.Base[i] = SyncFuzzExpected.NextBase(state.Base[i], sides, exec, now, conflicts, cfg.HourShift);
            }
        }
        else if (plan.Pairs.Any(p => p.Fatal == null))
        {
            foreach (var b in state.Base) b.Clear();
        }

        // Drugi przebieg od razu po udanym pierwszym nie ma nic do zrobienia.
        if (clean && result.Errors.Count == plan.Pairs.Sum(p => p.ScanErrors.Count) && !result.Cancelled && plan.Pairs.All(p => p.Fatal == null))
        {
            var again = Lock(w, s);
            SyncPlan second;
            try { second = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)); }
            finally { Unlock(w, again); }
            foreach (var pp in second.Pairs)
            {
                if (s.Mode == SyncMode.TwoWay && pp.Fatal != null)
                    throw Fail("drugi przebieg", "po udanym przebiegu para jest wstrzymana: " + pp.Fatal);
                var changes = pp.Actions.Concat(pp.Held).Where(a => a.Kind != SyncActionKind.Conflict).Select(a => $"{a.Kind} {a.Relative}").ToList();
                if (changes.Count > 0) throw Fail("drugi przebieg", "po udanym przebiegu jest znowu co robić: " + string.Join(", ", changes));
            }
        }
    }

    static bool Held(SyncFuzzWorld w, SyncResult result, int pair) =>
        result.SafetyMessages.Any(m => m.Contains("opustoszał od czasu analizy") && (m.Contains(w.Left[pair] + " ") || m.Contains(w.Right[pair] + " ")));

    static string Changes(Dictionary<string, SyncFuzzNode>[] before, Dictionary<string, SyncFuzzNode>[] after) =>
        string.Join(", ", Enumerable.Range(0, 2).SelectMany(side => before[side].Keys.Union(after[side].Keys)
            .Where(k => before[side].GetValueOrDefault(k) != after[side].GetValueOrDefault(k))
            .Select(k => (side == 0 ? "L:" : "R:") + k)));
}
