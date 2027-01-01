using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Brak programu zewnętrznego: komunikat z poleceniem instalacji, a okno może pokazać przycisk.</summary>
public sealed class MissingProgramException(string program) : IOException(SystemPackages.Missing(NameOf(program)))
{
    /// <summary>Sama nazwa (np. „restic”), także gdy ścieżkę podmieniono zmienną środowiska.</summary>
    public string Program { get; } = NameOf(program);

    static string NameOf(string program) => Path.GetFileNameWithoutExtension(program);
}

/// <summary>Uruchomienie programu zewnętrznego (virsh, qemu-img, restic) z listą argumentów, bez powłoki.</summary>
public static class ExternalTool
{
    /// <summary>
    /// Wynik: kod, wyjście, błędy. <paramref name="line"/> dostaje linie wyjścia na bieżąco (postęp); wyjątek z niego
    /// zatrzymuje program. <paramref name="keepOutput"/> = false przy bardzo długim wyjściu (lista plików migawki).
    /// Z <paramref name="progressed"/> limit czasu liczy się od ostatniej linii, dla której zwróciło true (brak
    /// postępu), a nie od startu programu. <paramref name="gentle"/>: przerwanie najpierw prosi program o zakończenie
    /// (Ctrl+C), a zabija go dopiero po <see cref="GentleStop"/> - restic zdejmuje wtedy swoją blokadę repozytorium.
    /// </summary>
    public static (int Code, string Stdout, string Stderr) Run(string exe, IEnumerable<string> args, CancellationToken ct,
        IDictionary<string, string>? env = null, Action<string>? line = null, TimeSpan? timeout = null, bool keepOutput = true,
        Func<string, bool>? progressed = null, bool gentle = false)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C"; // stałe komunikaty (np. stan maszyny „shut off”)
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        Process p;
        try { p = Process.Start(psi) ?? throw new IOException(exe); }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new MissingProgramException(exe);
        }
        var limit = timeout ?? TimeSpan.FromHours(12);
        using (p)
        using (var timer = new CancellationTokenSource(limit))
        {
            var stdout = new StringBuilder();
            var o = Task.Run(() =>
            {
                try
                {
                    string? l;
                    while ((l = p.StandardOutput.ReadLine()) != null)
                    {
                        if (keepOutput) stdout.Append(l).Append('\n');
                        line?.Invoke(l);
                        if (progressed?.Invoke(l) == true) timer.CancelAfter(limit);
                    }
                }
                catch
                {
                    try { p.Kill(true); } catch { } // nikt już nie czyta wyjścia: program stanąłby na pełnym potoku
                    throw;
                }
            });
            var e = p.StandardError.ReadToEndAsync();
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
            using (both.Token.Register(() => Stop(p, gentle)))
                p.WaitForExit();
            o.GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            if (timer.IsCancellationRequested) throw new TimeoutException(L.F("{0}: przekroczony czas", exe));
            return (p.ExitCode, stdout.ToString(), e.GetAwaiter().GetResult());
        }
    }

    /// <summary>Ile czasu ma program na dokończenie po Ctrl+C.</summary>
    internal static TimeSpan GentleStop = TimeSpan.FromSeconds(15);

    [DllImport("libc", EntryPoint = "kill")]
    static extern int kill(int pid, int signal);

    static void Stop(Process p, bool gentle)
    {
        try
        {
            // Windows nie ma sygnału dla programu bez okna konsoli: tam od razu Kill, blokadę zdejmuje następny przebieg.
            if (gentle && !OperatingSystem.IsWindows() && kill(p.Id, 2 /* SIGINT */) == 0)
            {
                _ = Task.Delay(GentleStop).ContinueWith(_ => { try { p.Kill(true); } catch { } }, TaskScheduler.Default);
                return;
            }
            p.Kill(true);
        }
        catch { }
    }

    /// <summary>Jak <see cref="Run"/>, a kod inny niż 0 = wyjątek z ostatnią linią błędów.</summary>
    public static string Check(string exe, IEnumerable<string> args, CancellationToken ct, IDictionary<string, string>? env = null,
        Action<string>? line = null, TimeSpan? timeout = null, bool keepOutput = true, Func<string, bool>? progressed = null, bool gentle = false)
    {
        var (code, stdout, stderr) = Run(exe, args, ct, env, line, timeout, keepOutput, progressed, gentle);
        if (code == 0) return stdout;
        var msg = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        throw new IOException(L.F("{0} zakończył się kodem {1}", exe, code) + (msg != null ? ": " + msg : ""));
    }

    /// <summary>Program z podmianą przez zmienną środowiska (testy, nietypowe instalacje).</summary>
    public static string Exe(string name) =>
        Environment.GetEnvironmentVariable("EXPLORER3000_" + name.ToUpperInvariant().Replace('-', '_')) is { Length: > 0 } e ? e : name;
}

