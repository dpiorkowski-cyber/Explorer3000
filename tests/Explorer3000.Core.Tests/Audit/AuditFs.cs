using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Wywołania systemu, których .NET nie daje wprost: lstat z i-węzłem, FIFO, twarde dowiązanie. W Windows prawa to tylko
/// atrybut „tylko do odczytu” pliku, a potoków nie ma (te testy działają też pod Wine).
/// </summary>
public static class Sys
{
    [DllImport("libc", SetLastError = true)] static extern int mkfifo(byte[] path, uint mode);
    [DllImport("libc", SetLastError = true)] static extern int link(byte[] oldPath, byte[] newPath);
    [DllImport("libc", SetLastError = true)] static extern int statx(int dirfd, byte[] path, int flags, uint mask, byte[] buf);
    [DllImport("libc", SetLastError = true)] static extern int chmod(byte[] path, uint mode);
    [DllImport("libc", SetLastError = true)] static extern int open(byte[] path, int flags);
    [DllImport("libc", SetLastError = true)] static extern int close(int fd);
    [DllImport("libc")] static extern uint geteuid();

    static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateHardLinkW(string newName, string existing, IntPtr zero);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, [Out] uint[] info);

    static bool Win => OperatingSystem.IsWindows();

    public static bool IsRoot => !Win && geteuid() == 0;

    public static void MkFifo(string path)
    {
        if (mkfifo(Z(path), 0x1A4) != 0) throw new IOException($"mkfifo {path}: errno {Marshal.GetLastPInvokeError()}");
    }

    public static void HardLink(string existing, string newName)
    {
        if (Win)
        {
            // Usunięcie jednej nazwy pliku tylko do odczytu zdejmuje atrybut wspólny dla wszystkich - tego nie sprawdzamy.
            if (LStat(existing) is { Mode: 0x124 }) throw new IOException("twarde dowiązanie do pliku tylko do odczytu");
            if (!CreateHardLinkW(newName, existing, IntPtr.Zero)) throw new IOException($"link {existing} -> {newName}: {Marshal.GetLastPInvokeError()}");
            return;
        }
        if (link(Z(existing), Z(newName)) != 0) throw new IOException($"link {existing} -> {newName}: errno {Marshal.GetLastPInvokeError()}");
    }

    public static void Chmod(string path, int mode)
    {
        if (Win)
        {
            if (LStat(path) is not { Kind: 'f' }) return;
            var a = File.GetAttributes(path);
            File.SetAttributes(path, (mode & 0x80) == 0 ? a | FileAttributes.ReadOnly : a & ~FileAttributes.ReadOnly);
            return;
        }
        if (chmod(Z(path), (uint)mode) != 0) throw new IOException($"chmod {path}: errno {Marshal.GetLastPInvokeError()}");
    }

    /// <summary>Odblokowuje czytelnika czekającego na FIFO: otwarcie do zapisu bez czekania i zamknięcie = koniec pliku.</summary>
    public static void PokeFifo(string path)
    {
        const int O_WRONLY = 1, O_NONBLOCK = 0x800;
        int fd = open(Z(path), O_WRONLY | O_NONBLOCK);
        if (fd >= 0) close(fd);
    }

    public readonly record struct Stat(char Kind, int Mode, long Size, ulong Ino, ulong Dev, uint Nlink, long MtimeSec, uint MtimeNsec)
    {
        /// <summary>Czas modyfikacji w tikach .NET (100 ns, UTC).</summary>
        public long MtimeTicks => DateTime.UnixEpoch.Ticks + MtimeSec * TimeSpan.TicksPerSecond + MtimeNsec / 100;
    }

    /// <summary>lstat (bez podążania za dowiązaniem); null gdy nie istnieje. Kind: f plik, d folder, l dowiązanie, p FIFO, o inne.</summary>
    public static Stat? LStat(string path)
    {
        if (Win) return WinStat(path);
        const int AT_FDCWD = -100, AT_SYMLINK_NOFOLLOW = 0x100;
        var buf = new byte[256];
        if (statx(AT_FDCWD, Z(path), AT_SYMLINK_NOFOLLOW, 0x7ff, buf) != 0) return null;
        uint nlink = BitConverter.ToUInt32(buf, 16);
        ushort mode = BitConverter.ToUInt16(buf, 28);
        ulong ino = BitConverter.ToUInt64(buf, 32);
        long size = (long)BitConverter.ToUInt64(buf, 40);
        long msec = BitConverter.ToInt64(buf, 112);
        uint mnsec = BitConverter.ToUInt32(buf, 120);
        ulong dev = ((ulong)BitConverter.ToUInt32(buf, 136) << 32) | BitConverter.ToUInt32(buf, 140);
        char kind = (mode & 0xF000) switch { 0x8000 => 'f', 0x4000 => 'd', 0xA000 => 'l', 0x1000 => 'p', _ => 'o' };
        return new Stat(kind, mode & 0xFFF, size, ino, dev, nlink, msec, mnsec);
    }

    static Stat? WinStat(string path)
    {
        const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        // Ścieżki dłuższe niż 260 znaków tylko z przedrostkiem.
        using var h = CreateFileW(@"\\?\" + Path.GetFullPath(path), 0x80, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        var i = new uint[13]; // BY_HANDLE_FILE_INFORMATION
        if (h.IsInvalid || !GetFileInformationByHandle(h, i)) return null;
        var attr = (FileAttributes)i[0];
        long ticks = DateTime.FromFileTimeUtc((long)i[6] << 32 | i[5]).Ticks - DateTime.UnixEpoch.Ticks;
        long sec = Math.DivRem(ticks, TimeSpan.TicksPerSecond, out var rest);
        if (rest < 0) { sec--; rest += TimeSpan.TicksPerSecond; }
        char kind = attr.HasFlag(FileAttributes.ReparsePoint) ? 'l' : attr.HasFlag(FileAttributes.Directory) ? 'd' : 'f';
        int mode = kind == 'f' && attr.HasFlag(FileAttributes.ReadOnly) ? 0x124 : kind == 'f' ? 0x1A4 : 0x1ED;
        return new Stat(kind, mode, (long)i[8] << 32 | i[9], (ulong)i[11] << 32 | i[12], i[7], i[10], sec, (uint)(rest * 100));
    }
}

