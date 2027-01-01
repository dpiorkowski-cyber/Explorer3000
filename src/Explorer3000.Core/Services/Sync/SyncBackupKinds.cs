using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// E6: kopia maszyny wirtualnej libvirt - tylko wyłączonej (<c>virsh domstate</c> = shut off; działającej nie
/// kopiujemy, bo obraz dysku byłby niespójny). Do <c>&lt;cel&gt;/&lt;maszyna&gt;/&lt;czas&gt;/</c> trafia definicja
/// (<c>virsh dumpxml --inactive</c>), dyski plikowe i NVRAM, kopiowane z zachowaniem dziur (<c>cp --sparse=always</c>).
/// Folder powstaje jako „.czesciowa” i dostaje nazwę dopiero po udanej kopii. Potem retencja 7/4/6.
/// </summary>
public static partial class LibvirtBackup
{
    public const string PartialSuffix = ".czesciowa";

    /// <summary>Jak często i jak długo czekać, aż maszyna zatrzymywana poleceniem „przed” się wyłączy (testy skracają).</summary>
    internal static TimeSpan ShutdownPoll = TimeSpan.FromSeconds(1);
    internal static Func<SyncHook, TimeSpan> ShutdownLimit = h => TimeSpan.FromMinutes(h.TimeoutMinutes);