/// <summary>
/// Kopie innego rodzaju niż foldery (E5-E7): wybór wykonawcy, retencja 7/4/6 i wynik w tej samej postaci co
/// synchronizacja (historia, raport, polecenia przed / po, harmonogram bez zmian).
/// </summary>
public static class SyncBackups
{
    /// <summary>Magazyn haseł systemu dla haseł repozytoriów restic (Linux: Secret Service, Windows: Menedżer poświadczeń).</summary>
    public static ISecretStore? Secrets { get; set; }

    /// <summary>Ile zrobione (0-1) według opisu postępu „Kopia… 62% · plik”. Null = opis nie podaje procentu.</summary>
    public static double? Fraction(string progress)
    {
        var said = progress.Split(" · ")[0]; // dalej jest nazwa pliku, w której też bywa „50%”
        int end = said.IndexOf('%');
        if (end < 0) return null;
        int start = end;
        while (start > 0 && (char.IsAsciiDigit(said[start - 1]) || char.IsWhiteSpace(said[start - 1]))) start--;
        return int.TryParse(said.AsSpan(start, end - start).Trim(), out int percent) ? Math.Clamp(percent / 100.0, 0, 1) : null;
    }

    public static string KindName(SyncJobKind kind) => kind switch
    {
        SyncJobKind.BtrfsSend => L.T("Migawki btrfs (snapper)"),
        SyncJobKind.Libvirt => L.T("Maszyna wirtualna (libvirt)"),
        SyncJobKind.Restic => L.T("Repozytorium restic"),
        SyncJobKind.AppBackup => L.T("Aplikacja w Podmanie"),
        _ => L.T("Synchronizacja folderów"),
    };

    public static string KindGlyph(SyncJobKind kind) => kind switch
    {
        SyncJobKind.BtrfsSend => "📸",
        SyncJobKind.Libvirt => "🖥",
        SyncJobKind.Restic => "🗄",
        SyncJobKind.AppBackup => "📦",
        _ => "",
    };

    /// <summary>Rodzaje dostępne na tym systemie (btrfs, libvirt i Podman tylko na Linuksie).</summary>
    public static IReadOnlyList<SyncJobKind> Kinds() =>
        OperatingSystem.IsLinux() ? new[] { SyncJobKind.Folders, SyncJobKind.BtrfsSend, SyncJobKind.Libvirt, SyncJobKind.Restic, SyncJobKind.AppBackup }
        : OperatingSystem.IsWindows() ? new[] { SyncJobKind.Folders, SyncJobKind.Restic }
        : new[] { SyncJobKind.Folders };

    /// <summary>Programy, bez których zadanie nie ruszy (nazwy poleceń); <paramref name="localApp"/>: aplikacja na tym komputerze.</summary>
    public static IReadOnlyList<string> Programs(SyncJobKind kind, bool localApp = true) => kind switch
    {
        SyncJobKind.Libvirt => ["virsh"],
        SyncJobKind.Restic => ["restic"],
        SyncJobKind.AppBackup => ["restic", localApp ? "podman" : "ssh"],
        _ => [],
    };

    /// <summary>Jednolinijkowy opis zadania-kopii (lista zadań, raport).</summary>
    public static string Describe(SyncJob job)
    {
        var b = job.Backup ?? new SyncBackupSettings();
        return job.Kind switch
        {
            SyncJobKind.BtrfsSend => $"{b.Source} → {b.Target}",
            SyncJobKind.Libvirt => $"{b.Source} ({b.Connection}) → {b.Target}",
            SyncJobKind.Restic => $"{string.Join(", ", b.Sources)} → {b.Target}",
            SyncJobKind.AppBackup => $"{(b.App?.Host is { Length: > 0 } h ? h + ": " : "")}{b.App?.Project} → {b.Target}",
            _ => string.Join(", ", job.Pairs.Select(p => $"{p.Left} → {p.Right}")),
        };
    }

