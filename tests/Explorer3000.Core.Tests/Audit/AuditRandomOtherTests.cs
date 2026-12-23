using System.Security.Cryptography;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Losowe testy z modelem poza przenoszeniem: zmiana nazw z Cofnij, kosz freedesktop, „Spakuj” z wypakowaniem i
/// usuwanie duplikatów. Długie szukanie: tests/Explorer3000.Core.Tests/Audit/szukaj.sh.
/// </summary>
public sealed class AuditRandomOtherTests
{
    // W Windows (Wine) wszystko poza koszem freedesktop, a zmiana nazw i pakowanie bez
    // dowiązań: Wine gubi ich cel przy zmianie nazwy i nie przechodzi przez względne.
    static bool Skip => Sys.IsRoot;

    /// <summary>Nazwy, które da się zapisać w tym systemie.</summary>
    static string[] Allowed(string[] names) => !OperatingSystem.IsWindows() ? names
        : names.Where(n => n.IndexOfAny("<>:\"/\\|?*".ToCharArray()) < 0 && !n.Any(char.IsControl) && !n.EndsWith(' ') && !n.EndsWith('.')).ToArray();

    static void Fail(string id, string message, Trace t) => throw new AuditFailure(id, message + "\n" + t);

    static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return f.Length + ":" + Convert.ToHexString(SHA256.HashData(f))[..10];
    }

    /// <summary>Wszystkie elementy pod folderem (bez wchodzenia w dowiązania) jako opis treści - bez nazw.</summary>
    static List<string> Contents(params string[] roots) => roots.Where(Directory.Exists).SelectMany(r => Snap.Take(r).Entries.Values)
        .Where(e => e.Kind != 'd').Select(e => $"{e.Kind} {e.Hash} {e.Link}").OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>Element razem z zawartością: ścieżki względne i treść.</summary>
    static string Subtree(string path)
    {
        if (Sys.LStat(path) is not { } st) return "(brak)";
        return st.Kind switch
        {
            'l' => "l " + new FileInfo(path).LinkTarget,
            'p' => "p",
            'd' => "d{" + string.Join(";", Snap.Take(path).Entries.Values.Select(e => $"{e.Rel} {e.Kind} {e.Hash} {e.Link}")) + "}",
            _ => "f " + Snap.Take(Path.GetDirectoryName(path)!).Entries[Path.GetFileName(path)].Hash,
        };
    }

    // ------------------------------------------------------------------ zmiana nazw

    static readonly string[] RenameNames = Allowed(["a", "A", "b", "B", "c", "a.txt", "A.txt", "a (1)", "x y", "za\u017c\u00f3\u0142\u0107", "-a", ".a", "a ", "a\nb"]);

    static void RenameCaseOnce(Dice d, Trace t)
    {
        using var box = new Sandbox();
        var dir = Path.Combine(box.A, "r");
        Directory.CreateDirectory(dir);
        int n = 0;
        foreach (var _ in d.Many(1, 7, 75))
        {
            var path = Path.Combine(dir, d.Pick(RenameNames));
            if (Sys.LStat(path) != null) continue;
            switch (d.Next(4))
            {
                case 2:
                    Directory.CreateDirectory(path);
                    File.WriteAllText(Path.Combine(path, "w"), "w" + ++n);
                    t.Add($"folder {Trace.Q(Path.GetFileName(path))}");
                    break;
                case 3 when !OperatingSystem.IsWindows():
                    var target = d.Pick(RenameNames);
                    box.Symlink(path, target);
                    t.Add($"dowiązanie {Trace.Q(Path.GetFileName(path))} -> {Trace.Q(target)}");
                    break;
                default:
                    File.WriteAllText(path, "#" + ++n);
                    File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1 + d.Next(3), 0, 0, 0, DateTimeKind.Utc));
                    t.Add($"plik {Trace.Q(Path.GetFileName(path))}");
                    break;
            }
        }
        var entries = Directory.GetFileSystemEntries(dir).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (entries.Count == 0) return;
        var before = Contents(dir);
        var original = Snap.Take(dir);

        if (d.Chance(50))
        {
            var steps = new List<RenameStep>();
            foreach (var _ in d.Many(1, 5, 75))
            {
                var from = d.Chance(5) ? Path.Combine(dir, "nie-ma") : d.Pick(entries);
                var to = Path.Combine(dir, d.Pick(RenameNames));
                if (steps.Any(s => s.From == from || PathUtil.Comparer.Equals(s.To, to))) continue; // dwa takie same cele odrzuca już podgląd
                steps.Add(new RenameStep(from, to));
                t.Add($"krok {Trace.Q(Path.GetFileName(from))} -> {Trace.Q(Path.GetFileName(to))}");
            }
            CheckRename(dir, steps, before, original, t);
            return;
        }

        var picked = entries.Where(_ => d.Chance(60)).ToList();
        var o = new BatchRenameOptions
        {
            Template = d.OneOf("{name}", "{name} ({n})", "a", "b{n}", "{n}"),
            Find = d.OneOf("", "", "a", "A", "b", " (1)", "."),
            Replace = d.OneOf("", "a", "b", "A"),
            Case = d.OneOf(RenameCase.Keep, RenameCase.Keep, RenameCase.Lower, RenameCase.Upper),
            Extension = d.OneOf(null, null, "", "txt"),
        };
        t.Add($"wzór {Trace.Q(o.Template)} znajdź {Trace.Q(o.Find)} zastąp {Trace.Q(o.Replace)} {o.Case} rozszerzenie {Trace.Q(o.Extension)}; zaznaczone {string.Join(", ", picked.Select(p => Trace.Q(Path.GetFileName(p))))}");
        var rows = BatchRename.Compute(picked.Select(p => (p, Directory.Exists(p) && FsEntry.LinkTarget(p) == null, File.GetLastWriteTime(p))).ToList(), o);

        if (rows.Any(r => r.Occupant != null) && d.Chance(70))
        {
            // „Zastąp starszy plik”: to, co plan każe wyrzucić, ląduje w „koszu” obok i nic nie ginie.
            var plan = BatchRename.Plan(rows, rows.Where(r => r.Occupant != null).Select(r => r.From).ToHashSet());
            var bin = Path.Combine(box.A, "kosz");
            Directory.CreateDirectory(bin);
            int i = 0;
            foreach (var p in plan.ToTrash)
                if (Sys.LStat(p) != null) File.Move(p, Path.Combine(bin, $"{++i}"));
            var replaced = Renamer.Apply(plan.Steps);
            if (!Contents(dir, bin).SequenceEqual(before)) Fail("treść", "po „zastąp starszy” coś zginęło: " + string.Join("; ", replaced.Errors), t);
            return;
        }
        var all = BatchRename.Steps(rows);
        var result = CheckRename(dir, all, before, original, t);
        // Obietnica podglądu: wiersze bez błędu da się zmienić. Wyjątek: cel zajmuje element z listy, który sam ma błąd.
        var blocked = rows.Where(r => r.Error != null).Select(r => r.From).ToHashSet();
        if (result.Errors.Count > 0 && !all.Any(s => blocked.Contains(s.To)))
            Fail("podgląd", "podgląd nie pokazał błędu, a zmiana się nie udała: " + string.Join("; ", result.Errors), t);
    }

    static Renamer.Result CheckRename(string dir, List<RenameStep> steps, List<string> before, Snap original, Trace t)
    {
        var at = steps.ToDictionary(s => s, s => Subtree(s.From));
        var result = Renamer.Apply(steps);
        var errors = string.Join("; ", result.Errors);
        if (!Contents(dir).SequenceEqual(before)) Fail("treść", "zmiana nazw zgubiła albo dodała treść: " + errors, t);
        var left = Snap.Take(dir).Entries.Keys.Where(k => k.Contains("e3k-rename-")).ToList();
        if (left.Count > 0) Fail("tymczasowe", $"została nazwa tymczasowa {left[0]}: {errors}", t);
        if (result.Errors.Count == 0 && result.Done.Count != steps.Count(s => s.From != s.To))
            Fail("wynik", "bez błędów, a nie wszystkie kroki wykonane", t);
        foreach (var s in result.Done)
            if (Subtree(s.To) != at[s]) Fail("wynik-treść", $"pod {Trace.Q(Path.GetFileName(s.To))} nie ma tego, co było pod {Trace.Q(Path.GetFileName(s.From))}", t);

        var undo = Renamer.Undo(result.Done);
        if (!Contents(dir).SequenceEqual(before)) Fail("cofnij-treść", "Cofnij zgubił treść", t);
        var diff = Snap.Diff(original, Snap.Take(dir), SnapCompare.FileTimes);
        if (diff.Count > 0) Fail("cofnij", "Cofnij nie przywrócił nazw: " + string.Join("; ", diff) + " / " + string.Join("; ", undo.Errors), t);
        return result;
    }

    [Fact]
    public void Random_renames_keep_the_invariants()
    {
        if (Skip) return;
        Fuzz.Run("Rename", 120, RenameCaseOnce);
    }

    // ------------------------------------------------------------------ kosz

    static void TrashCaseOnce(Dice d, Trace t)
    {
        using var box = new Sandbox(secondFs: true);
        var roots = new List<string> { Path.Combine(box.A, "dom", "pliki") };
        if (box.B != null) roots.Add(Path.Combine(box.B, "pliki"));
        var mounts = new List<string> { "/", box.A };
        if (box.B != null) mounts.Add(box.B);
        var trash = new FreedesktopTrash { HomeTrash = Path.Combine(box.A, "xdg", "Trash"), MountRoots = () => mounts, Uid = 4242 };
        var gen = new TreeGen(d, box, t, new TreeOptions { MaxEntries = 4, MaxDepth = 3, NastyPercent = 50 });
        foreach (var r in roots)
        {
            Directory.CreateDirectory(r);
            gen.Fill(r);
        }

        var inTrash = new Dictionary<string, (string Original, string Content)>(); // ścieżka w koszu → skąd i co
        List<string> Present() => roots.Where(Directory.Exists).SelectMany(r => Sandbox.Walk(r).Select(e => e.Path)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        int made = 0;

        foreach (var _ in d.Many(2, 12, 85))
        {
            switch (d.Next(8))
            {
                case 0 or 1 or 2 or 3:
                {
                    var present = Present();
                    if (present.Count == 0) continue;
                    var path = d.Pick(present);
                    var content = Subtree(path);
                    t.Add($"do kosza {Trace.Q(Path.GetRelativePath(Path.GetDirectoryName(box.A)!, path))}");
                    try
                    {
                        var item = Fuzz.Guarded("MoveToTrash", () => trash.MoveToTrash(path), 10, box.PokeFifos);
                        if (Sys.LStat(path) != null) Fail("źródło-zostało", "po przeniesieniu do kosza element został", t);
                        if (Subtree(item.TrashedPath) != content) Fail("kosz-treść", "w koszu jest co innego niż było", t);
                        inTrash[item.TrashedPath] = (path, content);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (Subtree(path) != content) Fail("błąd-zmienił", "kosz odmówił, a element się zmienił: " + ex.Message, t);
                    }
                    break;
                }
                case 4:
                {
                    var list = trash.List().OrderBy(i => i.TrashedPath, StringComparer.Ordinal).ToList();
                    if (list.Count == 0) continue;
                    var item = d.Pick(list);
                    var existing = Present().ToDictionary(p => p, p => Sys.LStat(p)!.Value.Kind == 'd' ? "d" : Subtree(p));
                    t.Add($"przywróć {Trace.Q(Path.GetFileName(item.TrashedPath))}");
                    try
                    {
                        var at = trash.Restore(item);
                        if (Subtree(at) != inTrash[item.TrashedPath].Content) Fail("przywróć-treść", $"przywrócone {Trace.Q(at)} różni się od tego, co trafiło do kosza", t);
                        inTrash.Remove(item.TrashedPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (Sys.LStat(item.TrashedPath) == null) Fail("przywróć-zgubił", "przywracanie się nie udało, a elementu nie ma w koszu: " + ex.Message, t);
                    }
                    foreach (var (p, c) in existing)
                        if (Sys.LStat(p) == null || c != "d" && Subtree(p) != c) Fail("przywróć-nadpisał", $"przywracanie ruszyło {Trace.Q(p)}", t);
                    break;
                }
                case 5:
                {
                    var list = trash.List().OrderBy(i => i.TrashedPath, StringComparer.Ordinal).ToList();
                    if (list.Count == 0) continue;
                    var item = d.Pick(list);
                    var existing = Present().ToList();
                    t.Add($"usuń z kosza {Trace.Q(Path.GetFileName(item.TrashedPath))}");
                    try
                    {
                        trash.Delete(item);
                        inTrash.Remove(item.TrashedPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Usuwanie na żądanie mogło zrobić część (T1 w losowe.md: podfolder tylko do odczytu).
                        t.Add("  " + ex.Message);
                        inTrash[item.TrashedPath] = (inTrash[item.TrashedPath].Original, Subtree(item.TrashedPath));
                    }
                    if (!Present().SequenceEqual(existing)) Fail("usuń-poza", "usunięcie z kosza zmieniło coś poza koszem", t);
                    break;
                }
                default:
                {
                    if (inTrash.Count == 0) continue;
                    var (original, _) = d.Pick(inTrash.Values.OrderBy(v => v.Original, StringComparer.Ordinal).ToList());
                    if (Sys.LStat(original) != null) continue;
                    try
                    {
                        if (!Directory.Exists(Path.GetDirectoryName(original))) continue;
                        File.WriteAllText(original, "nowy" + ++made);
                        t.Add($"nowy plik na starym miejscu {Trace.Q(Path.GetFileName(original))}");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    break;
                }
            }

            var listed = trash.List();
            foreach (var (where, (original, _)) in inTrash)
                if (listed.FirstOrDefault(i => i.TrashedPath == where) is not { } item || item.OriginalPath != original)
                    Fail("lista", $"kosz nie pokazuje {Trace.Q(where)} z miejscem {Trace.Q(original)}", t);
            foreach (var (trashDir, _) in trash.TrashDirs())
            {
                var files = Path.Combine(trashDir, "files");
                if (!Directory.Exists(files)) continue;
                foreach (var f in Directory.GetFileSystemEntries(files))
                    if (!inTrash.ContainsKey(f)) Fail("osierocone", $"w koszu został plik bez opisu: {Trace.Q(Path.GetFileName(f))}", t);
            }
        }

        trash.Empty();
        foreach (var r in roots)
            if (!Directory.Exists(r)) Fail("opróżnij", "opróżnienie kosza usunęło folder z plikami", t);
    }

    [Fact]
    public void Random_trash_operations_keep_the_invariants()
    {
        if (Skip || !OperatingSystem.IsLinux()) return;
        Fuzz.Run("Trash", 60, TrashCaseOnce);
    }

    // ------------------------------------------------------------------ spakuj i wypakuj

    static readonly string[] PackNames = Allowed(
    [
        "PaxHeader", "@LongLink", "@a", "\"q\"", " s ", "a\nb", "x:y", "a;b", "[a]", "*", "?", "..a", "a..",
        "PaxHeaders.1", "-x", "!x", "#x", " lead", "trail ", "tab\t",
    ]);

    static void PackCaseOnce(Dice d, Trace t)
    {
        using var box = new Sandbox();
        // Archiwum osobno: zaznaczone dowiązanie „..” nie może prowadzić do archiwum, które właśnie powstaje.
        using var other = new Sandbox();
        var src = Path.Combine(box.A, "src");
        Directory.CreateDirectory(src);
        var gen = new TreeGen(d, box, t, new TreeOptions { MaxEntries = 5, MaxDepth = 3, NastyPercent = 40, Permissions = false, BigFiles = d.Chance(5), Symlinks = !OperatingSystem.IsWindows(),
            // Znane ograniczenia formatów, opisane w losowe.md.
            ForbidName = n => n.Contains('\\') });
        gen.Fill(src);
        foreach (var _ in d.Many(0, 3, 40))
        {
            var folders = Sandbox.Walk(src).Where(e => e.Stat.Kind == 'd').Select(e => e.Path).Prepend(src).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var path = Path.Combine(d.Pick(folders), d.Pick(PackNames));
            if (Sys.LStat(path) != null) continue;
            switch (d.Next(5))
            {
                case 1: Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "w"), "w"); break;
                case 2 when !OperatingSystem.IsWindows(): box.Symlink(path, ".."); break;
                case 3 when !OperatingSystem.IsWindows(): Sys.MkFifo(path); break;
                case 4: Directory.CreateDirectory(path); break;
                default: File.WriteAllText(path, "nazwa " + Path.GetFileName(path)); break;
            }
            t.Add($"dodatek {Sys.LStat(path)!.Value.Kind} {Trace.Q(Path.GetRelativePath(src, path))}");
        }

        var candidates = Sandbox.Walk(src).Select(e => e.Path).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (candidates.Count == 0) return;
        var sources = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var _ in d.Many(1, 4, 60))
        {
            var p = d.Pick(candidates);
            if (names.Add(Path.GetFileName(p))) sources.Add(p);
        }
        var format = d.OneOf(Archives.PackFormat.Zip, Archives.PackFormat.TarGz, Archives.PackFormat.SevenZip);
        if (format == Archives.PackFormat.SevenZip && !SevenZip.Available) return;
        t.Add($"spakuj {format}: {string.Join(", ", sources.Select(s => Trace.Q(Path.GetRelativePath(src, s))))}");

        var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in sources) Expect(s, Path.GetFileName(s), expected, top: true);

        var archive = Path.Combine(other.A, "wynik" + Archives.Extension(format));
        var outside = Snap.Take(src);
        try { Fuzz.Guarded("Pack", () => Archives.PackAsync(sources, archive, format, null, default).GetAwaiter().GetResult(), 30, box.PokeFifos); }
        catch (IOException ex) when (expected.Count == 0) { t.Add("  nie ma czego spakować: " + ex.Message); return; }

        var output = Path.Combine(other.A, "wyjete");
        Directory.CreateDirectory(output);
        var items = Archives.ListItems(archive, showHidden: true).Select(i => i.FullPath).ToList();
        if (items.Count > 0) Fuzz.Guarded("Extract", () => Archives.ExtractAsync(items, output, null, default).GetAwaiter().GetResult(), 30, box.PokeFifos);

        var actual = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in Snap.Take(output).Entries.Values) actual[e.Rel] = e.Kind == 'd' ? "folder" : e.Kind == 'f' ? e.Hash : "?" + e.Kind;
        var diff = expected.Keys.Union(actual.Keys).Where(k => expected.GetValueOrDefault(k) != actual.GetValueOrDefault(k))
            .Select(k => $"{Trace.Q(k)}: miało być {expected.GetValueOrDefault(k) ?? "-"}, jest {actual.GetValueOrDefault(k) ?? "-"}").ToList();
        if (diff.Count > 0) Fail("spakuj", string.Join("; ", diff.Take(6)), t);
        if (Snap.Diff(outside, Snap.Take(src)).Count > 0) Fail("spakuj-źródło", "pakowanie zmieniło źródło", t);
    }

    /// <summary>Co powinno wyjść z archiwum: pliki i foldery; dowiązania w środku, potoki i gniazda zostają poza nim.</summary>
    static void Expect(string path, string name, SortedDictionary<string, string> into, bool top)
    {
        if (Sys.LStat(path) is not { } st) return;
        if (st.Kind == 'l' && !top) return;
        if (Directory.Exists(path))
        {
            into[name] = "folder";
            foreach (var child in Directory.GetFileSystemEntries(path)) Expect(child, name + "/" + Path.GetFileName(child), into, top: false);
            return;
        }
        if (st.Kind == 'f' || st.Kind == 'l' && File.Exists(path) && FileIdentity.Of(path, follow: true) is { } && Sys.LStat(FsEntry.RealPath(path)) is { Kind: 'f' })
        {
            using var f = File.OpenRead(path);
            into[name] = Convert.ToHexString(SHA256.HashData(f))[..12];
        }
    }

    [Fact]
    public void Random_pack_and_extract_keeps_names_and_contents()
    {
        if (Skip) return;
        Fuzz.Run("Pack", 40, PackCaseOnce);
    }

    // ------------------------------------------------------------------ duplikaty

    static readonly string[] DupNames = ["a", "b", "c", "A", "a.bin"];

    static void DuplicatesCaseOnce(Dice d, Trace t)
    {
        using var box = new Sandbox();
        var root = Path.Combine(box.A, "d");
        var folders = new List<string> { root, Path.Combine(root, "x"), Path.Combine(root, "y"), Path.Combine(root, "x", "z") };
        foreach (var f in folders) Directory.CreateDirectory(f);
        // Treści 0-1 małe, 2-3 o wspólnym początku dłuższym niż skrót wstępny (różnią się na końcu).
        byte[] Content(int id)
        {
            var b = new byte[id < 2 ? 1500 : DuplicateFinder.PrefixBytes + 100];
            b[^1] = (byte)id;
            return b;
        }
        string Rel(string p) => Trace.Q(Path.GetRelativePath(root, p));
        var files = new List<string>();
        int tick = 0;
        DateTime Next() => new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(++tick);
        foreach (var _ in d.Many(2, 8, 80))
        {
            var p = Path.Combine(d.Pick(folders), d.Pick(DupNames));
            if (Sys.LStat(p) != null) continue;
            int kind = d.Next(8);
            if (kind == 6 && files.Count > 0) { var of = d.Pick(files); Sys.HardLink(of, p); t.Add($"twarde {Rel(p)} = {Rel(of)}"); }
            else if (kind == 7) { var of = d.Pick(folders); box.Symlink(p, of); t.Add($"dowiązanie {Rel(p)} -> {Rel(of)}"); }
            else
            {
                int id = d.Next(4);
                File.WriteAllBytes(p, Content(id));
                File.SetLastWriteTimeUtc(p, Next());
                files.Add(p);
                t.Add($"plik {Rel(p)} treść {id}");
            }
        }
        var roots = new List<string> { root };
        var links = Sandbox.Walk(root).Where(e => e.Stat.Kind == 'l' && Directory.Exists(e.Path)).Select(e => e.Path).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (links.Count > 0 && d.Chance(50)) roots.Add(d.Pick(links));
        if (d.Chance(30)) roots.Add(folders[1]);

        var groups = new DuplicateFinder(roots, new DuplicateOptions { SkipSmall = false, SkipHidden = false, Threads = 1 }).RunAsync().GetAwaiter().GetResult();
        foreach (var g in groups)
        {
            if (g.Files.Select(f => Hash(f.Path)).Distinct().Count() != 1) Fail("grupa", "w grupie są różne treści", t);
            if (g.Files.Select(f => FileIdentity.Of(f.Path, follow: false)!.Value.Key).Distinct().Count() != g.Files.Count) Fail("ten-sam-plik", "w grupie dwa razy ten sam plik", t);
        }
        if (groups.Count == 0) return;

        if (d.Chance(30))
        {
            var rule = d.OneOf(DuplicateKeep.Oldest, DuplicateKeep.Newest, DuplicateKeep.InFolder);
            DuplicateFinder.Mark(groups, rule, folders[1]);
            t.Add($"zaznacz {rule}");
        }
        else
            foreach (var f in groups.SelectMany(g => g.Files).OrderBy(f => f.Path, StringComparer.Ordinal))
                if (f.IsMarked = d.Chance(60)) t.Add($"zaznaczony {Rel(f.Path)}");

        // Po wyszukaniu, zanim użytkownik kliknie „usuń”.
        var listed = groups.SelectMany(g => g.Files).Select(f => f.Path).OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var _ in d.Many(0, 3, 50))
        {
            var p = d.Pick(listed);
            if (Sys.LStat(p) is not { Kind: 'f' }) continue;
            switch (d.Next(4))
            {
                case 0:
                    int id = d.Next(4);
                    File.WriteAllBytes(p, Content(id));
                    File.SetLastWriteTimeUtc(p, Next());
                    t.Add($"po wyszukaniu: {Rel(p)} dostał treść {id}");
                    break;
                case 1:
                    File.Delete(p);
                    t.Add($"po wyszukaniu: usunięty {Rel(p)}");
                    break;
                case 2:
                    var other = d.Pick(listed);
                    if (other == p || Sys.LStat(other) == null) continue;
                    File.Delete(p);
                    box.Symlink(p, other);
                    t.Add($"po wyszukaniu: {Rel(p)} to teraz dowiązanie do {Rel(other)}");
                    break;
                default:
                    var twin = d.Pick(listed);
                    if (twin == p || Sys.LStat(twin) is not { Kind: 'f' }) continue;
                    File.Delete(p);
                    Sys.HardLink(twin, p);
                    t.Add($"po wyszukaniu: {Rel(p)} to teraz twarde dowiązanie {Rel(twin)}");
                    break;
            }
        }

        HashSet<string> Existing() => Sandbox.Walk(root).Where(e => e.Stat.Kind == 'f').Select(e => Hash(e.Path)).ToHashSet();
        var before = Existing();
        var plan = DuplicateFinder.PlanDelete(groups);
        if (plan.Files.Any(f => !f.IsMarked)) Fail("niezaznaczony", "plan usuwa niezaznaczony plik", t);
        foreach (var f in plan.Files) File.Delete(f.Path);
        var lost = before.Except(Existing()).ToList();
        if (lost.Count > 0) Fail("ostatnia-kopia", "usunięcie zabrało ostatni egzemplarz treści; usunięte: " + string.Join(", ", plan.Files.Select(f => Rel(f.Path))), t);
    }

    [Fact]
    public void Random_duplicate_removal_always_leaves_a_copy()
    {
        if (Skip) return;
        Fuzz.Run("Duplicates", 80, DuplicatesCaseOnce);
    }
}