/// <summary>
/// Piaskownica testu niszczącego: świeży folder tymczasowy (i opcjonalnie drugi na innym systemie plików).
/// Wszystko, co test przekazuje badanemu kodowi, przechodzi przez <see cref="Guard"/>; dowiązania powstają tylko
/// przez <see cref="Symlink"/>, który pilnuje, żeby cel nie wychodził poza piaskownicę (także po przeniesieniu
/// dowiązania w inne miejsce piaskownicy: pole gry leży dwa poziomy pod korzeniem, a cel względny ma najwyżej
/// dwa „..”).
/// </summary>
public sealed class Sandbox : IDisposable
{
    const string Marker = "e3k-audyt-";
    static int _counter;

    readonly string _guardA;
    readonly string? _guardB;

    /// <summary>Pole gry na systemie plików folderu tymczasowego.</summary>
    public string A { get; }

    /// <summary>Pole gry na innym systemie plików (null, gdy takiego nie znaleziono albo nie proszono).</summary>
    public string? B { get; }

    public Sandbox(bool secondFs = false)
    {
        var tag = $"{Marker}{Environment.ProcessId}-{Interlocked.Increment(ref _counter)}-{Guid.NewGuid():N}"[..40];
        _guardA = Path.Combine(Path.GetTempPath(), tag);
        A = Path.Combine(_guardA, "p", "q");
        Directory.CreateDirectory(A);
        if (secondFs)
        {
            foreach (var cand in OtherFsCandidates())
            {
                try
                {
                    var g = Path.Combine(cand, tag);
                    Directory.CreateDirectory(Path.Combine(g, "p", "q"));
                    if (DifferentFs(_guardA, g))
                    {
                        _guardB = g;
                        B = Path.Combine(g, "p", "q");
                        break;
                    }
                    Directory.Delete(g, true);
                }
                catch { }
            }
        }
    }

    static IEnumerable<string> OtherFsCandidates()
    {
        if (Environment.GetEnvironmentVariable("E3K_AUDIT_FS2") is { Length: > 0 } env) yield return env;
        if (OperatingSystem.IsWindows()) { yield return @"Z:\dev\shm"; yield break; } // Wine
        yield return Path.Combine(AppContext.BaseDirectory, "audyt-fs2"); // katalog bin (pomijany przez git)
        yield return "/dev/shm";
        yield return "/var/tmp";
    }