    /// <summary>Błąd ustawień (przed zapisem w edytorze i przed uruchomieniem) albo null.</summary>
    public static string? SettingsError(SyncJob job)
    {
        var b = job.Backup;
        if (job.IsFolders) return null;
        if (b == null) return L.T("Brak ustawień kopii.");
        if (job.Kind == SyncJobKind.AppBackup)
        {
            if (AppBackup.SettingsError(b.App) is { } app) return app;
            if (string.IsNullOrWhiteSpace(b.Target)) return L.T("Podaj, gdzie zapisać kopię.");
        }
        else if (job.Kind == SyncJobKind.Restic)
        {
            if (b.Sources.Count == 0 || b.Sources.Any(s => !Path.IsPathFullyQualified(s))) return L.T("Podaj foldery do kopii (pełne ścieżki).");
            if (string.IsNullOrWhiteSpace(b.Target)) return L.T("Podaj, gdzie zapisać kopię.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(b.Source)) return job.Kind == SyncJobKind.Libvirt ? L.T("Podaj nazwę maszyny wirtualnej.") : L.T("Podaj podwolumen źródłowy.");
            if (!Path.IsPathFullyQualified(b.Target)) return L.T("Podaj folder kopii (pełna ścieżka).");
            if (job.Kind == SyncJobKind.BtrfsSend && !Path.IsPathFullyQualified(b.Source)) return L.T("Podaj podwolumen źródłowy.");
        }
        if (b.KeepDaily < 0 || b.KeepWeekly < 0 || b.KeepMonthly < 0 || b.KeepDaily + b.KeepWeekly + b.KeepMonthly == 0)
            return L.T("Retencja musi zostawiać co najmniej jedną kopię.");
        return null;
    }

    /// <summary>Wykonanie kopii (z okna i z harmonogramu). Wyjątki kończą się błędem w wyniku, przerwanie - Cancelled.</summary>
    public static SyncResult Run(SyncJob job, CancellationToken ct, IProgress<string>? progress = null, bool scheduled = false)
    {
        var result = new SyncResult();
        var sw = Stopwatch.StartNew();
        try
        {
            if (SettingsError(job) is { } bad) throw new InvalidOperationException(bad);
            switch (job.Kind)
            {
                case SyncJobKind.BtrfsSend: BtrfsBackup.Run(job, result, ct, progress); break;
                case SyncJobKind.Libvirt: LibvirtBackup.Run(job, result, ct, progress); break;
                case SyncJobKind.Restic: ResticBackup.Run(job, result, ct, progress, scheduled); break;
                case SyncJobKind.AppBackup: AppBackup.Run(job, result, ct, progress, scheduled); break;
                default: throw new InvalidOperationException(job.Kind.ToString());
            }
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
        }
        catch (Exception ex)
        {
            result.Errors.Add(ex.Message);
            result.Log.Add(new SyncLogItem(DateTime.Now, L.T("Błąd"), "", 0, ex.Message));
            result.MissingProgram = (ex as MissingProgramException)?.Program;
        }
        result.Duration = sw.Elapsed;
        return result;
    }

    /// <summary>
    /// Retencja „dzienne / tygodniowe / miesięczne”: z każdego dnia, tygodnia (od poniedziałku) i miesiąca w oknie
    /// zostaje najnowsza kopia; najnowsza kopia zostaje zawsze. Zwraca identyfikatory do usunięcia.
    /// </summary>
    public static List<string> Gfs(IEnumerable<(string Id, DateTime Time)> items, int daily, int weekly, int monthly, DateTime now)
    {
        var list = items.ToList();
        if (list.Count == 0) return new();
        var keep = new HashSet<string>(StringComparer.Ordinal) { list.MaxBy(i => i.Time).Id };
        static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));
        var today = now.Date;
        void KeepNewestPer<TKey>(DateTime from, int count, Func<DateTime, TKey> period)
        {
            if (count <= 0) return;
            foreach (var g in list.Where(i => i.Time >= from).GroupBy(i => period(i.Time)))
                keep.Add(g.MaxBy(i => i.Time).Id);
        }
        KeepNewestPer(today.AddDays(-(daily - 1)), daily, t => t.Date);
        KeepNewestPer(WeekStart(today).AddDays(-7 * (weekly - 1)), weekly, WeekStart);
        KeepNewestPer(new DateTime(today.Year, today.Month, 1).AddMonths(-(monthly - 1)), monthly, t => (t.Year, t.Month));
        return list.Where(i => !keep.Contains(i.Id)).OrderBy(i => i.Time).Select(i => i.Id).ToList();
    }

    internal static void Log(SyncResult r, string action, string path, long bytes = 0) =>
        r.Log.Add(new SyncLogItem(DateTime.Now, action, path, bytes));

    internal static void Fail(SyncResult r, string action, string path, string error)
    {
        r.Errors.Add(error);
        r.Log.Add(new SyncLogItem(DateTime.Now, action, path, 0, error));
    }

    /// <summary>Znacznik czasu folderów kopii (libvirt): sortuje się jak czas, bez znaków niedozwolonych w nazwach.</summary>
    public const string StampFormat = "yyyyMMdd-HHmmss";

    public static bool TryStamp(string name, out DateTime t) =>
        DateTime.TryParseExact(name, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out t);
}