    public static void Run(SyncJob job, SyncResult result, CancellationToken ct, IProgress<string>? progress)
    {
        var b = job.Backup!;
        string virsh = ExternalTool.Exe("virsh"), dom = b.Source.Trim(), conn = string.IsNullOrWhiteSpace(b.Connection) ? SyncBackupSettings.DefaultLibvirtConnection : b.Connection.Trim();
        string[] V(params string[] a) => new[] { "-c", conn }.Concat(a).ToArray();

        progress?.Report(L.T("Stan maszyny…"));
        string State() => ExternalTool.Check(virsh, V("domstate", dom), ct).Trim();
        var state = State();
        // „virsh shutdown” w poleceniu „przed” tylko prosi system w maszynie o zamknięcie i kończy się od razu. Bez czekania
        // kopia była wstrzymywana, „po” (virsh start) trafiało na jeszcze działającą maszynę, a ta potem zostawała wyłączona.
        if (state != "shut off" && job.Before is { IsSet: true } stop)
        {
            progress?.Report(L.F("Czekam, aż maszyna {0} się wyłączy…", dom));
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (state != "shut off" && waited.Elapsed < ShutdownLimit(stop))
            {
                if (ct.WaitHandle.WaitOne(ShutdownPoll)) ct.ThrowIfCancellationRequested();
                state = State();
            }
        }
        if (state != "shut off")
        {
            var msg = job.Before is { IsSet: true } ? L.F("Maszyna {0} nie wyłączyła się w limicie czasu polecenia „przed” ({1}) - kopiowana jest tylko wyłączona maszyna (dysk działającej byłby niespójny).", dom, state) : L.F("Maszyna {0} nie jest wyłączona ({1}) - kopiowana jest tylko wyłączona maszyna (dysk działającej byłby niespójny). Wyłącz ją albo dodaj polecenie „przed”, np. virsh shutdown.", dom, state);
            result.SafetyMessages.Add(msg);
            SyncBackups.Fail(result, L.T("Wstrzymano (zabezpieczenie)"), dom, msg);
            return;
        }
        var xml = ExternalTool.Check(virsh, V("dumpxml", "--inactive", dom), ct);
        var listing = ExternalTool.Check(virsh, V("domblklist", dom, "--details"), ct);
        var disks = ParseDisks(listing);
        var nvram = Nvram(xml);
        foreach (var (target, source) in UncopiedDisks(listing))
            SyncBackups.Fail(result, L.T("Odczyt"), source, L.F("Dysk {0} maszyny {1} nie jest plikiem ({2}) - nie ma go w kopii", target, dom, source));

        var root = Path.Combine(b.Target, SafeName(dom));
        Directory.CreateDirectory(root);
        using var busy = LockFolder(root, ct, progress);
        foreach (var old in Directory.GetDirectories(root, "*" + PartialSuffix))
            try { Directory.Delete(old, true); } catch { } // pozostałość przerwanej kopii
        // Znacznik czasu z dokładnością do sekundy: druga kopia w tej samej sekundzie dostaje następną wolną.
        var now = DateTime.Now;
        string dest;
        for (int i = 0; ; i++)
        {
            dest = Path.Combine(root, now.AddSeconds(i).ToString(SyncBackups.StampFormat));
            if (!Directory.Exists(dest) && !Directory.Exists(dest + PartialSuffix)) break;
        }
        var tmp = dest + PartialSuffix;
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllText(Path.Combine(tmp, SafeName(dom) + ".xml"), xml);
            SyncBackups.Log(result, L.T("Zapisano definicję maszyny"), Path.Combine(dest, SafeName(dom) + ".xml"));
            var names = new HashSet<string>(StringComparer.Ordinal);
            var before = new Dictionary<string, (long, DateTime)>(StringComparer.Ordinal);
            var sources = new Queue<string>(disks.Concat(nvram is null ? Array.Empty<string>() : new[] { nvram }));
            while (sources.TryDequeue(out var src))
            {
                if (before.ContainsKey(src)) continue;
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(src);
                for (int i = 2; !names.Add(name); i++) name = $"{i}-{Path.GetFileName(src)}";
                progress?.Report(L.F("Kopiowanie {0}…", src));
                try { using (File.OpenRead(src)) { } }
                catch (UnauthorizedAccessException)
                {
                    throw new IOException(L.F("Brak dostępu do {0}. Obrazy qemu:///system należą do roota - nadaj odczyt (np. sudo setfacl -m u:{1}:r '{0}') albo użyj maszyn qemu:///session.", src, Environment.UserName));
                }
                before[src] = Snapshot(src);
                // Nakładka qcow2 (po migawce „tylko dysk”) bez obrazu bazowego jest bezużyteczna.
                if (BackingFile(src) is { } backing) sources.Enqueue(backing);
                ExternalTool.Check(ExternalTool.Exe("cp"), new[] { "--sparse=always", "--reflink=auto", "--", src, Path.Combine(tmp, name) }, ct);
                long size = new FileInfo(src).Length;
                result.Copied++;
                result.Bytes += size;
                SyncBackups.Log(result, L.T("Skopiowano dysk"), src, size);
            }
            // Maszyna mogła zostać uruchomiona w czasie kopii (także zdążyć się znowu wyłączyć).
            if (ExternalTool.Check(virsh, V("domstate", dom), ct).Trim() != "shut off" || before.Any(f => Snapshot(f.Key) != f.Value))
                throw new IOException(L.F("Maszyna {0} działała w czasie kopii - kopia byłaby niespójna, więc ją odrzucono (starsze kopie zostają)", dom));
            PathUtil.Move(tmp, dest);
            result.CreatedDirs++;
        }
        catch
        {
            try { Directory.Delete(tmp, true); } catch { }
            throw;
        }