    static bool DifferentFs(string a, string b) => Sys.LStat(a) is { } x && Sys.LStat(b) is { } y && x.Dev != y.Dev;

    /// <summary>Ścieżka leży w piaskownicy? Inaczej wyjątek - wołać przed każdą operacją badanego kodu.</summary>
    public string Guard(string path)
    {
        var full = Path.GetFullPath(path);
        if (Inside(full, _guardA) || _guardB != null && Inside(full, _guardB)) return path;
        throw new InvalidOperationException($"AUDYT: ścieżka poza piaskownicą: {path}");
    }

    public void Guard(IEnumerable<string> paths)
    {
        foreach (var p in paths) Guard(p);
    }

    static bool Inside(string full, string guard) =>
        guard.Contains(Marker) && full.StartsWith(guard + Path.DirectorySeparatorChar, StringComparison.Ordinal) && full.Length > guard.Length + 1;

    /// <summary>Dowiązanie symboliczne z kontrolą celu (bezwzględny: w piaskownicy; względny: najwyżej dwa „..”).</summary>
    public void Symlink(string linkPath, string target)
    {
        Guard(linkPath);
        if (Path.IsPathRooted(target)) Guard(target);
        else if (target.Split('/').Count(p => p == "..") > 2) throw new InvalidOperationException($"AUDYT: cel dowiązania wychodzi za wysoko: {target}");
        // Windows rozróżnia dowiązania do folderów i do plików.
        if (OperatingSystem.IsWindows() && Directory.Exists(Path.GetFullPath(target, Path.GetDirectoryName(linkPath)!))) Directory.CreateSymbolicLink(linkPath, target);
        else File.CreateSymbolicLink(linkPath, target);
    }

    /// <summary>Odblokowuje wszystkie FIFO w piaskownicy (gdy badany kod zawisł na odczycie).</summary>
    public void PokeFifos()
    {
        foreach (var g in new[] { _guardA, _guardB })
        {
            if (g == null) continue;
            foreach (var (path, st) in Walk(g))
                if (st.Kind == 'p') Sys.PokeFifo(path);
        }
    }

    /// <summary>Wszystkie elementy pod <paramref name="root"/> (bez podążania za dowiązaniami), z naprawą praw folderów.</summary>
    internal static IEnumerable<(string Path, Sys.Stat Stat)> Walk(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] names;
            try { names = Directory.GetFileSystemEntries(dir); }
            catch
            {
                try { Sys.Chmod(dir, 0x1C0); names = Directory.GetFileSystemEntries(dir); }
                catch { continue; }
            }
            foreach (var p in names)
            {
                if (Sys.LStat(p) is not { } st) continue;
                yield return (p, st);
                if (st.Kind == 'd') stack.Push(p);
            }
        }
    }

    public void Dispose()
    {
        foreach (var g in new[] { _guardA, _guardB })
        {
            if (g == null || !g.Contains(Marker)) continue;
            try
            {
                // Foldery bez praw nie dałyby się usunąć: najpierw prawa właściciela (dowiązań nie ruszamy).
                foreach (var (path, st) in Walk(g).ToList())
                    if (st.Kind == 'd' && (st.Mode & 0x1C0) != 0x1C0) Sys.Chmod(path, 0x1C0);
                Directory.Delete(g, true);
            }
            catch { }
        }
    }
}

/// <summary>Generator nazw plików: zwykłe (rzut 0) i złośliwe.</summary>
public static class Names
{
    /// <summary>Proste nazwy; celowo mało, żeby się powtarzały między źródłem a celem (konflikty).</summary>
    public static readonly string[] Simple = ["a", "b", "c", "e.txt", "g.txt", "d"];

    static readonly string Nfc = "za\u017c\u00f3\u0142\u0107.txt";               // zażółć (złożone)
    static readonly string Nfd = "zaz\u0307o\u0301\u0142c\u0301.txt";            // to samo rozłożone (ł nie ma rozkładu)