/// <summary>
/// E5: migawki snappera na dysk kopii przez btrfs send / receive (pomocnik roota). Wysyła najnowszą migawkę -
/// przyrostowo od najnowszej, która jest już w celu i nadal w źródle - potem retencja odebranych kopii.
/// </summary>
public static class BtrfsBackup
{
    public static void Run(SyncJob job, SyncResult result, CancellationToken ct, IProgress<string>? progress)
    {
        var b = job.Backup!;
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        progress?.Report(L.T("Lista migawek…"));
        var snaps = RootHelper.List(b.Source, ct).Where(s => s.IsSnapper).ToList();
        if (snaps.Count == 0)
            throw new IOException(L.F("Brak migawek snappera w {0} (czy snapper ma konfigurację dla tego podwolumenu?).", b.Source));
        var received = RootHelper.Received(b.Target, ct).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var plan = Plan(snaps, received);
        if (plan.Send is { } send)
        {
            progress?.Report(plan.Parent is { } par
                ? L.F("Wysyłanie migawki {0} (przyrostowo od {1})…", send.Id, par.Id)
                : L.F("Wysyłanie migawki {0} (pełna)…", send.Id));
            var where = RootHelper.Send(send.Path, plan.Parent?.Path, b.Target, ct);
            result.Copied++;
            SyncBackups.Log(result, plan.Parent is { } p2 ? L.F("Wysłano migawkę (przyrostowo od {0})", p2.Id) : L.T("Wysłano migawkę (pełna)"), where);
            received.Add(send.Id);
        }
        else SyncBackups.Log(result, L.T("Najnowsza migawka jest już w kopii"), Path.Combine(b.Target, snaps[^1].Id));

        // Retencja odebranych: daty z listy snappera, a gdy migawki w źródle już nie ma - z folderu w celu.
        var created = snaps.Where(s => s.Created != null).ToDictionary(s => s.Id, s => s.Created!.Value.ToLocalTime());
        var items = received.Select(id => (id, created.TryGetValue(id, out var t) ? t : ReceivedTime(b.Target, id))).ToList();
        foreach (var id in SyncBackups.Gfs(items, b.KeepDaily, b.KeepWeekly, b.KeepMonthly, DateTime.Now))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                RootHelper.DeleteReceived(b.Target, id, ct);
                result.Deleted++;
                SyncBackups.Log(result, L.T("Usunięto starą kopię migawki, zgodnie z ustawieniem, ile ich trzymać"), Path.Combine(b.Target, id));
            }
            catch (IOException ex) { SyncBackups.Fail(result, L.T("Retencja"), Path.Combine(b.Target, id), ex.Message); }
        }
    }

    static DateTime ReceivedTime(string target, string id)
    {
        try { return Directory.GetLastWriteTime(Path.Combine(target, id)); }
        catch { return DateTime.MinValue; }
    }

    /// <summary>Co wysłać (null = najnowsza już jest w celu) i od której migawki przyrostowo (czysta logika, testowana).</summary>
    public static (BtrfsSnapshot? Send, BtrfsSnapshot? Parent) Plan(IReadOnlyList<BtrfsSnapshot> snapper, IReadOnlySet<string> received)
    {
        var ordered = snapper.OrderBy(s => s.Order).ToList();
        var newest = ordered[^1];
        if (received.Contains(newest.Id)) return (null, null);
        var parent = ordered.LastOrDefault(s => s.Order < newest.Order && received.Contains(s.Id));
        return (newest, parent);
    }
}

