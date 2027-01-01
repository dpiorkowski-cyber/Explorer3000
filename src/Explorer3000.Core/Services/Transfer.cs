using System.IO;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

public enum ConflictChoice { Replace, Skip, KeepBoth }

public sealed class TransferStep
{
    public required string Source { get; init; }
    public required string Dest { get; init; }

    /// <summary>Cały folder jednym ruchem (przeniesienie albo kopia drzewa). Dowiązanie na Linuksie nim nie jest.</summary>
    public bool IsDirectory { get; init; }

    /// <summary>W celu jest już plik o tej nazwie - pytamy użytkownika.</summary>
    public bool IsConflict { get; init; }

    /// <summary>Kolizja, o którą nie ma sensu pytać (np. kopia w tym samym folderze) - zawsze "Zachowaj oba".</summary>
    public bool AutoKeepBoth { get; init; }

    /// <summary>Krok, którego nie wolno wykonać (np. źródło i cel to ten sam plik) - trafia do listy błędów.</summary>
    public string? Refusal { get; init; }

    public ConflictChoice Choice { get; set; } = ConflictChoice.Replace;

    public DateTime SourceModified { get; init; }
    public long SourceSize { get; init; }
    public DateTime DestModified { get; init; }
    public long DestSize { get; init; }

    /// <summary>
    /// Przy dokańczaniu przerwanej operacji: użytkownik odpowiedział już na ten konflikt. False: plik pojawił się w celu
    /// później, trzeba zapytać.
    /// </summary>
    public bool IsDecided { get; internal set; } = true;

    /// <summary>Dokańczanie: ten plik już jest w celu, zostaje sprawdzić, czy oryginał jest ten sam (<see cref="UnfinishedTransfer"/>).</summary>
    internal CreatedItem? Already { get; set; }
    /// <summary>Dokańczanie: porównać treść, bo <see cref="Already"/> mogło nie trafić na dysk w całości.</summary>
    internal bool Verify { get; set; }
    /// <summary>Dokańczanie: <see cref="Already"/> zastąpiło inny plik.</summary>
    internal bool Replaced { get; set; }
}

public sealed class TransferPlan
{
    public bool IsMove { get; init; }
    /// <summary>Źródła są tymczasowe (wypakowane z archiwum) i po operacji znikną - Cofnij się na nie nie ogląda.</summary>
    public bool TemporarySource { get; set; }
    /// <summary>
    /// Źródła są tymczasowe i leżą już na dysku docelowym (<see cref="TempFiles.Beside"/>): pliki zmieniają tylko miejsce,
    /// zamiast zapisywać się drugi raz.
    /// </summary>
    public bool TakesSource { get; set; }
    public required string TargetDir { get; init; }
    public List<string> DirsToCreate { get; } = new();
    public List<TransferStep> Steps { get; } = new();
    public List<string> SourceDirsToRemove { get; } = new();

    /// <summary>Źródło z archiwum: dowiązania zostają dowiązaniami także na Windows.</summary>
    public bool KeepLinks { get; init; }

    /// <summary>Wybrano „przenieś resztę, dysk zostaw” (<see cref="Mounted"/>).</summary>
    public bool LeaveMounted { get; init; }

    /// <summary>
    /// Przenoszone foldery z podłączonym w środku dyskiem, z których resztę można przenieść: bez
    /// <see cref="LeaveMounted"/> są odmówione (o wybór pyta okno), z nim - przenoszone z pominięciem dysków.
    /// </summary>
    public List<MountedSource> Mounted { get; } = new();

    /// <summary>Foldery do utworzenia przy pomijaniu dysków - z prawami i datą folderu źródłowego.</summary>
    internal List<(string Source, string Dest)> NewDirs { get; } = new();

    /// <summary>Dalszy ciąg przerwanej operacji: w <see cref="NewDirs"/> są też foldery, które już powstały.</summary>
    internal bool IsResumed { get; set; }

    /// <summary>
    /// Kroki ułożone ręcznie (Porządki), nie z listy zaznaczonych: dziennik nie umiałby z niej odtworzyć reszty.
    /// </summary>
    public bool IsArranged { get; init; }

    /// <summary>Każdą kopię przeczytać z dysku i porównać z oryginałem, zanim przeniesienie go usunie.</summary>
    public bool VerifyCopies { get; init; }

    /// <summary>Nie ma czego robić.</summary>
    public bool IsEmpty => Steps.Count == 0 && NewDirs.Count == 0;

    /// <summary>Wybór użytkownika: zastępowane pliki idą do kosza. Działa tylko razem z <see cref="Trash"/>.</summary>
    public bool KeepReplaced { get; set; }

    /// <summary>Kosz tego systemu. Null (Android, praca jako administrator): zastąpiony plik przepada.</summary>
    public ReplacedTrash? Trash { get; set; }

    /// <summary>Punkty montowania w chwili planowania (Linux): dysk podłączony później to nie jest źródło.</summary>
    internal HashSet<string> MountsBefore { get; set; } = new();

    /// <summary>Ścieżki zajęte już przez wcześniejsze kroki (dwa elementy o tej samej nazwie w jednej partii).</summary>
    internal HashSet<string> Claimed { get; } = new(PathUtil.Comparer);
}

/// <summary>Folder źródłowy usunięty po scaleniu z folderem w celu - z prawami i datą, z jakimi ma wrócić.</summary>
public sealed record MergedFolder(string Path, UnixFileMode? Mode, DateTime Modified)
{
    /// <summary>Etykiety i inne dodatkowe atrybuty folderu (Linux).</summary>
    public IReadOnlyList<UnixAttribute> Attributes { get; init; } = Array.Empty<UnixAttribute>();

    internal static MergedFolder? Of(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return null;
            return new MergedFolder(path, OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(path), FileDate.Utc(path))
            {
                Attributes = UnixAttributes.Read(path),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MergedFolder(path, null, default);
        }
    }
}

/// <summary>Kosz na zastąpione pliki. Każdy system ma swój, a kopiowanie jest wspólne.</summary>
/// <param name="Put">Przenosi stary plik do kosza.</param>
/// <param name="Restore">Stary plik wraca na miejsce.</param>
/// <param name="Holds">Czy nadal tam jest (kosz można w międzyczasie opróżnić).</param>
public sealed record ReplacedTrash(Func<string, TrashItem> Put, Func<TrashItem, string> Restore, Func<TrashItem, bool> Holds);


/// <summary>Jeden wykonany krok: skąd, dokąd (po ewentualnej zmianie nazwy) i czy coś w celu zastąpiono.</summary>
public sealed record TransferDone(string Source, string Dest, bool IsDirectory, bool Overwrote)
{
    /// <summary>Kopiowanie: co ta operacja sama utworzyła (puste przy przeniesieniu przez zmianę nazwy).</summary>
    public IReadOnlyList<CreatedItem> Created { get; init; } = Array.Empty<CreatedItem>();

    /// <summary>Plik, który był tu wcześniej, a teraz leży w koszu: Cofnij go przywraca. Null przy <see cref="Overwrote"/>: przepadł.</summary>
    public TrashItem? Replaced { get; init; }

    /// <summary>Przeniesienie, po którym źródło zostało (błąd albo przerwanie): w celu są tylko kopie.</summary>
    public bool SourceKept { get; init; }

    /// <summary>Kopia, której czegoś brakuje (błędy są na liście): „Spróbuj ponownie” ją uzupełnia.</summary>
    public bool Incomplete { get; init; }

    /// <summary>Źródło było tymczasowe (wypakowane z archiwum): cofnąć można, ponowić już nie.</summary>
    public bool TemporarySource { get; init; }

    /// <summary>Cofnięte częściowo (zmienione i dodane elementy zostały): ponowienie tylko uzupełnia brakujące.</summary>
    public bool Partial { get; init; }

    /// <summary>
    /// Osobny, ostatni wpis przeniesienia ze scalaniem: opróżnione i usunięte foldery źródłowe. Niczego innego nie
    /// oznacza - Cofnij je odtwarza, Ponów znów usuwa.
    /// </summary>
    public IReadOnlyList<MergedFolder> RemovedFolders { get; init; } = Array.Empty<MergedFolder>();