    /// <summary>Nazwy złośliwe: każda poprawna na Linuksie (bez „/” i znaku zerowego, najwyżej 255 bajtów).</summary>
    public static readonly string[] Nasty =
    [
        " a", "a ", " ", "  b.txt ", "a\nb", "\n", "a\tb", "\r",
        "100%", "%41", "%2F", "%", "a#b", "#", "~", "~a", "a~", "b~1",
        "a\"b", "a'b", "'", "\"", "`a`", "$a", "$(a)", "a;b", "a&b", "a|b", "a>b", "a<b",
        "-", "-a", "-rf", "--", "--help", ".a", "..a", "...", ".e.txt", "a.", "a..",
        "A", "B", "E.TXT", "e.TXT", "E.txt", "G.txt",
        Nfc, Nfd, "\u00e9", "e\u0301", "\u017c", "\ud83d\ude00.txt", "a\u202eb", "\u00a0", "a\u200bb",
        "a.zip", "b.tar.gz", "c.7z", "d.tar", "e.zip.txt", "a.ZIP",
        "a (2)", "a (3)", "e (2).txt", "e (3).txt", "a (2) (2)", "b (2)",
        "a.e3k-part", "e.txt.e3k-part", ".e3k-part",
        "*", "?", "[a]", "{a,b}", "a\\b", "\\", "a:b", ":", "a=b", "a,b", "a b", "a  b", "!", "@", "^",
        "CON", "nul", "desktop.ini", ".directory", ".hidden", "Thumbs.db",
        new string('x', 255), new string('y', 250), new string('z', 246), new string('w', 247),
        string.Concat(Enumerable.Repeat("\u017c", 127)) + "x",
        new string('v', 251) + ".txt", new string('u', 242) + ".txt",
    ];

    /// <summary>
    /// To, co z listy złośliwych da się zapisać w Windows. Nazwy różniące się wielkością liter są tam tą samą nazwą,
    /// a model je rozróżnia - zostaje jedna z nich. Bez długiej nazwy z polskich liter: Windows liczy znaki, a dysk pod
    /// Wine bajty.
    /// </summary>
    static readonly string[] NastyWindows = Nasty
        .Where(n => n.IndexOfAny("<>:\"/\\|?*".ToCharArray()) < 0 && !n.Any(char.IsControl) && !n.EndsWith(' ') && !n.EndsWith('.') && n is not ("CON" or "nul"))
        .Where(n => n.Length < 100 || Encoding.UTF8.GetByteCount(n) == n.Length)
        .Where(n => !Simple.Contains(n, StringComparer.OrdinalIgnoreCase)).DistinctBy(n => n.ToUpperInvariant()).ToArray();

    public static string Next(Dice d, int nastyPercent = 35) =>
        d.Chance(nastyPercent) ? d.Pick(OperatingSystem.IsWindows() ? NastyWindows : Nasty) : d.Pick(Simple);
}

/// <summary>Co wolno generatorowi drzew.</summary>
public sealed class TreeOptions
{
    public int MaxEntries = 7;
    public int MaxDepth = 3;
    public int NastyPercent = 35;
    public bool Symlinks = true;
    public bool HardLinks = true;
    public bool Fifos = true;
    /// <summary>Pliki tylko do odczytu i bez praw, foldery tylko do odczytu.</summary>
    public bool Permissions = true;
    /// <summary>Pliki większe niż bufor kopiowania (1 MB) - wolniejsze, do prób przerywania w środku pliku.</summary>
    public bool BigFiles = false;
    /// <summary>Nazwy, których generator ma nie używać (np. foldery służbowe badanego silnika).</summary>
    public Func<string, bool>? ForbidName;
}

/// <summary>Losowe drzewo plików tworzone od razu na dysku; każdy element trafia do śladu.</summary>
public sealed class TreeGen(Dice d, Sandbox box, Trace trace, TreeOptions o)
{
    int _n;
    readonly List<string> _files = new();
    readonly bool _root = Sys.IsRoot;

    /// <summary>Treść jest inna dla każdego pliku (licznik), więc pomylenie plików widać po skrócie.</summary>
    public byte[] Content(int sizeClass)
    {
        var tag = Encoding.ASCII.GetBytes($"#{++_n}#");
        int size = sizeClass switch { 0 => tag.Length, 1 => 0, 2 => 1, 3 => 65536, 4 => 65537, 5 => 4096, _ => (1 << 20) + 7 * _n };
        if (size <= tag.Length) return tag[..size];
        var b = new byte[size];
        for (int i = 0; i < size; i++) b[i] = tag[i % tag.Length];
        return b;
    }