        var items = Directory.GetDirectories(root)
            .Select(d => (Id: Path.GetFileName(d), Ok: SyncBackups.TryStamp(Path.GetFileName(d), out var t), Time: t))
            .Where(x => x.Ok).Select(x => (x.Id, x.Time)).ToList();
        foreach (var id in SyncBackups.Gfs(items, b.KeepDaily, b.KeepWeekly, b.KeepMonthly, DateTime.Now))
        {
            try
            {
                Directory.Delete(Path.Combine(root, id), true);
                result.Deleted++;
                SyncBackups.Log(result, L.T("Usunięto starą kopię, zgodnie z ustawieniem, ile ich trzymać"), Path.Combine(root, id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SyncBackups.Fail(result, L.T("Retencja"), Path.Combine(root, id), ex.Message);
            }
        }
    }

    /// <summary>Plik blokady w folderze kopii maszyny (znika po kopii).</summary>
    public const string LockName = ".e3k-kopia.lock";

    /// <summary>
    /// Jedna kopia naraz do folderu (dwa zadania na tę samą maszynę kasowały sobie nawzajem „.czesciowa”): drugie
    /// czeka, aż pierwsze skończy. Blokada w folderze celu, więc działa też między programami i komputerami, o ile
    /// system plików ją obsługuje.
    /// </summary>
    static FileStream LockFolder(string root, CancellationToken ct, IProgress<string>? progress)
    {
        var file = Path.Combine(root, LockName);
        while (true)
        {
            try
            {
                return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            // Zajęty plik istnieje; inny błąd (brak miejsca, dysk odłączony) to błąd kopii, nie czekanie.
            catch (IOException) when (File.Exists(file))
            {
                progress?.Report(L.T("Czekam, aż inne zadanie skończy kopię do tego folderu…"));
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>
    /// <c>virsh domblklist --details</c>: „Type Device Target Source”. Dyski plikowe (bez CD-ROM-ów, bez pustych).
    /// </summary>
    public static List<string> ParseDisks(string output)
    {
        var list = new List<string>();
        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || parts[0] != "file" || parts[1] != "disk") continue;
            var src = parts[3].Trim();
            if (src != "-" && src.StartsWith('/')) list.Add(src);
        }
        return list;
    }

    static (long, DateTime) Snapshot(string path)
    {
        var f = new FileInfo(path);
        return (f.Length, FileDate.Utc(f));
    }

    /// <summary>Dyski maszyny, których nie kopiujemy, bo nie są plikami (urządzenie, sieć, wolumin puli): cel i źródło.</summary>
    public static List<(string Target, string Source)> UncopiedDisks(string output)
    {
        var list = new List<(string, string)>();
        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4 || parts[1] is not ("disk" or "lun")) continue;
            var src = parts[3].Trim();
            if (src != "-" && !(parts[0] == "file" && src.StartsWith('/'))) list.Add((parts[2], src));
        }
        return list;
    }

    /// <summary>Obraz bazowy z nagłówka qcow2 (pełna ścieżka) albo null. Wyjątek, gdy nie jest plikiem na dysku.</summary>
    public static string? BackingFile(string image)
    {
        using var f = File.OpenRead(image);
        Span<byte> header = stackalloc byte[20];
        if (f.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length
            || header[0] != 'Q' || header[1] != 'F' || header[2] != 'I' || header[3] != 0xfb) return null;
        long offset = BinaryPrimitives.ReadInt64BigEndian(header[8..]);
        int length = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        if (offset <= 0 || length is <= 0 or > 4096) return null;
        var bytes = new byte[length];
        f.Position = offset;
        f.ReadExactly(bytes);
        var name = Encoding.UTF8.GetString(bytes);
        var path = Path.GetFullPath(name, Path.GetDirectoryName(image)!);
        if (!File.Exists(path)) throw new IOException(L.F("Obraz bazowy {0} (dla {1}) nie jest dostępny jako plik - kopia byłaby bezużyteczna", name, image));
        return path;
    }

    /// <summary>Plik NVRAM (UEFI) z definicji albo null.</summary>
    public static string? Nvram(string xml)
    {
        var m = NvramRx().Match(xml);
        return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim()) : null;
    }

    [GeneratedRegex(@"<nvram[^>]*>([^<]+)</nvram>")]
    private static partial Regex NvramRx();

    static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '_' : c));

    /// <summary>Maszyny z połączenia (lista w edytorze); pusta, gdy virsh nie działa.</summary>
    public static List<string> Domains(string connection, CancellationToken ct = default)
    {
        try
        {
            return ExternalTool.Check(ExternalTool.Exe("virsh"), new[] { "-c", connection, "list", "--all", "--name" }, ct, timeout: TimeSpan.FromSeconds(20))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
        catch { return new(); }
    }
}

/// <summary>Migawka repozytorium restic (lista do przywracania).</summary>
/// <param name="Size">Ile razem ważą zapisane pliki. Podaje to restic od 0.17, przy starszych kopiach null.</param>
public sealed record ResticSnapshot(string Id, DateTime Time, string Host, IReadOnlyList<string> Paths, long? Size = null)
{
    public string ShortId => Id[..Math.Min(8, Id.Length)];