/// <summary>
/// Lewa strona pary czytana z migawki: prawdziwe położenie folderu i punkty montowania pod nim (ścieżki względne),
/// których migawka nie obejmuje.
/// </summary>
internal sealed record SnapshotOrigin(string LivePath, IReadOnlySet<string> Mounts);

/// <summary>
/// E5: źródło zadania folderowego czytane z migawki btrfs (spójny stan). Migawka powstaje przed analizą
/// (pomocnik roota), ścieżki lewej strony par prowadzą do niej, po przebiegu jest usuwana.
/// </summary>
public sealed class BtrfsSourceSnapshot : IDisposable
{
    /// <summary>Konfiguracja pomocnika (testy podmieniają).</summary>
    internal static string ConfigPath = RootHelper.ConfigPath;

    /// <summary>Tabela montowań (testy podmieniają).</summary>
    internal static Func<List<MountLine>> MountLines = MountTable.Read;

    public string Subvolume { get; }
    public string SnapshotPath { get; }
    bool _released;

    BtrfsSourceSnapshot(string subvolume, string snapshot)
    {
        Subvolume = subvolume;
        SnapshotPath = snapshot;
    }

    /// <summary>Dozwolone źródła z konfiguracji pomocnika (plik czytelny dla wszystkich).</summary>
    public static List<string> ConfiguredSources()
    {
        try
        {
            return File.ReadAllLines(ConfigPath)
                .Select(l => l.Split('#')[0].Trim())
                .Where(l => l.StartsWith("source=", StringComparison.Ordinal))
                .Select(l => l["source=".Length..].Trim())
                .Where(s => s.Length > 0).ToList();
        }
        catch { return new(); }
    }

    /// <summary>Podwolumen (najdłuższe dozwolone źródło), w którym leży folder, albo null.</summary>
    public static string? SubvolumeFor(string folder, IEnumerable<string> sources) =>
        sources.Where(s => s == "/" || folder == s || folder.StartsWith(s.TrimEnd('/') + "/", StringComparison.Ordinal))
            .OrderByDescending(s => s.Length).FirstOrDefault();

    /// <summary>Ścieżka folderu w migawce podwolumenu.</summary>
    public static string Map(string folder, string subvolume, string snapshot)
    {
        var rel = subvolume == "/" ? folder.TrimStart('/') : folder[subvolume.TrimEnd('/').Length..].TrimStart('/');
        return rel.Length == 0 ? snapshot : Path.Combine(snapshot, rel);
    }

    /// <summary>Błąd ustawienia (zadanie z „źródło z migawki”) albo null.</summary>
    public static string? Problem(SyncJob job)
    {
        if (!job.SnapshotSource) return null;
        if (!OperatingSystem.IsLinux()) return L.T("Źródło z migawki btrfs działa tylko na Linuksie.");
        if (job.Mode is SyncMode.TwoWay or SyncMode.Merge) return L.T("Źródło z migawki działa tylko w synchronizacji jednokierunkowej (lustro, aktualizacja).");
        var sources = ConfiguredSources();
        if (sources.Count == 0) return RootHelper.InstallHint;
        var subs = job.Pairs.Select(p => SubvolumeFor(p.Left.Trim(), sources)).Distinct().ToList();
        if (subs.Any(s => s == null)) return L.F("Pomocnik roota może robić migawki tylko tutaj: {0}, a folder źródłowy leży gdzie indziej. Zainstaluj pomocnika jeszcze raz i podaj ten folder po --source.", string.Join(", ", sources));
        if (subs.Count > 1) return L.T("Źródło z migawki: wszystkie foldery źródłowe muszą leżeć w jednym podwolumenie.");
        var sub = FsEntry.RealPath(subs[0]!);
        var mounts = MountLines().Select(m => m.Root).Where(m => m != sub && PathUtil.IsSameOrInside(m, sub)).ToList();
        foreach (var left in job.Pairs.Select(p => p.Left.Trim()).Where(Path.IsPathFullyQualified))
            if (mounts.Any(m => PathUtil.IsSameOrInside(FsEntry.RealPath(left), m)))
                return NotInSnapshot(left, subs[0]!);
        return null;
    }