    static readonly DateTime[] Times =
    [
        new(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc), new(2024, 3, 1, 12, 0, 1, DateTimeKind.Utc),
        new(2024, 3, 1, 12, 0, 3, DateTimeKind.Utc), new(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        new(2024, 10, 27, 0, 30, 0, DateTimeKind.Utc), new(2024, 10, 27, 1, 30, 0, DateTimeKind.Utc), // zmiana czasu w PL
        new(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc), new(1970, 1, 1, 0, 0, 1, DateTimeKind.Utc),
        new(2099, 12, 31, 23, 59, 59, DateTimeKind.Utc), new DateTime(2024, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddTicks(1234567),
    ];

    public DateTime Time() => Times[d.Next(Times.Length)];

    /// <summary>Wypełnia <paramref name="dir"/> losową zawartością.</summary>
    public void Fill(string dir, int depth = 0)
    {
        box.Guard(dir);
        foreach (var _ in d.Many(depth == 0 ? 1 : 0, o.MaxEntries, 75))
        {
            var name = Names.Next(d, o.NastyPercent);
            if (o.ForbidName?.Invoke(name) == true) continue;
            var path = Path.Combine(dir, name);
            if (Sys.LStat(path) != null) continue; // nazwa zajęta
            if (Encoding.UTF8.GetByteCount(path) > 3900) continue;
            // Rodzaj: 0 plik, 1 folder, dalej rzadsze.
            int kind = d.Next(100);
            try
            {
                if (kind < 45) MakeFile(path);
                else if (kind < 75)
                {
                    Directory.CreateDirectory(path);
                    trace.Add($"folder {Rel(path)}");
                    if (depth + 1 < o.MaxDepth) Fill(path, depth + 1);
                    if (o.Permissions && !_root && d.Chance(5))
                    {
                        Sys.Chmod(path, 0x16D); // 0555
                        trace.Add($"  prawa 555 {Rel(path)}");
                    }
                }
                else if (kind < 88 && o.Symlinks) MakeSymlink(dir, path);
                else if (kind < 94 && o.HardLinks && _files.Count > 0)
                {
                    var existing = d.Pick(_files);
                    if (Sys.LStat(existing) is { Kind: 'f' } && SameFs(existing, dir))
                    {
                        Sys.HardLink(existing, path);
                        trace.Add($"twarde dowiązanie {Rel(path)} = {Rel(existing)}");
                    }
                }
                else if (kind < 97 && o.Fifos && !OperatingSystem.IsWindows())
                {
                    Sys.MkFifo(path);
                    trace.Add($"FIFO {Rel(path)}");
                }
                else MakeFile(path);
            }
            catch (IOException) { } // np. za długa ścieżka - pomijamy element
            catch (UnauthorizedAccessException) { }
        }
    }

    static bool SameFs(string a, string b) => Sys.LStat(a) is { } x && Sys.LStat(b) is { } y && x.Dev == y.Dev;

    public void MakeFile(string path)
    {
        box.Guard(path);
        int cls = d.Next(o.BigFiles ? 7 : 6);
        var content = Content(cls);
        File.WriteAllBytes(path, content);
        var time = Time();
        File.SetLastWriteTimeUtc(path, time);
        int mode = 0x1A4; // 0644
        if (o.Permissions && !_root)
        {
            mode = d.Next(100) switch { < 80 => 0x1A4, < 88 => 0x124 /*0444*/, < 93 => 0x1ED /*0755*/, < 97 => 0x180 /*0600*/, _ => 0 };
            if (mode != 0x1A4) Sys.Chmod(path, mode);
        }
        _files.Add(path);
        trace.Add($"plik {Rel(path)} {content.Length} B, {time:yyyy-MM-dd HH:mm:ss.fffffff}, prawa {Convert.ToString(mode, 8)}");
    }

    void MakeSymlink(string dir, string path)
    {
        // Wine dopisuje do nazwy dowiązania znacznik, więc najdłuższych nie umie zapisać.
        if (OperatingSystem.IsWindows() && Path.GetFileName(path).Length > 250) { MakeFile(path); return; }
        // Cel: brat (istniejący albo nie), sam na siebie, „.” (pętla folderu), „..”, bezwzględny do pola gry.
        string target = d.Next(8) switch
        {
            0 => d.Pick(Names.Simple),
            1 => "nie-ma-takiego",
            2 => Path.GetFileName(path),
            3 => ".",
            4 => "..",
            5 => "../" + d.Pick(Names.Simple),
            6 => Path.Combine(dir, d.Pick(Names.Simple)),
            _ => dir,
        };
        box.Symlink(path, target);
        trace.Add($"dowiązanie {Rel(path)} -> {(Path.IsPathRooted(target) ? Rel(target) : Trace.Q(target))}");
    }

    string Rel(string path) => Trace.Q(RelRaw(path));

    string RelRaw(string path)
    {
        path = path.Replace(Path.DirectorySeparatorChar, '/');
        string a = box.A.Replace(Path.DirectorySeparatorChar, '/'), b = (box.B ?? "").Replace(Path.DirectorySeparatorChar, '/');
        if (path.StartsWith(a + "/", StringComparison.Ordinal)) return "A:" + path[(box.A.Length + 1)..];
        if (b != "" && path.StartsWith(b + "/", StringComparison.Ordinal)) return "B:" + path[(box.B.Length + 1)..];
        return path == a ? "A:" : path == b ? "B:" : path;
    }
}

/// <summary>Jeden element migawki drzewa.</summary>
public sealed record SnapEntry(string Rel, char Kind, long Size, string Hash, long MtimeTicks, int Mode, string? Link, string? HardGroup)
{
    public override string ToString() => Kind switch
    {
        'd' => $"folder {Trace.Q(Rel)} prawa {Convert.ToString(Mode, 8)}",
        'l' => $"dowiązanie {Trace.Q(Rel)} -> {Trace.Q(Link)}",
        'p' => $"FIFO {Trace.Q(Rel)}",
        _ => $"plik {Trace.Q(Rel)} {Size} B #{Hash} {new DateTime(MtimeTicks, DateTimeKind.Utc):yyyy-MM-dd HH:mm:ss.fffffff} prawa {Convert.ToString(Mode, 8)}"
             + (HardGroup != null ? $" (twarde z {Trace.Q(HardGroup)})" : ""),
    };
}

[Flags]
public enum SnapCompare
{
    None = 0,
    /// <summary>Czas modyfikacji plików.</summary>
    FileTimes = 1,
    /// <summary>Prawa plików i folderów.</summary>
    Modes = 2,
    /// <summary>Które nazwy są twardymi dowiązaniami tego samego pliku.</summary>
    HardLinks = 4,
    /// <summary>Czas modyfikacji folderów (zmienia go każde dodanie / usunięcie elementu, więc zwykle pomijany).</summary>
    DirTimes = 8,
    Default = FileTimes | Modes | HardLinks,
}

/// <summary>
/// Migawka drzewa: nazwy, rodzaje, treść (skrót), czasy, prawa, cele dowiązań, grupy twardych dowiązań.
/// Niezależna od badanego kodu (własne przejście po drzewie, lstat). Pliki i foldery bez praw odczytu są
/// na chwilę odblokowywane.
/// </summary>
public sealed class Snap
{
    public SortedDictionary<string, SnapEntry> Entries { get; } = new(StringComparer.Ordinal);

    public static Snap Take(string root)
    {
        var snap = new Snap();
        if (Sys.LStat(root) is not { Kind: 'd' }) return snap;
        var byInode = new Dictionary<(ulong, ulong), string>();
        Visit(root, "", snap, byInode);
        return snap;
    }

    static void Visit(string dir, string rel, Snap snap, Dictionary<(ulong, ulong), string> byInode)
    {
        var st0 = Sys.LStat(dir);
        bool locked = st0 is { } s0 && (s0.Mode & 0x140) != 0x140 && !Sys.IsRoot; // brak r albo x właściciela
        if (locked) Sys.Chmod(dir, 0x1C0);
        try
        {
            foreach (var path in Directory.GetFileSystemEntries(dir).OrderBy(p => p, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(path);
                var r = rel.Length == 0 ? name : rel + "/" + name;
                if (Sys.LStat(path) is not { } st) continue;
                string hash = "", link = null!;
                string? group = null;
                if (st.Kind == 'f')
                {
                    hash = HashFile(path, st.Mode);
                    if (st.Nlink > 1)
                    {
                        if (byInode.TryGetValue((st.Dev, st.Ino), out var first)) group = first;
                        else byInode[(st.Dev, st.Ino)] = r;
                    }
                }
                else if (st.Kind == 'l') link = new FileInfo(path).LinkTarget ?? "";
                snap.Entries[r] = new SnapEntry(r, st.Kind, st.Kind == 'f' ? st.Size : 0, hash, st.MtimeTicks, st.Mode, st.Kind == 'l' ? link : null, group);
                if (st.Kind == 'd') Visit(path, r, snap, byInode);
            }
        }
        finally
        {
            if (locked) Sys.Chmod(dir, st0!.Value.Mode);
        }
    }

    static string HashFile(string path, int mode)
    {
        bool locked = (mode & 0x100) == 0 && !Sys.IsRoot;
        if (locked) Sys.Chmod(path, mode | 0x100);
        try
        {
            using var f = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(f))[..12];
        }
        finally
        {
            if (locked) Sys.Chmod(path, mode);
        }
    }

    /// <summary>Migawka poddrzewa <paramref name="prefix"/> ze ścieżkami względem niego.</summary>
    public Snap Sub(string prefix)
    {
        var s = new Snap();
        foreach (var (k, v) in Entries)
        {
            if (!k.StartsWith(prefix + "/", StringComparison.Ordinal)) continue;
            var rel = k[(prefix.Length + 1)..];
            s.Entries[rel] = v with { Rel = rel, HardGroup = v.HardGroup != null && v.HardGroup.StartsWith(prefix + "/", StringComparison.Ordinal) ? v.HardGroup[(prefix.Length + 1)..] : null };
        }
        return s;
    }

    /// <summary>Skróty treści wszystkich zwykłych plików (z powtórzeniami) - do sprawdzania „żaden bajt nie zginął”.</summary>
    public List<string> FileHashes() => Entries.Values.Where(e => e.Kind == 'f').Select(e => e.Size + ":" + e.Hash).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>Różnice między migawkami (pusta lista = takie same). <paramref name="a"/> = oczekiwane.</summary>
    public static List<string> Diff(Snap a, Snap b, SnapCompare what = SnapCompare.Default, string labelA = "oczekiwane", string labelB = "jest")
    {
        var diffs = new List<string>();
        foreach (var k in a.Entries.Keys.Union(b.Entries.Keys).OrderBy(x => x, StringComparer.Ordinal))
        {
            a.Entries.TryGetValue(k, out var x);
            b.Entries.TryGetValue(k, out var y);
            if (x == null) { diffs.Add($"nadmiarowe ({labelB}): {y}"); continue; }
            if (y == null) { diffs.Add($"brakuje ({labelA}): {x}"); continue; }
            var why = new List<string>();
            if (x.Kind != y.Kind) why.Add("rodzaj");
            else
            {
                if (x.Kind == 'f' && (x.Size != y.Size || x.Hash != y.Hash)) why.Add("treść");
                if (x.Kind == 'l' && x.Link != y.Link) why.Add("cel dowiązania");
                if (x.Kind == 'f' && what.HasFlag(SnapCompare.FileTimes) && x.MtimeTicks != y.MtimeTicks) why.Add("czas");
                if (x.Kind == 'd' && what.HasFlag(SnapCompare.DirTimes) && x.MtimeTicks != y.MtimeTicks) why.Add("czas folderu");
                if (x.Kind != 'l' && what.HasFlag(SnapCompare.Modes) && x.Mode != y.Mode) why.Add("prawa");
                if (x.Kind == 'f' && what.HasFlag(SnapCompare.HardLinks) && x.HardGroup != y.HardGroup) why.Add("twarde dowiązanie");
            }
            if (why.Count > 0) diffs.Add($"różnica ({string.Join(", ", why)}): {labelA}: {x} | {labelB}: {y}");
        }
        return diffs;
    }

    public override string ToString() => Entries.Count == 0 ? "  (pusto)" : string.Join("\n", Entries.Values.Select(e => "  " + e));
}