    /// <summary>Proponowany folder na przywrócone pliki: nazwa tego, co wraca, i z kiedy. Nowy, więc niczego nie zastąpi.</summary>
    public string SuggestedFolder(string home)
    {
        var name = Paths.Count > 0 ? Paths[0].TrimEnd('/', '\\').Split('/', '\\')[^1] : "";
        if (name.Length == 0 || name.EndsWith(':')) name = L.T("Kopia");
        return Path.Combine(home, L.T($"{name} z {Time:dd.MM.yyyy HH-mm}"));
    }

    /// <summary>
    /// Zdanie nad listą: ile jest kopii, od kiedy, z którego komputera i co w nich jest. Komputer i foldery tylko wtedy,
    /// gdy są wszędzie te same (inaczej podaje je dymek każdego wiersza).
    /// </summary>
    public static string About(IReadOnlyList<ResticSnapshot> all)
    {
        if (all.Count == 0) return "";
        var parts = new List<string> { L.T($"Kopii: {all.Count}, najstarsza z {all.Min(s => s.Time):dd.MM.yyyy}") };
        if (all[0].Host.Length > 0 && all.All(s => s.Host == all[0].Host)) parts.Add(L.T($"komputer {all[0].Host}"));
        if (all[0].Paths.Count > 0 && all.All(s => s.Paths.SequenceEqual(all[0].Paths))) parts.Add(string.Join(", ", all[0].Paths));
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// E7: kopia do repozytorium restic. Hasło repozytorium w magazynie haseł systemu (Secret Service / Menedżer
/// poświadczeń) pod nazwą <see cref="PasswordTarget"/>, przekazywane przez zmienną środowiska (nie w argumentach).
/// Brak repozytorium = <c>restic init</c>. Po kopii <c>forget --prune</c> według 7/4/6 i opcjonalnie <c>check</c>.
/// </summary>
public static class ResticBackup
{
    public static string PasswordTarget(SyncJob job) => SavedPasswords.Prefix + "restic/" + job.Id;

    /// <summary>
    /// Znacznik migawek tego zadania. Retencja dotyczy tylko ich: w repozytorium bywają migawki innych zadań
    /// i zrobione ręcznie, a ich program nie usuwa.
    /// </summary>
    public static string Tag(SyncJob job) => "e3k-" + job.Id;

    /// <summary>Najdłuższy czas bez postępu kopii albo przywracania.</summary>
    internal static TimeSpan StallLimit = TimeSpan.FromHours(12);

    internal static Dictionary<string, string> Env(SyncJob job)
    {
        var pass = SyncBackups.Secrets?.Get(PasswordTarget(job));
        if (string.IsNullOrEmpty(pass))
            throw new InvalidOperationException(L.T("Brak hasła kopii w magazynie haseł systemu - ustaw je w edytorze zadania."));
        return new() { ["RESTIC_REPOSITORY"] = job.Backup!.Target.Trim(), ["RESTIC_PASSWORD"] = pass };
    }

    /// <summary>Repozytorium, które to zadanie już widziało (adres). Od tej chwili jego brak to błąd, a nie powód do „init”.</summary>
    internal static string KnownFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".restic");

    static bool IsKnown(SyncJob job)
    {
        try { return File.ReadAllText(KnownFile(job)).Trim() == job.Backup!.Target.Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static void Remember(SyncJob job)
    {
        if (IsKnown(job)) return;
        Directory.CreateDirectory(SyncEngine.StateDir);
        File.WriteAllText(KnownFile(job), job.Backup!.Target.Trim());
    }

    /// <summary>
    /// Dlaczego nie wolno założyć nowego repozytorium; null = wolno. Bez tego zadanie z niepodłączonym dyskiem zakładało
    /// w jego miejscu puste repozytorium (na dysku systemowym) i kończyło się wynikiem „OK”.
    /// </summary>
    static string? InitRefusal(SyncJob job, bool scheduled)
    {
        var target = job.Backup!.Target.Trim();
        if (DiskMissing(target) is { } disk) return disk;
        // Zadanie sprzed tej wersji ma udaną kopię, ale nie ma zapisanego adresu: nowe repozytorium tylko z okna (▶).
        if (IsKnown(job) || scheduled && SyncFreshness.LastSuccessUtc(SyncRunner.LoadStatus(job)) != null)
            return L.F("W {0} nie ma repozytorium, z którego to zadanie korzystało. Sprawdź, czy dysk jest podłączony. Nic nie skopiowano. Jeśli repozytorium ma powstać od nowa, podaj w zadaniu inny folder albo użyj polecenia restic init.", target);
        if (MissingFolder(job) is { } parent)
            return L.F("Folder {0} nie istnieje. Uruchom kopię z okna (▶), a program zapyta, czy go utworzyć. Jeśli ma być na innym dysku, najpierw go podłącz.", parent);
        return null;
    }

    /// <summary>Komunikat, gdy miejsce kopii leży na dysku, którego teraz nie ma (testy podmieniają sprawdzenie); null = jest.</summary>
    public static string? DiskMissing(string target) => Path.IsPathFullyQualified(target.Trim()) && NotMounted(target.Trim()) is { } disk
        ? L.F("Dysk z folderu {0} nie jest podłączony albo zamontowany. Podłącz go i spróbuj jeszcze raz. Nic nie skopiowano.", disk) : null;

    internal static Func<string, string?> NotMounted = MountTable.NotMounted;

    /// <summary>
    /// Folder, w którym ma powstać repozytorium, a którego nie ma: okno pyta, czy go utworzyć, harmonogram nigdy go nie
    /// zakłada. Null, gdy folder jest, repozytorium nie jest folderem (sftp, rclone, s3) albo zadanie już z niego
    /// korzystało (wtedy brak to odłączony dysk, a nie powód do zakładania).
    /// </summary>
    public static string? MissingFolder(SyncJob job)
    {
        var target = job.Backup?.Target.Trim() ?? "";
        return job.Kind is SyncJobKind.Restic or SyncJobKind.AppBackup && Path.IsPathFullyQualified(target) && !Directory.Exists(target) && !IsKnown(job)
            && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target)) is { } parent && !Directory.Exists(parent) ? parent : null;
    }

    public static void Run(SyncJob job, SyncResult result, CancellationToken ct, IProgress<string>? progress, bool scheduled = false)
    {
        var b = job.Backup!;
        var env = Env(job);

        EnsureRepository(job, result, env, ct, progress, scheduled);

        var args = new List<string> { "--exclude-caches" };
        if (OperatingSystem.IsWindows()) args.Add("--use-fs-snapshot"); // VSS: spójne pliki otwarte w innych programach (wymaga uprawnień administratora - bez nich restic zgłosi błąd)
        var (code, summary, err) = Backup(job, env, ct, progress, args, b.Sources);
        if (summary != null)
        {
            result.Copied = summary.FilesNew;
            result.Overwritten = summary.FilesChanged;
            result.Bytes = summary.DataAdded;
            SyncBackups.Log(result, L.F("Kopia {0}: nowe pliki {1}, zmienione {2}, bez zmian {3}", summary.SnapshotId, summary.FilesNew, summary.FilesChanged, summary.FilesUnmodified), b.Target, summary.DataAdded);
        }
        if (code == 3)
        {
            SyncBackups.Fail(result, L.T("Odczyt"), "", L.T("Migawka powstała, ale części plików nie udało się odczytać: ") + LastLine(err));
            // „keep-daily” zostawia najnowszą z dnia - niepełna migawka wyparłaby pełną.
            SyncBackups.Log(result, L.T("Stare migawki zostają, bo najnowsza jest niepełna"), b.Target);
        }
        else Retention(job, result, env, ct, progress);

        if (b.Check) CheckRepository(job, result, env, ct, progress);
    }

    /// <summary>
    /// Repozytorium istnieje i nie ma po nikim blokady; gdy go nie ma, powstaje (<paramref name="scheduled"/> i
    /// <see cref="InitRefusal"/> pilnują, żeby nie powstało w złym miejscu; <paramref name="neverScheduledInit"/>:
    /// z harmonogramu nigdy).
    /// </summary>
    internal static void EnsureRepository(SyncJob job, SyncResult result, IDictionary<string, string> env, CancellationToken ct,
        IProgress<string>? progress, bool scheduled, bool neverScheduledInit = false)
    {
        var restic = ExternalTool.Exe("restic");
        progress?.Report(L.T("Sprawdzanie repozytorium…"));
        // Bez blokady: przerwane „prune” zostawia blokadę wyłączną i samo sprawdzenie kończyłoby się błędem.
        var (code, _, err) = ExternalTool.Run(restic, new[] { "cat", "config", "--no-lock" }, ct, env, timeout: TimeSpan.FromMinutes(10));
        if (code == 0)
        {
            // Zdejmuje tylko blokady po programach, których już nie ma (albo starsze niż 30 minut). Działających nie rusza.
            ExternalTool.Run(restic, new[] { "unlock" }, ct, env, timeout: TimeSpan.FromMinutes(10));
        }
        else
        {
            if (NoRepository(code, err))
            {
                if (InitRefusal(job, scheduled) is { } refusal) throw new IOException(refusal);
                if (scheduled && neverScheduledInit)
                    throw new IOException(L.F("W {0} nie ma jeszcze żadnej kopii. Pierwszą uruchom z okna (▶), następne zrobi harmonogram.", job.Backup!.Target.Trim()));
                ExternalTool.Check(restic, new[] { "init" }, ct, env, timeout: TimeSpan.FromMinutes(10));
                SyncBackups.Log(result, L.T("Utworzono repozytorium"), job.Backup!.Target);
            }
            else throw new IOException(Explain(job, code, err));
        }
        Remember(job);
    }

    // Kody 10 i 12 są od restic 0.17, starszy zwraca 1 i sam tekst.
    static bool NoRepository(int code, string err) =>
        code == 10 || err.Contains("does not exist", StringComparison.OrdinalIgnoreCase) || err.Contains("Is there a repository", StringComparison.OrdinalIgnoreCase);

    /// <summary>Błąd restic własnymi słowami: brak kopii i złe hasło bez kodu i bez angielskiego tekstu.</summary>
    internal static string Explain(SyncJob job, int code, string err) =>
        NoRepository(code, err) ? L.F("W {0} nie ma jeszcze żadnej kopii. Pierwszą uruchom z okna (▶), następne zrobi harmonogram.", job.Backup!.Target.Trim())
        : code == 12 || err.Contains("wrong password", StringComparison.OrdinalIgnoreCase) ? L.T("Złe hasło kopii.")
        : L.F("restic zgłosił błąd (kod {0})", code) + ": " + LastLine(err);

    /// <summary>
    /// <c>restic backup</c> folderów ze znacznikiem zadania. Kod 0 albo 3 (części plików nie udało się odczytać);
    /// inny to wyjątek. Po braku miejsca sprzątane są dane niedokończonej kopii (same <c>forget --prune</c> ich nie usuwa).
    /// </summary>
    internal static (int Code, Summary? Summary, string Stderr) Backup(SyncJob job, IDictionary<string, string> env, CancellationToken ct,
        IProgress<string>? progress, IEnumerable<string> options, IEnumerable<string> paths)
    {
        var restic = ExternalTool.Exe("restic");
        var args = new List<string> { "backup", "--json" };
        args.AddRange(options);
        args.AddRange(new[] { "--tag", Tag(job) });
        args.Add("--");
        args.AddRange(paths);
        Summary? summary = null;
        var (code, _, err) = ExternalTool.Run(restic, args, ct, env, line =>
        {
            if (ParseLine(line) is { } m)
            {
                if (m.Summary != null) summary = m.Summary;
                else if (m.Percent is { } pc) progress?.Report(L.F("Kopia… {0:P0}", pc) + (m.Current is { } f ? " · " + f : ""));
            }
        }, timeout: StallLimit, progressed: Progressed(), gentle: true); // duża pierwsza kopia trwa dłużej: limit tylko na brak postępu
        if (code == 3 && OperatingSystem.IsWindows() && err.Contains("VSS", StringComparison.OrdinalIgnoreCase))
            err += "\n" + L.T("Kopia z migawki (VSS), czyli także otwartych plików, wymaga uruchomienia programu jako administrator.");
        if (code is not (0 or 3))
        {
            if (err.Contains("no space left", StringComparison.OrdinalIgnoreCase) || err.Contains("not enough space", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(L.T("Zabrakło miejsca, sprzątanie po niedokończonej kopii…"));
                // --max-repack-size 0: tylko usuwa nieużywane paczki, nie przepisuje ich (na to nie ma miejsca).
                var prune = ExternalTool.Run(restic, new[] { "prune", "--max-repack-size", "0" }, ct, env, gentle: true, timeout: TimeSpan.FromHours(1));
                err += "\n" + (prune.Code == 0 ? L.T("Brak miejsca: usunięto dane niedokończonej kopii, starsze kopie są całe.")
                    : L.T("Brak miejsca: nie udało się posprzątać po niedokończonej kopii."));
            }
            throw new IOException(L.F("restic zgłosił błąd (kod {0})", code) + ": " + LastLine(err));
        }
        return (code, summary, err);
    }

    /// <summary><c>forget --prune</c> migawek tego zadania według retencji dzienne / tygodniowe / miesięczne.</summary>
    internal static void Retention(SyncJob job, SyncResult result, IDictionary<string, string> env, CancellationToken ct, IProgress<string>? progress)
    {
        var b = job.Backup!;
        progress?.Report(L.T("Retencja (forget --prune)…"));
        var args = new[] { "forget", "--prune", "--json",
            "--keep-daily", b.KeepDaily.ToString(), "--keep-weekly", b.KeepWeekly.ToString(), "--keep-monthly", b.KeepMonthly.ToString(),
            "--tag", Tag(job) };
        var forget = ExternalTool.Run(ExternalTool.Exe("restic"), args, ct, env, gentle: true);
        if (forget.Code != 0) SyncBackups.Fail(result, L.T("Retencja"), b.Target, LastLine(forget.Stderr));
        else
        {
            int removed = CountRemoved(forget.Stdout);
            result.Deleted += removed;
            if (removed > 0) SyncBackups.Log(result, L.F("Usunięto stare migawki, zgodnie z ustawieniem, ile ich trzymać: {0}", removed), b.Target);
        }
    }

    internal static void CheckRepository(SyncJob job, SyncResult result, IDictionary<string, string> env, CancellationToken ct,
        IProgress<string>? progress, params string[] options)
    {
        progress?.Report(L.T("Sprawdzanie repozytorium (check)…"));
        var check = ExternalTool.Run(ExternalTool.Exe("restic"), new[] { "check" }.Concat(options), ct, env, gentle: true);
        if (check.Code != 0) SyncBackups.Fail(result, L.T("Sprawdzanie repozytorium"), job.Backup!.Target, LastLine(check.Stderr + "\n" + check.Stdout));
        else SyncBackups.Log(result, L.T("Repozytorium sprawdzone - bez błędów"), job.Backup!.Target);
    }

    public static List<ResticSnapshot> Snapshots(SyncJob job, CancellationToken ct = default, params string[] options)
    {
        var (code, output, err) = ExternalTool.Run(ExternalTool.Exe("restic"), new[] { "snapshots", "--json" }.Concat(options), ct, Env(job), timeout: TimeSpan.FromMinutes(10));
        return code == 0 ? ParseSnapshots(output) : throw new IOException(Explain(job, code, err));
    }

    /// <summary>Przywraca migawkę do folderu (pełne ścieżki odtworzone wewnątrz folderu, jak w restic).</summary>
    public static void Restore(SyncJob job, string snapshotId, string targetFolder, CancellationToken ct = default, IProgress<string>? progress = null)
    {
        if (!Regex.IsMatch(snapshotId, "^[0-9a-f]{8,64}$")) throw new ArgumentException(snapshotId);
        ExternalTool.Check(ExternalTool.Exe("restic"), new[] { "restore", snapshotId, "--target", targetFolder, "--json" }, ct, Env(job), line =>
        {
            if (ParseLine(line) is { Percent: { } pc }) progress?.Report(L.F("Przywracanie… {0:P0}", pc));
        }, timeout: StallLimit, progressed: Progressed(), gentle: true);
    }

    /// <summary>
    /// Czy linia <c>restic --json</c> oznacza postęp: zmieniły się liczniki (sam status restic wypisuje też, gdy stoi).
    /// </summary>
    internal static Func<string, bool> Progressed()
    {
        string? last = null;
        return line =>
        {
            var now = Counters(line);
            if (now == last) return false;
            last = now;
            return true;
        };
    }

    static readonly string[] CounterNames = { "total_files", "total_bytes", "files_done", "bytes_done", "files_restored", "files_skipped", "bytes_restored" };

    static string Counters(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("message_type", out var t) && t.ValueEquals("status"))
                return string.Join('/', CounterNames.Select(n => r.TryGetProperty(n, out var v) ? v.GetRawText() : ""));
        }
        catch (JsonException) { }
        return line;
    }