    static string NotInSnapshot(string folder, string subvolume) =>
        L.F("Folder {0} leży na osobnym dysku albo podwolumenie - migawka {1} go nie obejmuje. Wyłącz „źródło z migawki” albo wskaż inne źródło.", folder, subvolume);

    /// <summary>Punkty montowania pod folderem (ścieżki względne): w migawce są w ich miejscu puste foldery.</summary>
    static HashSet<string> MountsUnder(string folder, IEnumerable<MountLine> mounts)
    {
        var prefix = FsEntry.RealPath(folder).TrimEnd('/') + "/";
        return mounts.Select(m => m.Root).Where(m => m.StartsWith(prefix, StringComparison.Ordinal))
            .Select(m => m[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Czy po drodze od migawki do folderu jest zagnieżdżony podwolumen (w migawce: pusty zaślepiony folder).</summary>
    static bool BehindSubvolume(string snapshot, string folder)
    {
        for (var d = folder; d != null && d.Length > snapshot.Length; d = Path.GetDirectoryName(d))
            if (IsSubvolumeStub(d)) return true;
        return false;
    }

    /// <summary>
    /// Zagnieżdżony podwolumen w migawce: folder o numerze i-węzła 2 (BTRFS_EMPTY_SUBVOL_DIR_OBJECTID). Pytać tylko
    /// o ścieżki w migawce - na innych systemach plików 2 to zwykły numer.
    /// </summary>
    internal static bool IsSubvolumeStub(string path) => UnixNative.Supported && UnixNative.Stat(path, follow: false, out var st) && st.Ino == 2;

    /// <summary>Tworzy migawkę i zwraca kopię zadania z lewą stroną par w migawce.</summary>
    public static (BtrfsSourceSnapshot Snapshot, SyncJob Job) Take(SyncJob job, CancellationToken ct)
    {
        if (Problem(job) is { } p) throw new InvalidOperationException(p);
        var sub = SubvolumeFor(job.Pairs[0].Left.Trim(), ConfiguredSources())!;
        var snap = RootHelper.Snapshot(sub, ct);
        var taken = new BtrfsSourceSnapshot(sub, snap);
        try
        {
            var mounts = MountLines();
            var copy = System.Text.Json.JsonSerializer.Deserialize<SyncJob>(System.Text.Json.JsonSerializer.Serialize(job))!;
            foreach (var pair in copy.Pairs)
            {
                var live = pair.Left.Trim();
                pair.Left = Map(live, sub, snap);
                if (BehindSubvolume(snap, pair.Left)) throw new IOException(NotInSnapshot(live, sub));
                pair.Snapshot = new SnapshotOrigin(live, MountsUnder(live, mounts));
            }
            copy.Before = null; // polecenia przed / po uruchamia wołający, raz
            copy.After = null;
            return (taken, copy);
        }
        catch
        {
            taken.Release();
            throw;
        }
    }

    /// <summary>Usuwa migawkę (raz; błąd tylko do dziennika - zostanie usunięta ręcznie albo przy kolejnej próbie).</summary>
    public string? Release()
    {
        if (_released) return null;
        _released = true;
        try
        {
            RootHelper.DeleteSnapshot(SnapshotPath);
            return null;
        }
        catch (Exception ex) { return L.F("Nie udało się usunąć migawki {0}: {1}", SnapshotPath, ex.Message); }
    }

    public void Dispose() => Release();
}