    /// <summary>
    /// Jak <see cref="RemovedFolders"/>: foldery utworzone w celu przy przenoszeniu z pominięciem dysków. Cofnij usuwa
    /// opróżnione, Ponów tworzy je znowu.
    /// </summary>
    public IReadOnlyList<MergedFolder> CreatedFolders { get; init; } = Array.Empty<MergedFolder>();

    /// <summary>
    /// Krok z folderu z podłączonym dyskiem w środku (ten folder): Cofnij i Ponów nie zapisują ani nie zabierają
    /// niczego z dysków pod nim.
    /// </summary>
    public string? MountedRoot { get; init; }
}

public sealed record TransferResult(int Done, int Skipped, List<string> Errors)
{
    /// <summary>Po cofnięciu kopiowania: ile elementów zostawiono, bo zmieniono je albo dodano po kopiowaniu.</summary>
    public int Kept { get; init; }

    /// <summary>Cofanie: ile zastąpionych plików wróciło z kosza.</summary>
    public int Restored { get; init; }

    /// <summary>Dyski i serwery zostawione w źródle razem z folderami na drodze do nich (wybór użytkownika).</summary>
    public IReadOnlyList<MountedPoint> Left { get; init; } = Array.Empty<MountedPoint>();

    /// <summary>Wykonane kroki - do cofnięcia (Ctrl+Z).</summary>
    public List<TransferDone> Completed { get; init; } = new();

    /// <summary>Przerwane przez użytkownika (to, co skończone, zostało).</summary>
    public bool Cancelled { get; init; }

    /// <summary>Ile elementów odmówił system z braku uprawnień: resztę może dokończyć administrator.</summary>
    public int Denied { get; init; }

    /// <summary>Skopiowane bajty i czas (podsumowanie w oknie postępu).</summary>
    public long Bytes { get; init; }
    public TimeSpan Duration { get; init; }

    /// <summary>
    /// Pliki wykonane i wszystkie, liczone jak w pasku postępu (<see cref="Done"/> to skończone pozycje z zaznaczenia -
    /// po przerwanej kopii folderu jest tam 0).
    /// </summary>
    public int Items { get; init; }
    public int ItemsTotal { get; init; }

    /// <summary>Programy i skrypty skopiowane z dysku bez uprawnień (NTFS, FAT, exFAT) - bez prawa wykonywania.</summary>
    public int LostExecute { get; init; }

    /// <summary>Pliki i foldery, których etykiet i innych dodatkowych atrybutów dysk docelowy nie przechowuje.</summary>
    public int LostAttributes { get; init; }
}

/// <summary>Ile danych i elementów przeniesie / skopiuje plan (do paska postępu).</summary>
public sealed record TransferSize(long Bytes, int Items);

public static class Transfer
{
    public static TransferPlan Plan(IEnumerable<string> sources, string targetDir, bool isMove, CancellationToken ct, bool keepLinks = false,
        bool leaveMounted = false)
    {
        WinNames.Check(targetDir);
        targetDir = PathUtil.Normalize(targetDir);
        var plan = new TransferPlan { IsMove = isMove, TargetDir = targetDir, KeepLinks = keepLinks, LeaveMounted = leaveMounted };
        if (isMove) plan.MountsBefore = MountedDisks.Roots();

        // Zaznaczone leżą zwykle w jednym folderze. Pytanie dysku o niego przy każdym z 15 000 plików trwało na
        // Windows kilkadziesiąt sekund.
        var sameFolder = new Dictionary<string, bool>(StringComparer.Ordinal);

        foreach (var raw in sources)
        {
            ct.ThrowIfCancellationRequested();
            if (WinNames.Misread(raw)) // przed Normalize, które samo obcina nazwę
            {
                plan.Steps.Add(new TransferStep { Source = raw, Dest = Path.Join(targetDir, Path.GetFileName(raw)), Refusal = WinNames.Refusal(raw) });
                continue;
            }
            var src = PathUtil.Normalize(raw);
            var name = Path.GetFileName(src);
            if (!PathUtil.Exists(src))
            {
                // Zniknął między „Kopiuj” a „Wklej”: mówimy o nim, zamiast cicho pominąć („Nic do zrobienia”).
                plan.Steps.Add(new TransferStep { Source = src, Dest = Path.Combine(targetDir, name), Refusal = L.T($"{(name.Length > 0 ? name : src)}: już nie istnieje") });
                continue;
            }
            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException(isMove
                    ? L.T($"Nie można przenieść całego dysku ({src}).")
                    : L.T($"Nie można skopiować całego dysku ({src})."));

            // Dowiązanie na Linuksie to element sam w sobie (także dowiązanie do folderu).
            bool isDir = Directory.Exists(src) && TreeCopy.KindOf(TreeCopy.Info(src), keepLinks) != EntryKind.Link;
            var dest = Path.Combine(targetDir, name);

            // Ten sam folder (także widziany inną ścieżką): przeniesienie nic nie robi, kopia dostaje nową nazwę.
            var parent = Path.GetDirectoryName(src)!;
            if (!sameFolder.TryGetValue(parent, out bool same)) sameFolder[parent] = same = FsEntry.SameDirectory(parent, targetDir);
            if (same)
            {
                if (!isMove)
                    plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = isDir, AutoKeepBoth = true });
                continue;
            }