    public sealed record Summary(string SnapshotId, int FilesNew, int FilesChanged, int FilesUnmodified, long DataAdded);
    public sealed record Line(double? Percent, string? Current, Summary? Summary);

    /// <summary>Linia <c>restic backup --json</c> (status albo summary); inne - null.</summary>
    public static Line? ParseLine(string line)
    {
        if (!line.StartsWith('{')) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            var type = r.TryGetProperty("message_type", out var t) ? t.GetString() : null;
            if (type == "summary")
                return new Line(1, null, new Summary(
                    r.TryGetProperty("snapshot_id", out var id) ? id.GetString() is { Length: > 8 } s ? s[..8] : id.GetString() ?? "" : "",
                    Int(r, "files_new"), Int(r, "files_changed"), Int(r, "files_unmodified"),
                    r.TryGetProperty("data_added", out var da) && da.TryGetInt64(out var d) ? d : 0));
            if (type == "status")
                return new Line(r.TryGetProperty("percent_done", out var p) ? p.GetDouble() : null,
                    r.TryGetProperty("current_files", out var cf) && cf.ValueKind == JsonValueKind.Array && cf.GetArrayLength() > 0 ? cf[0].GetString() : null, null);
        }
        catch (JsonException) { }
        return null;
    }

    static int Int(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;

    /// <summary><c>forget --json</c>: tablica grup z listą „remove”.</summary>
    public static int CountRemoved(string json)
    {
        // Z --prune po wyniku idą jeszcze wiersze postępu („[0:00] 100.00%  1 / 1 snapshots”), też od nawiasu.
        var line = json.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("[{", StringComparison.Ordinal));
        if (line == null) return 0;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.EnumerateArray().Sum(g => g.TryGetProperty("remove", out var rm) && rm.ValueKind == JsonValueKind.Array ? rm.GetArrayLength() : 0);
        }
        catch (JsonException) { return 0; }
    }

    public static List<ResticSnapshot> ParseSnapshots(string json)
    {
        var list = new List<ResticSnapshot>();
        using var doc = JsonDocument.Parse(json.Trim().Length == 0 ? "[]" : json);
        foreach (var s in doc.RootElement.EnumerateArray())
        {
            var id = s.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
            var time = s.TryGetProperty("time", out var t) && t.TryGetDateTime(out var dt) ? dt.ToLocalTime() : DateTime.MinValue;
            var host = s.TryGetProperty("hostname", out var h) ? h.GetString() ?? "" : "";
            var paths = s.TryGetProperty("paths", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new List<string>();
            long? size = s.TryGetProperty("summary", out var sum) && sum.ValueKind == JsonValueKind.Object && sum.TryGetProperty("total_bytes_processed", out var b) && b.TryGetInt64(out var bytes) ? bytes : null;
            list.Add(new ResticSnapshot(id, time, host, paths, size));
        }
        return list.OrderByDescending(s => s.Time).ToList();
    }

    internal static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
}
