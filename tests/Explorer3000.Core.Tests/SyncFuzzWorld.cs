using System.Runtime.InteropServices;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

// Losowe testy synchronizacji: świat na dysku, zmiany i migawki.

static class SyncFuzzNative
{
    [DllImport("libc", SetLastError = true)] static extern int mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
    [DllImport("libc", SetLastError = true)] static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);
    [DllImport("libc", SetLastError = true)] static extern int rename([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    public static bool MkFifo(string path) => mkfifo(path, 0x1A4) == 0;

    public static bool Link(string from, string to)
    {
        if (!OperatingSystem.IsWindows()) return link(from, to) == 0;
        Sys.HardLink(from, to);
        return true;
    }

    public static bool Rename(string from, string to)
    {
        if (!OperatingSystem.IsWindows()) return rename(from, to) == 0;
        try
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Element drzewa: rodzaj f (plik: treść i czas), d, l (dowiązanie: cel) albo p (potok).</summary>
sealed record SyncFuzzNode(char Kind, string Data = "", long Ticks = 0, bool ToFolder = false)
{
    // Czy dowiązanie prowadzi teraz do folderu, nie jest jego zmianą (cel może się zmienić obok).
    public bool Equals(SyncFuzzNode? o) => o != null && Kind == o.Kind && Data == o.Data && Ticks == o.Ticks;
    public override int GetHashCode() => HashCode.Combine(Kind, Data, Ticks);
}

enum FzSide { L, R }

abstract record FzOp;
sealed record FzFile(int Pair, FzSide Side, string Path, int Content, int Time) : FzOp;
sealed record FzDir(int Pair, FzSide Side, string Path) : FzOp;
sealed record FzDelete(int Pair, FzSide Side, string Path) : FzOp;
sealed record FzRename(int Pair, FzSide Side, string From, string To) : FzOp;
/// <summary>Przeniesienie tego samego (treść i czas) na drugą stronę - jak przywrócenie albo ręczna kopia.</summary>
sealed record FzCopy(int Pair, FzSide From, string Path) : FzOp;
sealed record FzLink(int Pair, FzSide Side, string Path, int Target) : FzOp;
sealed record FzFifo(int Pair, FzSide Side, string Path) : FzOp;
sealed record FzHard(int Pair, FzSide Side, string Path, FzSide OtherSide, string Other) : FzOp;
/// <summary>Wyczyszczenie strony (odłączony dysk źródłowy).</summary>
sealed record FzClear(int Pair, FzSide Side) : FzOp;

/// <param name="Cancel">&gt;0: przerwanie przy k-tym elemencie postępu; &lt;0: w koszu przy k-tym elemencie.</param>
/// <param name="TrashFail">&gt;0: kosz odmawia części ścieżek (sól).</param>
/// <param name="Unreadable">Foldery i pliki bez praw na czas przebiegu.</param>
/// <param name="LockLate">Prawa odebrane dopiero po analizie.</param>
/// <param name="Unplug">Przy k-tym elemencie postępu folder strony znika (w jego miejscu pusty, jak punkt montowania).</param>
sealed record FzSync(SyncMode Mode, IReadOnlyList<FzOp> Between, int Cancel, int TrashFail,
    IReadOnlyList<(int Pair, FzSide Side, string Path)> Unreadable, SyncOverride Override,
    bool LockLate = false, (int Pair, FzSide Side, int At)? Unplug = null) : FzOp;

/// <param name="Versioning">0 - kosz, 1 - folder wersji w parze, 2 - wskazany folder.</param>
sealed record FzConfig(int Pairs, int Versioning, int KeepDays, bool Gfs, IReadOnlyList<string> Excludes,
    IReadOnlyList<string> Includes, bool HourShift, int MaxDelete, bool RootViaLink, int MaxMB = 0);

sealed record FzCase(ulong Seed, FzConfig Config, IReadOnlyList<FzOp> Ops);

/// <summary>Foldery jednego przypadku: pary, „poza parą” (cele dowiązań), folder wersji i kosz testowy.</summary>
sealed class SyncFuzzWorld
{
    public static readonly DateTime[] Times =
    [
        new(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc), new(2024, 3, 1, 12, 0, 1, DateTimeKind.Utc),
        new(2024, 3, 1, 12, 0, 4, DateTimeKind.Utc), new(2024, 3, 1, 12, 0, 20, DateTimeKind.Utc),
        new(2024, 3, 1, 13, 0, 0, DateTimeKind.Utc), new(2024, 3, 3, 12, 0, 0, DateTimeKind.Utc),
    ];

    /// <summary>Treść i rozmiar zależą od numeru: ten sam rozmiar i czas to ten sam plik (tak porównuje silnik).</summary>
    public static string Content(int id) => "#" + id + new string('.', id < Big ? id * 3 : 500_000 + id);
    /// <summary>Od tego numeru pliki po pół megabajta (limit rozmiaru folderu wersji).</summary>
    public const int Big = 100;

    public readonly string Root;
    public readonly FzConfig Config;
    public readonly string[] Left, Right;
    public string Outside => Path.Combine(Root, "poza");
    public string Versions => Path.Combine(Root, "wersje");
    public string Trash => Path.Combine(Root, "kosz-testowy");

    public SyncFuzzWorld(string root, FzConfig config)
    {
        Root = root;
        Config = config;
        Left = new string[config.Pairs];
        Right = new string[config.Pairs];
        for (int i = 0; i < config.Pairs; i++)
        {
            foreach (var side in new[] { FzSide.L, FzSide.R })
            {
                var dir = Path.Combine(root, side + "" + i);
                if (config.RootViaLink && side == FzSide.R)
                {
                    Directory.CreateDirectory(dir + "-prawdziwy");
                    Directory.CreateSymbolicLink(dir, dir + "-prawdziwy");
                }
                else Directory.CreateDirectory(dir);
                (side == FzSide.L ? Left : Right)[i] = dir;
            }
        }
        Directory.CreateDirectory(Path.Combine(Outside, "od"));
        File.WriteAllText(Path.Combine(Outside, "o.txt"), "poza");
        File.WriteAllText(Path.Combine(Outside, "od", "o2.txt"), "poza2");
        Directory.CreateDirectory(Versions);
        Directory.CreateDirectory(Trash);
    }

    public string Side(int pair, FzSide side) => (side == FzSide.L ? Left : Right)[pair % Config.Pairs];

    // ------------------------------------------------------------------ migawka

    /// <summary>Wszystko pod folderem (ścieżki z „/”), bez wchodzenia w dowiązania. Folder bez praw odczytu - wyjątek.</summary>
    public static Dictionary<string, SyncFuzzNode> Snapshot(string root)
    {
        var result = new Dictionary<string, SyncFuzzNode>(StringComparer.Ordinal);
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        var stack = new Stack<(string Dir, string Rel)>();
        stack.Push((root, ""));
        while (stack.Count > 0)
        {
            var (dir, prefix) = stack.Pop();
            foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
            {
                var rel = prefix + item.Name;
                if (item.LinkTarget is { } target) result[rel] = new SyncFuzzNode('l', target, ToFolder: item is DirectoryInfo);
                else if (item is DirectoryInfo)
                {
                    result[rel] = new SyncFuzzNode('d');
                    stack.Push((item.FullName, rel + "/"));
                }
                else if (UnixNative.Stat(item.FullName, follow: false, out var st) && st.IsSpecial) result[rel] = new SyncFuzzNode('p');
                else result[rel] = new SyncFuzzNode('f', File.ReadAllText(item.FullName), item.LastWriteTimeUtc.Ticks);
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ zmiany użytkownika

    static FileSystemInfo? Item(string path)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget != null) return file;
        if (Directory.Exists(path)) return new DirectoryInfo(path);
        return file.Exists ? file : null;
    }

    static void Remove(string path)
    {
        switch (Item(path))
        {
            case DirectoryInfo d: d.Delete(true); break;
            case FileInfo f: f.Delete(); break;
        }
    }

    /// <summary>Foldery nadrzędne jako prawdziwe foldery (to, co przeszkadza, znika) - zmiany nigdy nie idą przez dowiązanie.</summary>
    string Prepare(string root, string rel)
    {
        var parts = rel.Split('/');
        var dir = root;
        foreach (var part in parts[..^1])
        {
            dir = Path.Combine(dir, part);
            if (Item(dir) is FileInfo f) f.Delete();
            Directory.CreateDirectory(dir);
        }
        return Path.Combine(dir, parts[^1]);
    }

    /// <summary>Element bez przechodzenia przez dowiązania po drodze (null - nie ma go).</summary>
    public static string? Real(string root, string rel)
    {
        var path = root;
        var parts = rel.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            path = Path.Combine(path, parts[i]);
            var item = Item(path);
            if (item == null || i < parts.Length - 1 && item is not DirectoryInfo) return null;
        }
        return path;
    }

    static void Write(string path, string content, DateTime time)
    {
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, time);
    }

    /// <summary>Zmiana, której nie da się wykonać (nie ma czego, folder bez praw), jest pomijana.</summary>
    public void Apply(FzOp op)
    {
        try { ApplyUnsafe(op); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void ApplyUnsafe(FzOp op)
    {
        switch (op)
        {
            case FzFile f:
            {
                var p = Prepare(Side(f.Pair, f.Side), f.Path);
                Remove(p); // nowy plik zamiast dopisywania: twarde dowiązanie obok zostaje z dawną treścią
                Write(p, Content(f.Content), Times[f.Time]);
                break;
            }
            case FzDir d:
            {
                var p = Prepare(Side(d.Pair, d.Side), d.Path);
                if (Item(p) is FileInfo) Remove(p);
                Directory.CreateDirectory(p);
                break;
            }
            case FzDelete x:
                if (Real(Side(x.Pair, x.Side), x.Path) is { } gone) Remove(gone);
                break;
            case FzRename r:
            {
                if (r.To == r.From || r.To.StartsWith(r.From + "/", StringComparison.Ordinal) || r.From.StartsWith(r.To + "/", StringComparison.Ordinal)) break;
                if (Real(Side(r.Pair, r.Side), r.From) is not { } from) break;
                var to = Prepare(Side(r.Pair, r.Side), r.To);
                Remove(to);
                SyncFuzzNative.Rename(from, to);
                break;
            }
            case FzCopy c:
            {
                if (Real(Side(c.Pair, c.From), c.Path) is not { } from) break;
                var to = Prepare(Side(c.Pair, c.From == FzSide.L ? FzSide.R : FzSide.L), c.Path);
                CopyNode(from, to);
                break;
            }
            case FzLink l:
            {
                var p = Prepare(Side(l.Pair, l.Side), l.Path);
                Remove(p);
                File.CreateSymbolicLink(p, l.Target switch
                {
                    0 => Path.Combine(Outside, "o.txt"),
                    1 => Path.Combine(Outside, "od"),
                    2 => Path.Combine(Outside, "nie-ma"),
                    3 => "a",
                    4 => ".",
                    _ => Side(l.Pair, l.Side == FzSide.L ? FzSide.R : FzSide.L),
                });
                break;
            }
            case FzFifo q:
            {
                var p = Prepare(Side(q.Pair, q.Side), q.Path);
                Remove(p);
                SyncFuzzNative.MkFifo(p);
                break;
            }
            case FzHard h:
            {
                if (Real(Side(h.Pair, h.OtherSide), h.Other) is not { } other || Item(other) is not FileInfo { LinkTarget: null }) break;
                if (UnixNative.Stat(other, follow: false, out var st) && st.IsSpecial) break;
                var p = Prepare(Side(h.Pair, h.Side), h.Path);
                if (p == other) break;
                Remove(p);
                SyncFuzzNative.Link(other, p);
                break;
            }
            case FzClear c:
                foreach (var e in new DirectoryInfo(Side(c.Pair, c.Side)).EnumerateFileSystemInfos().ToList())
                    Remove(e.FullName);
                break;
        }
    }

    void CopyNode(string from, string to)
    {
        var item = Item(from)!;
        if (item.LinkTarget is { } target)
        {
            Remove(to);
            File.CreateSymbolicLink(to, target);
        }
        else if (item is DirectoryInfo d)
        {
            if (Item(to) is FileInfo) Remove(to);
            Directory.CreateDirectory(to);
            foreach (var child in d.EnumerateFileSystemInfos().ToList()) CopyNode(child.FullName, Path.Combine(to, child.Name));
        }
        else if (UnixNative.Stat(from, follow: false, out var st) && st.IsSpecial)
        {
            Remove(to);
            SyncFuzzNative.MkFifo(to);
        }
        else
        {
            var content = File.ReadAllText(from);
            var time = File.GetLastWriteTimeUtc(from);
            Remove(to);
            Write(to, content, time);
        }
    }
}

/// <summary>Kosz testowy: przenosi do swojego folderu (nic nie ginie), części ścieżek może odmówić.</summary>
sealed class SyncFuzzTrash(string folder, int fail, int cancelAt, CancellationTokenSource cancel) : ISyncTrash
{
    int _n;
    int _items;

    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        var errors = new Dictionary<string, string>();
        foreach (var path in paths)
        {
            if (++_items == cancelAt) cancel.Cancel();
            if (fail > 0 && Refused(path, fail))
            {
                errors[path] = "kosz testowy odmawia";
                continue;
            }
            var slot = Path.Combine(folder, $"{Environment.TickCount64}-{Guid.NewGuid():N}-{_n++}");
            Directory.CreateDirectory(slot);
            if (!SyncFuzzNative.Rename(path, Path.Combine(slot, Path.GetFileName(path))))
                errors[path] = "kosz testowy: nie ma czego przenieść";
        }
        return errors;
    }

    static bool Refused(string path, int salt)
    {
        uint h = 2166136261 ^ (uint)salt;
        foreach (var c in Path.GetFileName(path)) h = (h ^ c) * 16777619;
        return (h >> 7) % 3 == 0;
    }
}

/// <summary>Działa przy k-tym kolejnym elemencie (liczone zmiany „co i dokąd”, więc powtarzalnie).</summary>
sealed class SyncFuzzProgress(params (int At, Action Do)[] actions) : IProgress<SyncProgress>
{
    int _n;
    (string, string) _last;

    public void Report(SyncProgress value)
    {
        if ((value.Current, value.Target) == _last) return;
        _last = (value.Current, value.Target);
        _n++;
        foreach (var (at, act) in actions)
            if (at == _n) act();
    }
}