            if (isDir)
            {
                if (FsEntry.IsSameOrInside(targetDir, src))
                    throw Inside(isMove, name);
                AddDirectory(plan, src, dest, ct, 0);
            }
            else
            {
                AddFile(plan, src, dest);
            }
        }
        return plan;
    }

    /// <summary>Dokłada parę „skąd, dokąd” do planu układanego ręcznie (<see cref="TransferPlan.IsArranged"/>).</summary>
    internal static void Add(TransferPlan plan, string source, string dest, bool isDirectory, CancellationToken ct)
    {
        if (isDirectory) AddDirectory(plan, source, dest, ct, 0);
        else AddFile(plan, source, dest);
    }

    static InvalidOperationException Inside(bool isMove, string name) => new(isMove
        ? L.T($"Nie można przenieść folderu „{name}” do jego własnego podfolderu.")
        : L.T($"Nie można skopiować folderu „{name}” do jego własnego podfolderu."));

    static void AddDirectory(TransferPlan plan, string src, string dest, CancellationToken ct, int depth)
    {
        // Tylko element wskazany przez użytkownika: w folderze bez dysku w środku nie ma go też w podfolderach.
        if (depth == 0 && plan.IsMove && AddMounted(plan, src, dest, ct)) return;
        if (File.Exists(dest) || !Directory.Exists(dest))
        {
            // Plik o tej nazwie albo nazwa zajęta przez wcześniejszy element partii: oba. Inaczej, bez kolizji,
            // cały folder jednym ruchem (szybko, zwłaszcza na tym samym dysku).
            bool taken = FsEntry.Exists(dest) || plan.Claimed.Contains(dest);
            plan.Claimed.Add(dest);
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true, AutoKeepBoth = taken });
            return;
        }
        if (FsEntry.SameDirectory(src, dest))
        {
            // W celu „ten folder” to dowiązanie do niego samego: przenosić nie ma czego, kopia dostaje nową nazwę.
            plan.Steps.Add(plan.IsMove
                ? new TransferStep { Source = src, Dest = dest, IsDirectory = true, Refusal = SameItem(src) }
                : new TransferStep { Source = src, Dest = dest, IsDirectory = true, AutoKeepBoth = true });
            return;
        }
        if (FsEntry.IsSameOrInside(dest, src))
            throw Inside(plan.IsMove, Path.GetFileName(src));
        // Przenoszone dowiązanie do folderu (Windows) nie jest scalane: przeniesienie przez nie zabierałoby pliki
        // z folderu, na który wskazuje - a użytkownik przenosi samo dowiązanie.
        if (plan.IsMove && FsEntry.LinkTarget(src) != null)
        {
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true, AutoKeepBoth = true });
            return;
        }
        // Folder o tej nazwie już jest: scalamy zawartość, konflikty na poziomie plików.
        Expand(plan, src, dest, ct, depth);
    }

    /// <summary>
    /// Przenoszony folder, który ma w środku dysk albo sam nim jest: odmowa albo (<see cref="TransferPlan.LeaveMounted"/>)
    /// przeniesienie reszty. False - zwykłe przeniesienie.
    /// </summary>
    static bool AddMounted(TransferPlan plan, string src, string dest, CancellationToken ct)
    {
        var refusal = MountedRefusal(src, dest);
        // Windows: punktów montowania w środku szukamy sami, gdy to nie jest jedna zmiana nazwy.
        bool look = refusal != null || OperatingSystem.IsWindows() && !(!Directory.Exists(dest) && PathUtil.SameVolume(src, dest));
        var points = look && FsEntry.LinkTarget(src) == null && !MountedDisks.IsMountPoint(src) ? MountedDisks.Inside(src, ct) : [];
        if (points.Count == 0)
        {
            if (refusal == null) return false;
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true, Refusal = refusal });
            return true;
        }
        plan.Mounted.Add(new MountedSource(src, points));
        if (!plan.LeaveMounted)
        {
            refusal ??= $"{Path.GetFileName(src)}: {new MountedInsideException(points[0].Path).Message}";
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true, Refusal = refusal });
            return true;
        }
        AddAround(plan, src, dest, points.Select(p => p.Path).ToHashSet(PathUtil.Comparer), ct, 0);
        return true;
    }

    /// <summary>
    /// Folder na drodze do podłączonego dysku: zostaje w źródle, a jego zawartość przenosi się element po elemencie
    /// (w celu powstaje folder albo łączy się z istniejącym). Punktów montowania nie rusza.
    /// </summary>
    static void AddAround(TransferPlan plan, string src, string dest, IReadOnlySet<string> mounts, CancellationToken ct, int depth)
    {
        if (Directory.Exists(dest) && FsEntry.SameDirectory(src, dest))
        {
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true, Refusal = SameItem(src) });
            return;
        }
        if (File.Exists(dest) || FsEntry.LinkTarget(dest) != null || plan.Claimed.Contains(dest)) dest = PathUtil.UniqueName(dest, true);
        if (FsEntry.IsSameOrInside(dest, src)) throw Inside(true, Path.GetFileName(src));
        plan.Claimed.Add(dest);
        if (!Directory.Exists(dest)) plan.NewDirs.Add((src, dest));
        Expand(plan, src, dest, ct, depth, mounts);
    }

    /// <summary>
    /// Przeniesienie, które nie jest jedną zmianą nazwy (inny dysk, scalanie, sam punkt montowania), kopiuje i kasuje
    /// źródło - przez podłączony w środku dysk kasowałoby pliki po drugiej stronie (~/Serwery/nas). Null = wolno.
    /// </summary>
    static string? MountedRefusal(string src, string dest)
    {
        try
        {
            TreeDelete.RefuseMounted(src);
            return null;
        }
        catch (MountedInsideException ex)
        {
            // Zmiana nazwy w obrębie dysku zabiera montowanie ze sobą. Samego punktu montowania tak przenieść się nie da.
            var mounts = FileSystems.Mounts();
            bool whole = !Directory.Exists(dest) && IsRename(true, src, dest, mounts)
                && mounts.All(m => m.MountPoint != FsEntry.RealPath(src));
            return whole ? null : $"{Path.GetFileName(src)}: {ex.Message}";
        }
    }

    /// <summary>Pytanie przed przeniesieniem: co i gdzie jest podłączone.</summary>
    public static string MountedQuestion(IReadOnlyList<MountedSource> sources) =>
        L.T("W przenoszonym folderze jest podłączony inny dysk albo serwer:") + "\n\n" + Listed(sources.SelectMany(s => s.Points).ToList())
        + "\n\n" + L.T("Przenieść resztę, a podłączony dysk zostawić? Punkt podłączenia i foldery na drodze do niego zostaną w źródle. Na podłączonym dysku nic się nie zmieni.");

    /// <summary>Komunikat po przeniesieniu: czego nie ruszono.</summary>
    public static string LeftMountedText(IReadOnlyList<MountedPoint> left) =>
        L.T("Podłączone dyski pominięto - zostały w źródle razem z folderami na drodze do nich:") + "\n\n" + Listed(left);

    static string Listed(IReadOnlyList<MountedPoint> points) =>
        string.Join("\n", points.Take(10).Select(p => $"• {PathUtil.Printable(p.Path)}  ({p.Description})")) + (points.Count > 10 ? "\n…" : "");

    static string SameItem(string path) => L.T($"{Path.GetFileName(path)}: źródło i cel to to samo (inna ścieżka) - nic nie zrobiono");

    static void Expand(TransferPlan plan, string srcDir, string destDir, CancellationToken ct, int depth, IReadOnlySet<string>? mounts = null)
    {
        bool Holds(string dir) => mounts != null && mounts.Any(m => !PathUtil.SamePath(m, dir) && PathUtil.IsSameOrInside(m, dir));
        if (depth > 64) throw new IOException(L.T("Zbyt głęboka struktura folderów."));
        List<FileSystemInfo> entries;
        try
        {
            var opts = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            entries = new DirectoryInfo(srcDir).EnumerateFileSystemInfos("*", opts).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nieczytelny podfolder: błąd dla niego, reszta idzie dalej.
            plan.Steps.Add(new TransferStep { Source = srcDir, Dest = destDir, IsDirectory = true, Refusal = $"{Path.GetFileName(srcDir)}: {ex.Message}" });
            return;
        }
        // Przy pomijaniu dysków nowe foldery powstają osobno (z prawami źródła), a te na drodze do dysku zostają.
        if (!plan.NewDirs.Any(d => d.Dest == destDir)) plan.DirsToCreate.Add(destDir);
        if (plan.IsMove && !Holds(srcDir)) plan.SourceDirsToRemove.Add(srcDir);

        foreach (var e in entries.OrderBy(e => e is DirectoryInfo))
        {
            ct.ThrowIfCancellationRequested();
            if (!plan.IsMove && e is DirectoryInfo && e.Name.Equals(TreeCopy.DeletedStaging, StringComparison.OrdinalIgnoreCase)) continue;
            var dest = Path.Combine(destDir, e.Name);
            if (mounts?.Contains(e.FullName) == true) continue; // podłączony dysk: nie ruszamy
            if (WinNames.Misread(e.FullName))
            {
                plan.Steps.Add(new TransferStep { Source = e.FullName, Dest = dest, Refusal = WinNames.Refusal(e.FullName) });
                continue;
            }
            try
            {
                var kind = TreeCopy.KindOf(e, plan.KeepLinks);
                switch (kind)
                {
                    case EntryKind.Directory when Holds(e.FullName):
                        AddAround(plan, e.FullName, dest, mounts!, ct, depth + 1);
                        break;
                    case EntryKind.Directory or EntryKind.LinkedDirectory:
                        AddDirectory(plan, e.FullName, dest, ct, depth + 1);
                        break;
                    case EntryKind.Junction or EntryKind.Shim when !(plan.IsMove && PathUtil.SameVolume(e.FullName, dest)):
                        // Ukryty junction zgodności pomijamy po cichu; inny - z wyjaśnieniem. W obrębie dysku przenosi się sam.
                        if (kind == EntryKind.Junction)
                            plan.Steps.Add(new TransferStep
                            {
                                Source = e.FullName,
                                Dest = dest,
                                Refusal = L.T($"{e.Name}: to junction (przekierowanie do innego folderu) - nie skopiowano jego zawartości"),
                            });
                        break;
                    default:
                        AddFile(plan, e.FullName, dest);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && depth < 64)
            {
                plan.Steps.Add(new TransferStep { Source = e.FullName, Dest = dest, Refusal = $"{e.Name}: {ex.Message}" });
            }
        }
    }

    static void AddFile(TransferPlan plan, string src, string dest)
    {
        bool claimed = !plan.Claimed.Add(dest);
        // Linux: dowiązanie na dowiązanie to zwykły konflikt, także gdy prowadzą do folderów: inaczej każde wklejenie
        // dokładało „nazwa (2)”, również po „Pomiń wszystkie”.
        bool links = !OperatingSystem.IsWindows() && FsEntry.LinkTarget(src) != null && FsEntry.LinkTarget(dest) != null;
        if (claimed || Directory.Exists(dest) && !links)
        {
            // Druga taka nazwa w partii albo w celu jest folder: oba, nic nie zastępujemy.
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, AutoKeepBoth = true });
            return;
        }
        if (!FsEntry.Exists(dest))
        {
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest });
            return;
        }
        if (Unsafe(src, dest) is { } refusal)
        {
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, Refusal = refusal });
            return;
        }

        var s = new FileInfo(src);
        var d = new FileInfo(dest);
        // Dowiązanie do folderu nie ma „rozmiaru pliku” (FileInfo.Length rzuca).
        static long Length(FileInfo f) => (f.Attributes & FileAttributes.Directory) != 0 ? 0 : f.Length;
        bool linkOverFile = s.LinkTarget != null && d.LinkTarget == null;
        plan.Steps.Add(new TransferStep
        {
            Source = src,
            Dest = dest,
            IsConflict = true,
            SourceModified = FileDate.Local(s),
            SourceSize = Length(s),
            DestModified = FileDate.Local(d),
            DestSize = Length(d),
            // Domyślnie: zastąp tylko jeśli przenoszony plik jest nowszy (dowiązanie nie zastępuje pliku samo z siebie).
            Choice = !linkOverFile && FileDate.Utc(s) > FileDate.Utc(d) ? ConflictChoice.Replace : ConflictChoice.Skip,
        });
    }

    /// <summary>Dlaczego zastąpienie <paramref name="dest"/> przez <paramref name="src"/> skasowałoby dane; null = wolno.</summary>
    static string? Unsafe(string src, string dest)
    {
        if (FsEntry.Same(src, dest)) return SameItem(src);
        if (FsEntry.LinkLeadsTo(src, dest))
            return L.T($"{Path.GetFileName(src)}: to dowiązanie prowadzi do pliku, który miałoby zastąpić - nic nie zrobiono");
        return null;
    }

    /// <summary>
    /// Przeniesienie w obrębie jednego dysku to zmiana nazwy (natychmiast, bez kopiowania danych). Windows: ten sam
    /// dysk z litery; Linux: to samo urządzenie i punkt montowania folderów (po rozwinięciu dowiązań).
    /// </summary>
    static bool IsRename(bool isMove, string source, string dest, IReadOnlyList<MountEntry>? mounts)
    {
        if (!isMove) return false;
        if (OperatingSystem.IsWindows()) return PathUtil.SameVolume(source, dest);
        var from = Path.GetDirectoryName(source)!;
        var to = Path.GetDirectoryName(dest)!;
        if (FileIdentity.Of(from, follow: true) is { } a && FileIdentity.Of(to, follow: true) is { } b && a.Volume != b.Volume) return false;
        if (mounts == null || mounts.Count == 0) return true;
        return FileSystems.MountOf(FsEntry.RealPath(from), mounts)?.MountPoint == FileSystems.MountOf(FsEntry.RealPath(to), mounts)?.MountPoint;
    }

    /// <summary>
    /// Plik tymczasowy przechodzi do celu przez zmianę nazwy; zwraca jego rozmiar. Null: trzeba skopiować (w celu jest
    /// podłączony inny dysk, w folderze z archiwum nie wolno nic zmieniać).
    /// </summary>
    static long? TakeOver(string source, string dest, bool overwrite, Func<string, Action?>? putAway)
    {
        WinNames.Check(dest);
        try
        {
            if (FsEntry.LinkTarget(source) != null) return null;
            var size = new FileInfo(source).Length;
            return TreeCopy.TryRename(source, dest, overwrite, putAway) ? size : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static bool Skips(TransferStep s) => s.Already == null && s.IsConflict && s.Choice == ConflictChoice.Skip;

    /// <summary>
    /// Ile danych i elementów (plików; przeniesienie w obrębie dysku = jeden element) zrobi plan - po wyborach
    /// w oknie konfliktów. Foldery są liczone w głąb, więc przy dużych drzewach trwa to chwilę (w tle).
    /// </summary>
    public static TransferSize Measure(TransferPlan plan, CancellationToken ct)
    {
        var mounts = OperatingSystem.IsWindows() ? null : FileSystems.Mounts();
        long bytes = 0;
        int items = 0;
        var seen = new HashSet<(ulong, ulong, ulong)>(); // foldery na drodze w głąb (dowiązania w kółko na Windows)
        var opts = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        void Count(FileSystemInfo info, int depth)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var kind = TreeCopy.KindOf(info, plan.KeepLinks);
                if (kind == EntryKind.File)
                {
                    items++;
                    bytes += ((FileInfo)info).Length;
                }
                else if (info is DirectoryInfo dir && depth <= 64 && (kind is EntryKind.Directory or EntryKind.LinkedDirectory || depth == 0 && kind == EntryKind.Junction))
                {
                    var id = FileIdentity.Of(dir.FullName, follow: true)?.Key;
                    if (id is { } k && !seen.Add(k)) return;
                    foreach (var child in dir.EnumerateFileSystemInfos("*", opts)) Count(child, depth + 1);
                    if (id is { } done) seen.Remove(done);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (var s in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();
            if (Skips(s) || s.Refusal != null) continue;
            if (s.Already != null || IsRename(plan.IsMove, s.Source, s.Dest, mounts)) items++;
            else Count(TreeCopy.Info(s.Source), 0);
        }
        return new TransferSize(bytes, items);
    }

    /// <summary>Tak mało, że nie ma po co czekać w kolejce.</summary>
    public static bool IsSmall(long bytes, int items) => bytes <= 64L << 20 && items <= 500;

    /// <summary>Gotowe w chwilę mimo rozmiaru: zmiana nazwy w obrębie dysku albo klon na btrfs.</summary>
    public static bool IsInstant(TransferPlan plan)
    {
        var work = plan.Steps.Where(s => !Skips(s) && s.Refusal == null && s.Already == null).ToList();
        var mounts = OperatingSystem.IsWindows() ? null : FileSystems.Mounts();
        if ((plan.IsMove || plan.TakesSource) && work.All(s => IsRename(true, s.Source, s.Dest, mounts))) return true;
        return PhysicalDisks.CanClone(work.Select(s => Path.GetDirectoryName(s.Source)!).Distinct(), plan.TargetDir);
    }

    /// <summary>Dyski, na których pracuje plan (<see cref="OperationQueue"/>).</summary>
    public static IReadOnlySet<string> DisksOf(TransferPlan plan) =>
        PhysicalDisks.Limiting(plan.Steps.Select(s => Path.GetDirectoryName(s.Source)!).Distinct().Append(plan.TargetDir));

    /// <summary>
    /// Wykonuje plan. <paramref name="progress"/> jak w synchronizacji: bajty, elementy, bieżący plik „Z / Do”
    /// (najwyżej co 100 ms); <paramref name="size"/> z <see cref="Measure"/>. Przerwanie: skończone kroki zostają,
    /// przerwany plik nie zostawia śladu (kopia przez plik tymczasowy), przerwany folder - to, co zdążył.
    /// </summary>
    /// <param name="checkpoint">Wołane co kawałek danych i przed każdym krokiem: tu operacja stoi, gdy jest wstrzymana.</param>
    /// <param name="journal">Dziennik do dokończenia po awarii; zamyka go ten, kto go założył.</param>
    public static TransferResult Execute(TransferPlan plan, IProgress<SyncProgress>? progress, CancellationToken ct, TransferSize? size = null,
        Action? checkpoint = null, TransferJournal? journal = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var mounts = OperatingSystem.IsWindows() ? null : FileSystems.Mounts();
        var errors = new List<string>();
        var completed = new List<TransferDone>();
        int done = 0, skipped = 0, lostExecute = 0, lostAttributes = 0, denied = 0;
        bool cancelled = false;
        long bytesTotal = size?.Bytes ?? 0, bytesDone = 0;
        int itemsTotal = size?.Items ?? plan.Steps.Count, itemsDone = 0;
        string current = "", target = "";
        var lastReport = System.Diagnostics.Stopwatch.StartNew();
        void Report(bool force = false)
        {
            if (progress == null || !force && lastReport.ElapsedMilliseconds < 100) return;
            lastReport.Restart();
            progress.Report(new SyncProgress(bytesDone, Math.Max(bytesTotal, bytesDone), itemsDone, Math.Max(itemsTotal, itemsDone), current, target));
        }
        void Complete(TransferDone step)
        {
            completed.Add(step);
            journal?.Step(step);
        }
        using var originals = new RemovalAfterWrite(errors, ct, confirm: plan.IsMove && !plan.TemporarySource, onWriteError: () => journal?.WriteFailed());
        // Zastępowany plik idzie do kosza dopiero, gdy nowy jest gotowy. Oddaje drogę powrotu, gdyby podmiana się nie udała.
        TrashItem? kept = null;
        Action? PutAway(string path)
        {
            if (!FsEntry.Exists(path)) return null;
            try { kept = plan.Trash!.Put(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var text = L.T($"nie zastąpiono, bo starej wersji nie dało się przenieść do kosza ({ex.Message})");
                throw ex is UnauthorizedAccessException ? new UnauthorizedAccessException(text, ex) : new IOException(text, ex);
            }
            var item = kept;
            return () =>
            {
                plan.Trash.Restore(item);
                kept = null;
            };
        }
        Func<string, Action?>? putAway = null; // null: bieżący krok niczego do kosza nie odkłada
        void CopyOne(string src, string dst, bool overwrite)
        {
            current = src;
            target = dst;
            Report(true);
            long before = bytesDone;
            if (plan.TakesSource && TakeOver(src, dst, overwrite, putAway) is { } size)
            {
                bytesDone += size;
                itemsDone++;
                Report();
                checkpoint?.Invoke();
                return;
            }
            var loss = FileCopy.CopySafe(src, dst, overwrite, n =>
            {
                bytesDone = before + n;
                Report();
                checkpoint?.Invoke();
            }, ct, clone: true, journal, putAway);
            if (plan.VerifyCopies && !SameOnDisk(src, dst, ct))
            {
                TreeCopy.DeleteEntry(dst);
                throw new IOException(L.T("kopia różni się od oryginału, usunięto ją (oryginał został)"));
            }
            if (loss.HasFlag(CopyLoss.Execute)) lostExecute++;
            if (loss.HasFlag(CopyLoss.Attributes)) lostAttributes++;
            itemsDone++;
            Report();
            originals.Wrote(dst, bytesDone - before);
        }

        // Foldery na drodze do pomijanych dysków: od razu z prawami źródła (prywatny nie może być czytelny dla innych).
        var wanted = plan.NewDirs.Select(d => MergedFolder.Of(d.Source) is { } of
            ? of with { Path = d.Dest, Mode = of.Mode == null ? null : CopyMode.ForNewFolder(d.Source, d.Dest) } : null).OfType<MergedFolder>().ToList();
        var made = Recreate(wanted, errors);
        var madeHere = made.Select(f => f.Path).ToHashSet(StringComparer.Ordinal); // Porządki tworzą nieraz dziesiątki tysięcy folderów
        foreach (var d in plan.NewDirs.Where(d => madeHere.Contains(d.Dest)).OrderBy(d => d.Dest.Length)) CopyOwner.Apply(d.Source, d.Dest);
        if (plan.IsResumed) made.AddRange(wanted.Except(made).Where(f => Directory.Exists(f.Path)).ToList());
        if (journal != null)
            foreach (var d in plan.NewDirs) journal.Item(new CreatedItem(d.Dest, d.Source, true, null, default));
        var left = plan.LeaveMounted ? plan.Mounted.SelectMany(m => m.Points).ToList() : new List<MountedPoint>();
        string? RootOf(string source) => plan.LeaveMounted
            ? plan.Mounted.FirstOrDefault(m => PathUtil.IsSameOrInside(source, m.Source))?.Source
            : null;

        foreach (var d in plan.DirsToCreate)
        {
            try
            {
                bool isNew = !Directory.Exists(d);
                Directory.CreateDirectory(d);
                if (isNew) CopyOwner.Apply(plan.TargetDir, d);
            }
            catch (Exception ex)
            {
                if (ex is UnauthorizedAccessException) denied++;
                errors.Add($"{Path.GetFileName(d)}: {ex.Message}");
            }
        }

        // Tożsamości źródeł: nic, co sama operacja przenosi albo kopiuje, nie może zostać po drodze zastąpione.
        HashSet<(ulong, ulong, ulong)>? sourceIds = null;
        bool IsAlsoSource(string path)
        {
            sourceIds ??= plan.Steps.Select(x => FileIdentity.Of(x.Source, false)?.Key).OfType<(ulong, ulong, ulong)>().ToHashSet();
            return FileIdentity.Of(path, false) is { } id && sourceIds.Contains(id.Key);
        }
        var probed = new Dictionary<(string, string), bool>();
        bool SameFolder(string a, string b)
        {
            if (!probed.TryGetValue((a, b), out var same)) probed[(a, b)] = same = FsEntry.SameFolderByProbe(a, b);
            return same;
        }

        // Prawa i daty folderów źródłowych, zanim przenoszenie zawartości zmieni im daty.
        // Folder, do którego ta operacja sama coś scala (przeniesienie w górę, do imiennika rodzica), nie jest do usunięcia.
        var destinations = plan.DirsToCreate.ToHashSet(PathUtil.Comparer);
        var merged = plan.IsMove
            ? plan.SourceDirsToRemove.Where(d => !destinations.Contains(d)).Select(MergedFolder.Of).OfType<MergedFolder>().ToList()
            : new List<MergedFolder>();

        // Nazwy zajęte w trakcie tej operacji, np. „x (2)” nadane wcześniej - późniejszy „x (2)” dostaje kolejną.
        var taken = new HashSet<string>(PathUtil.Comparer);
        var written = new FsEntry.Written();
        void Finish(TreeCopy copy, TransferStep s, string dest, bool replaced, TrashItem? old, bool finished)
        {
            // Także po przerwaniu: to, co powstało, można cofnąć. Kopia folderu z błędami to nadal skopiowany
            // element (czego brakuje, mówi lista błędów); przeniesiony jest tylko ten, którego w źródle już nie ma.
            if (finished || !plan.IsMove && !ct.IsCancellationRequested && copy.Created.Count > 0) done++;
            lostAttributes += copy.LostAttributes;
            denied += copy.Denied;
            if (copy.Created.Count > 0)
                Complete(new TransferDone(s.Source, dest, s.IsDirectory, replaced)
                {
                    Created = copy.Created,
                    Replaced = old,
                    SourceKept = plan.IsMove && !finished,
                    Incomplete = !finished,
                    TemporarySource = plan.TemporarySource,
                    MountedRoot = RootOf(s.Source),
                });
        }
        foreach (var s in plan.Steps)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            var dest = s.Dest;
            (kept, putAway) = (null, null);
            try
            {
                checkpoint?.Invoke();
                if (s.Refusal != null)
                {
                    errors.Add(s.Refusal);
                    continue;
                }
                if (Skips(s))
                {
                    skipped++;
                    continue;
                }
                // Dysk podłączony już po planie (w czasie pytań albo kopiowania): pod tą ścieżką jest teraz on.
                if (plan.IsMove && MountedDisks.Appeared(plan.MountsBefore, s.Source) is { } appeared)
                {
                    errors.Add($"{Path.GetFileName(s.Source)}: {new MountedInsideException(appeared).Message}");
                    continue;
                }

                bool overwrite = false, replaced = false;
                if (s.Already is { } ours)
                {
                    current = s.Source;
                    target = dest = ours.Path;
                    Report();
                    originals.Before(dest);
                    if (SourceAsCopied(s, ours, ct))
                    {
                        written.Add(dest);
                        taken.Add(dest);
                        itemsDone++;
                        journal?.Item(ours);
                        var step = new TransferDone(s.Source, dest, false, s.Replaced) { Created = [ours] };
                        if (plan.IsMove) originals.Later(s.Source, saved =>
                        {
                            try
                            {
                                var id = FileIdentity.Of(s.Source, follow: false);
                                if (saved) TreeCopy.DeleteEntry(s.Source);
                                if (saved && id is { Links: > 1 } shared) originals.Unlinked.Add(shared.Key);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                if (ex is UnauthorizedAccessException) denied++;
                                errors.Add($"{Path.GetFileName(s.Source)}: {ex.Message}");
                                saved = false;
                            }
                            if (saved) done++;
                            Complete(step with { SourceKept = !saved, Incomplete = !saved });
                        });
                        else
                        {
                            done++;
                            Complete(step);
                        }
                        originals.RemoveIfDue();
                        if (originals.Failed) break;
                        continue;
                    }
                    // Oryginał zmienił się po przerwaniu: jeszcze raz, na miejsce naszej własnej kopii.
                    overwrite = true;
                    replaced = s.Replaced;
                }
                // Pod nazwą celu leży już to, co zapisał wcześniejszy krok (inna pisownia albo inna droga): oba zostają,
                // także przy „Zastąp” - wybór dotyczył pliku, który był tam przed operacją.
                else if (s.AutoKeepBoth || (s.IsConflict && s.Choice == ConflictChoice.KeepBoth) || !s.IsConflict && taken.Contains(dest) || written.Occupies(dest))
                {
                    if (FsEntry.Exists(dest)) dest = PathUtil.UniqueName(dest, s.IsDirectory);
                }
                else if (s.IsConflict)
                {
                    overwrite = replaced = true;
                    if (plan is { KeepReplaced: true, Trash: not null }) putAway = PutAway;
                    // Sprawdzane jeszcze raz tuż przed zastąpieniem (od planu minęło okno konfliktów).
                    var refusal = !FsEntry.Exists(dest) ? null : Unsafe(s.Source, dest)
                        ?? (IsAlsoSource(dest) ? L.T($"{Path.GetFileName(dest)}: ten plik jest też źródłem w tej operacji - nie zastąpiono go") : null);
                    // Udział sieciowy na własny dysk, drugi montaż: identyfikatory różne, a to ten sam wpis.
                    if (refusal == null && PathUtil.SamePath(Path.GetFileName(s.Source), Path.GetFileName(dest))
                        && !IsRename(plan.IsMove, s.Source, dest, mounts) && SameFolder(Path.GetDirectoryName(s.Source)!, Path.GetDirectoryName(dest)!))
                        refusal = SameItem(s.Source);
                    if (refusal != null)
                    {
                        errors.Add(refusal);
                        continue;
                    }
                }

                taken.Add(dest);

                if (IsRename(plan.IsMove, s.Source, dest, mounts))
                {
                    current = s.Source;
                    target = dest;
                    Report();
                    if (TreeCopy.TryRename(s.Source, dest, overwrite, putAway))
                    {
                        written.Add(dest);
                        itemsDone++;
                        done++;
                        Complete(new TransferDone(s.Source, dest, s.IsDirectory, replaced) { Replaced = kept, MountedRoot = RootOf(s.Source) });
                        continue;
                    }
                }

                originals.Before(dest);
                var copy = new TreeCopy(CopyOne, errors, originals.Token, plan.IsMove, keepLinks: plan.KeepLinks, onCreated: journal == null ? null : journal.Item, putAway: putAway);
                bool copied = false;
                try
                {
                    copy.Run(s.Source, dest, overwrite);
                    copied = true;
                }
                finally
                {
                    foreach (var item in copy.Created) written.Add(item.Path);
                    var old = kept; // oryginał znika później, już w czasie następnych kroków
                    if (copied && plan.IsMove) originals.Later(s.Source, saved =>
                    {
                        bool finished = saved && copy.RemoveSources(originals.Unlinked);
                        if (saved && !finished && s.IsDirectory)
                            errors.Add(L.T($"{Path.GetFileName(s.Source)}: nie wszystko udało się przenieść - to, czego brakuje w celu, zostało w źródle"));
                        Finish(copy, s, dest, replaced, old, finished);
                    });
                    else Finish(copy, s, dest, replaced, old, finished: copied && copy.Complete);
                }
                originals.RemoveIfDue();
                if (originals.Failed) break;
            }
            catch (OperationCanceledException) when (originals.Failed) { break; }
            catch (OperationCanceledException)
            {
                cancelled = true;
                if (s.IsDirectory && Directory.Exists(dest))
                    errors.Add(L.T($"{Path.GetFileName(s.Source)}: przerwano w trakcie - folder „{Path.GetFileName(dest)}” nie jest cały"));
                break;
            }
            catch (Exception ex)
            {
                if (ex is UnauthorizedAccessException) denied++;
                errors.Add($"{Path.GetFileName(s.Source)}: {ex.Message}");
            }
        }
        originals.RemoveNow();
        current = target = "";
        Report(true);

        // Po scaleniu folderów: usuń puste foldery źródłowe (od najgłębszych).
        var removed = RemoveEmptied(merged, errors);
        if (removed.Count > 0)
            Complete(new TransferDone(removed[^1].Path, plan.TargetDir, true, false) { RemovedFolders = removed });
        RestoreMetadata(made);
        if (made.Count > 0)
            completed.Add(new TransferDone(plan.Mounted.Count > 0 ? plan.Mounted[0].Source : made[0].Path, made[0].Path, true, false) { CreatedFolders = made });

        return new TransferResult(done, skipped, errors)
        {
            Left = left,
            Completed = completed,
            Cancelled = cancelled,
            Denied = denied,
            Bytes = bytesDone,
            Duration = sw.Elapsed,
            Items = itemsDone,
            ItemsTotal = Math.Max(itemsTotal, itemsDone),
            LostExecute = lostExecute,
            LostAttributes = lostAttributes,
        };
    }

    /// <summary>Dokańczanie: czy oryginał jest wciąż ten, z którego powstała kopia (a w razie wątpliwości, czy kopia jest cała).</summary>
    static bool SourceAsCopied(TransferStep step, CreatedItem copy, CancellationToken ct)
    {
        if (copy.LinkTarget != null) return FsEntry.LinkTarget(step.Source) == copy.LinkTarget;
        if (copy.Original is not { } was || FileStamp.Of(step.Source) is not { } now || !was.Unchanged(now)) return false;
        return !step.Verify || SameOnDisk(step.Source, copy.Path, ct);
    }

    /// <summary>
    /// Usuwa opróżnione foldery źródłowe, od najgłębszych. Folder, w którym coś zostało (błąd, „Pomiń”), zostaje po
    /// cichu; pusty, którego nie da się usunąć, to błąd - inaczej „przeniesiony” folder zostawałby bez słowa.
    /// </summary>
    static List<MergedFolder> RemoveEmptied(IEnumerable<MergedFolder> folders, List<string> errors)
    {
        var removed = new List<MergedFolder>();
        foreach (var folder in folders.OrderByDescending(f => f.Path.Length))
        {
            try
            {
                if (!Directory.Exists(folder.Path) || Directory.EnumerateFileSystemEntries(folder.Path).Any()) continue;
                if (OperatingSystem.IsWindows()) TreeCopy.DeleteEntry(folder.Path);
                else Directory.Delete(folder.Path);
                removed.Add(folder);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(folder.Path)}: {ex.Message}");
            }
        }
        return removed;
    }

    /// <summary>Tworzy usunięte foldery (od najpłytszych), na razie z prawem zapisu. Zwraca utworzone.</summary>
    static List<MergedFolder> Recreate(IEnumerable<MergedFolder> folders, List<string> errors)
    {
        var made = new List<MergedFolder>();
        foreach (var folder in folders.OrderBy(f => f.Path.Length))
        {
            try
            {
                if (Directory.Exists(folder.Path)) continue;
                if (!OperatingSystem.IsWindows() && folder.Mode is { } mode)
                    Directory.CreateDirectory(folder.Path, mode | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                else Directory.CreateDirectory(folder.Path);
                made.Add(folder);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(folder.Path)}: {ex.Message}");
            }
        }
        return made;
    }

    /// <summary>Dawne prawa i daty odtworzonych folderów - na końcu, gdy zawartość jest już z powrotem.</summary>
    static void RestoreMetadata(IEnumerable<MergedFolder> folders)
    {
        foreach (var folder in folders.OrderByDescending(f => f.Path.Length))
        {
            try
            {
                if (folder.Attributes.Count > 0) UnixAttributes.WriteUser(folder.Path, folder.Attributes);
                if (folder.Modified != default) Directory.SetLastWriteTimeUtc(folder.Path, folder.Modified);
                if (!OperatingSystem.IsWindows() && folder.Mode is { } mode) File.SetUnixFileMode(folder.Path, mode);
                if (folder.Attributes.Count > 0) UnixAttributes.WriteAcl(folder.Path, folder.Attributes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Cofa przeniesienie albo kopiowanie. Przeniesione elementy wracają na stare miejsce. Z kopii znika tylko to, co
    /// operacja sama utworzyła i czego nikt od tamtej pory nie zmienił, a oryginał istnieje w tej samej postaci - reszta zostaje
    /// (<see cref="TransferResult.Kept"/>). Zastąpiony plik wraca z kosza. Gdy go tam nie ma, kopia, która zajęła jego
    /// miejsce, zostaje: jej usunięcie niczego by nie przywróciło.
    /// </summary>
    public static TransferResult Undo(bool wasMove, IReadOnlyList<TransferDone> steps, ReplacedTrash? trash = null)
    {
        int restored = 0;
        bool Returns(TransferDone s) => s.Replaced is { } old && trash?.Holds(old) == true;
        void PutBack(TransferDone s, List<string> errors)
        {
            if (!Returns(s)) return;
            try
            {
                trash!.Restore(s.Replaced!);
                restored++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(L.T($"{s.Replaced!.Name}: starej wersji nie udało się przywrócić, dalej jest w koszu ({ex.Message})"));
            }
        }
        var errors = new List<string>();
        var reverted = new List<TransferDone?>(); // null: krok, którego nie udało się cofnąć
        var mounts = OperatingSystem.IsWindows() ? null : FileSystems.Mounts();
        int done = 0, skipped = 0, kept = 0;
        // Foldery usunięte po scaleniu wracają najpierw, żeby było dokąd przenosić.
        var recreated = Recreate(steps.SelectMany(s => s.RemovedFolders), errors);
        var emptied = new List<TransferDone>();
        using var originals = new RemovalAfterWrite(errors, CancellationToken.None, confirm: true);
        foreach (var s in steps.Reverse())
        {
            if (originals.Failed) break;
            var name = Path.GetFileName(s.Dest);
            try
            {
                if (s.RemovedFolders.Count > 0)
                {
                    reverted.Add(s);
                    continue;
                }
                if (s.CreatedFolders.Count > 0) // usuwane na końcu, gdy zawartość wróci
                {
                    emptied.Add(s);
                    continue;
                }
                if (s.MountedRoot != null && MountedDisks.Below(s.MountedRoot, s.Source) is { } disk)
                {
                    errors.Add($"{name}: {new MountedInsideException(disk).Message}");
                    continue;
                }
                if (s.IsDirectory) originals.RemoveInside(s.Dest);
                if (!FsEntry.Exists(s.Dest))
                {
                    errors.Add(L.T($"{name}: już go nie ma w miejscu docelowym"));
                    continue;
                }
                if (wasMove && !s.SourceKept)
                {
                    originals.RemoveInside(s.Source);
                    if (originals.Failed) break;
                    if (FsEntry.Exists(s.Source))
                    {
                        errors.Add(L.T($"{name}: w pierwotnym miejscu jest już element o tej nazwie"));
                        continue;
                    }
                    if (Path.GetDirectoryName(s.Source) is { } parent) Directory.CreateDirectory(parent);
                    if (!IsRename(true, s.Dest, s.Source, mounts) || !TreeCopy.TryRename(s.Dest, s.Source, overwrite: false))
                    {
                        int place = reverted.Count;
                        reverted.Add(null);
                        MoveAcross(s.Dest, s.Source, originals, errors, (copy, finished) =>
                        {
                            if (finished)
                            {
                                PutBack(s, errors);
                                if (s.Replaced == null) reverted[place] = s;
                                done++;
                            }
                            // Niepewne kopie na starym miejscu nie pozwoliłyby cofnąć jeszcze raz, gdy dysk będzie sprawny.
                            else if (originals.Failed)
                                RemoveCreated(new TransferDone(s.Dest, s.Source, s.IsDirectory, false) { Created = copy.Created }, errors);
                        });
                        originals.RemoveIfDue();
                        continue;
                    }
                    PutBack(s, errors);
                    if (s.Replaced == null) reverted.Add(s); // ponowienie niczego nie zastępuje
                }
                else
                {
                    if (s.Overwrote && !Returns(s) || !s.TemporarySource && !FsEntry.Exists(s.Source))
                    {
                        skipped++;
                        continue;
                    }
                    var (removed, left) = RemoveCreated(s, errors);
                    kept += left;
                    if (removed == 0) continue;
                    PutBack(s, errors);
                    if (!s.TemporarySource && s.Replaced == null) reverted.Add(s with { Partial = left > 0 });
                }
                done++;
            }
            catch (OperationCanceledException) when (originals.Failed) { }
            catch (Exception ex)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }
        originals.RemoveNow();
        RestoreMetadata(recreated);
        foreach (var s in emptied)
        {
            RemoveEmptied(s.CreatedFolders, errors);
            reverted.Add(s);
        }
        reverted.Reverse();
        return new TransferResult(done, skipped, errors) { Completed = reverted.OfType<TransferDone>().ToList(), Kept = kept, Restored = restored };
    }

    /// <summary>
    /// Czy kopia jest jedynym egzemplarzem: oryginału nie ma albo jego ścieżka prowadzi teraz do samej kopii.
    /// </summary>
    static bool OriginalGone(CreatedItem item) =>
        !FsEntry.Exists(item.Source) || FsEntry.Same(item.Source, item.Path)
        || item.LinkTarget == null && FsEntry.LinkLeadsTo(item.Source, item.Path);

    /// <summary>
    /// Oryginał ma już inną treść niż skopiowana: kopia to jedyny egzemplarz dawnej wersji, więc Cofnij jej nie
    /// usuwa. Znacznik rozstrzyga szybko; gdy się różni (także po samej zmianie praw czy nazw), decyduje treść.
    /// </summary>
    static bool OriginalChanged(CreatedItem item)
    {
        if (item.LinkTarget != null) return FsEntry.LinkTarget(item.Source) != item.LinkTarget;
        // Brak znacznika (Windows: pod nazwą oryginału jest teraz folder) to nie „bez zmian” - też decyduje treść.
        if (item.Original is { } was && FileStamp.Of(item.Source) is { } now && was.Unchanged(now)) return false;
        return !SameContent(item.Source, item.Path);
    }

    /// <summary>Jak <see cref="SameContent"/>, ale kopię czyta z dysku, a nie z pamięci, w której właśnie była.</summary>
    static bool SameOnDisk(string source, string copy, CancellationToken ct)
    {
        // Dowiązanie skopiowane jako dowiązanie nie ma własnej treści.
        if (FsEntry.LinkTarget(copy) != null) return true;
        return UnixCopy.ForgetCached(copy) && SameContent(source, copy, ct);
    }

    /// <summary>Czy oba zwykłe pliki mają te same bajty; gdy nie da się sprawdzić - nie.</summary>
    internal static bool SameContent(string a, string b, CancellationToken ct = default)
    {
        // Potok albo urządzenie pod nazwą oryginału: otwarcie czekałoby bez końca.
        if (UnixNative.Supported && UnixNative.Stat(a, follow: true, out var st) && !st.IsRegular) return false;
        try
        {
            using var x = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (x.Length != y.Length) return false;
            var first = new byte[1 << 16];
            var second = new byte[1 << 16];
            int n;
            while ((n = x.ReadAtLeast(first, first.Length, throwOnEndOfStream: false)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (y.ReadAtLeast(second.AsSpan(0, n), n, throwOnEndOfStream: false) != n || !first.AsSpan(0, n).SequenceEqual(second.AsSpan(0, n))) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool Unchanged(CreatedItem item, FileStamp now) =>
        item.LinkTarget != null
            ? FsEntry.LinkTarget(item.Path) == item.LinkTarget
            : FsEntry.LinkTarget(item.Path) == null && !Directory.Exists(item.Path) && item.Stamp.Unchanged(now);

    /// <summary>Usuwa z kopii to, co niezmienione. Zwraca liczbę usuniętych i tych, które zostały.</summary>
    static (int Removed, int Kept) RemoveCreated(TransferDone step, List<string> errors)
    {
        int removed = 0;
        var ours = step.Created.Where(c => c.IsDirectory).Select(c => c.Path).ToHashSet(PathUtil.Comparer);
        var relocked = new Dictionary<string, UnixFileMode>();
        // Kopia folderu tylko do odczytu też jest tylko do odczytu - na czas usuwania dodajemy prawo zapisu.
        void Unlock(string? dir)
        {
            if (OperatingSystem.IsWindows() || dir == null || relocked.ContainsKey(dir) || !ours.Contains(dir)) return;
            var mode = File.GetUnixFileMode(dir);
            if ((mode & UnixFileMode.UserWrite) != 0) return;
            File.SetUnixFileMode(dir, mode | UnixFileMode.UserWrite);
            relocked[dir] = mode;
        }

        // Od końca: zawartość przed folderem.
        foreach (var item in step.Created.Reverse())
        {
            try
            {
                if (item.IsDirectory)
                {
                    if (!Directory.Exists(item.Path) || FsEntry.LinkTarget(item.Path) != null) continue;
                    if (Directory.EnumerateFileSystemEntries(item.Path).Any()) continue;
                    Unlock(Path.GetDirectoryName(item.Path));
                    Directory.Delete(item.Path, recursive: false);
                }
                else
                {
                    if (FileStamp.Of(item.Path) is not { } now) continue;
                    if (!step.TemporarySource && (OriginalGone(item) || OriginalChanged(item)) || !Unchanged(item, now)) continue;
                    Unlock(Path.GetDirectoryName(item.Path));
                    TreeCopy.DeleteEntry(item.Path);
                }
                removed++;
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(item.Path)}: {ex.Message}");
            }
        }
        foreach (var (dir, mode) in relocked)
        {
            try { if (Directory.Exists(dir)) File.SetUnixFileMode(dir, mode); } catch { }
        }

        if (!FsEntry.Exists(step.Dest)) return (removed, 0);
        if (!step.IsDirectory) return (removed, 1);
        var all = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true };
        // Folder dodany przez użytkownika liczy się raz; w naszych folderach liczymy to, co w środku.
        int Left(string dir) => new DirectoryInfo(dir).EnumerateFileSystemInfos("*", all)
            .Sum(e => e is DirectoryInfo && e.LinkTarget == null && ours.Contains(e.FullName) ? Left(e.FullName) : 1);
        int left = 0;
        try { left = Left(step.Dest); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (removed, left);
    }

    /// <summary>
    /// Ponawia cofnięte przeniesienie albo kopiowanie (Ctrl+Y): te same kroki jeszcze raz. Krok, którego cel
    /// jest już zajęty albo źródła nie ma, jest pomijany - ponowienie niczego nie zastępuje.
    /// </summary>
    public static TransferResult Redo(bool isMove, IReadOnlyList<TransferDone> steps)
    {
        var errors = new List<string>();
        var completed = new List<TransferDone?>(); // null: krok, po którym nic nie powstało
        var mounts = OperatingSystem.IsWindows() ? null : FileSystems.Mounts();
        int done = 0, skipped = 0;
        var made = Recreate(steps.SelectMany(s => s.CreatedFolders), errors);
        using var originals = new RemovalAfterWrite(errors, CancellationToken.None, confirm: true);
        foreach (var s in steps)
        {
            if (originals.Failed) break;
            var name = Path.GetFileName(s.Source);
            try
            {
                if (s.CreatedFolders.Count > 0)
                {
                    completed.Add(s);
                    continue;
                }
                if (s.MountedRoot != null && MountedDisks.Below(s.MountedRoot, s.Source) is { } disk)
                {
                    errors.Add($"{name}: {new MountedInsideException(disk).Message}");
                    continue;
                }
                if (s.RemovedFolders.Count > 0)
                {
                    originals.RemoveNow();
                    var removed = RemoveEmptied(s.RemovedFolders, errors);
                    if (removed.Count > 0) completed.Add(s with { RemovedFolders = removed });
                    continue;
                }
                if (s.IsDirectory) originals.RemoveInside(s.Source);
                if (!FsEntry.Exists(s.Source))
                {
                    errors.Add(L.T($"{name}: już go nie ma w pierwotnym miejscu"));
                    continue;
                }
                // Częściowo cofnięta kopia folderu: uzupełniamy brakujące, nic istniejącego nie ruszając.
                originals.RemoveInside(s.Dest);
                if (originals.Failed) break;
                bool fill = s.Partial && s.IsDirectory && Directory.Exists(s.Dest) && FsEntry.LinkTarget(s.Dest) == null;
                if (!fill && FsEntry.Exists(s.Dest))
                {
                    skipped++;
                    continue;
                }
                if (Path.GetDirectoryName(s.Dest) is { } parent) Directory.CreateDirectory(parent);
                if (!fill && IsRename(isMove, s.Source, s.Dest, mounts) && TreeCopy.TryRename(s.Source, s.Dest, overwrite: false))
                {
                    completed.Add(new TransferDone(s.Source, s.Dest, s.IsDirectory, false) { MountedRoot = s.MountedRoot });
                    done++;
                    continue;
                }
                void Finish(TreeCopy copy, int place, bool finished)
                {
                    if (finished) done++;
                    if (copy.Created.Count > 0)
                        completed[place] = new TransferDone(s.Source, s.Dest, s.IsDirectory, false) { Created = copy.Created, SourceKept = isMove && !finished, MountedRoot = s.MountedRoot };
                }
                int place = completed.Count;
                completed.Add(null);
                if (isMove && !fill)
                {
                    MoveAcross(s.Source, s.Dest, originals, errors, (copy, finished) => Finish(copy, place, finished));
                    originals.RemoveIfDue();
                    continue;
                }
                var copy = new TreeCopy(PlainCopy, errors, CancellationToken.None, move: false, fill);
                bool copied = false;
                try
                {
                    copy.Run(s.Source, s.Dest, overwrite: false);
                    copied = true;
                }
                finally { Finish(copy, place, copied && copy.Complete); }
            }
            catch (OperationCanceledException) when (originals.Failed) { }
            catch (Exception ex)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }
        originals.RemoveNow();
        RestoreMetadata(made);
        return new TransferResult(done, skipped, errors) { Completed = completed.OfType<TransferDone>().ToList() };
    }

    /// <summary>Kopia pliku bez okna postępu (cofanie, ponawianie).</summary>
    static void PlainCopy(string src, string dst, bool overwrite) =>
        FileCopy.CopySafe(src, dst, overwrite, _ => { }, CancellationToken.None, clone: true);

    /// <summary>
    /// Przeniesienie na inny dysk przy cofaniu i ponawianiu. <paramref name="after"/> dostaje true, gdy oryginał zniknął;
    /// woła się dopiero po zapisie kopii na dysk (<see cref="RemovalAfterWrite"/>). Błędy pojedynczych plików są na liście.
    /// </summary>
    static void MoveAcross(string from, string to, RemovalAfterWrite originals, List<string> errors, Action<TreeCopy, bool> after)
    {
        originals.Before(to);
        var copy = new TreeCopy((src, dst, overwrite) =>
        {
            long bytes = 0;
            FileCopy.CopySafe(src, dst, overwrite, n => bytes = n, CancellationToken.None, clone: true);
            originals.Wrote(dst, bytes);
        }, errors, originals.Token, move: true);
        bool copied = false;
        try
        {
            copy.Run(from, to, overwrite: false);
            copied = true;
        }
        finally
        {
            if (!copied) after(copy, false);
        }
        originals.Later(from, saved => after(copy, saved && copy.RemoveSources(originals.Unlinked)));
    }
}
