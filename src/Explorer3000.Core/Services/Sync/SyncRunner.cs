using System.Text;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Wynik ostatniego uruchomienia zadania - osobny plik, żeby uruchomienie z harmonogramu nie nadpisywało konfiguracji.</summary>
public sealed class SyncStatus
{
    public DateTime LastRunUtc { get; set; }
    public bool Ok { get; set; }
    public string Summary { get; set; } = "";
    public bool Scheduled { get; set; }
}

/// <summary>
/// Uruchomienie zadania: blokada (to samo zadanie nie biegnie dwa razy naraz, np. z harmonogramu i z panelu),
/// plan, wykonanie, status i log. Wspólne dla panelu i trybu bez okna (<c>--sync &lt;id&gt;</c>).
/// </summary>
public static class SyncRunner
{
    public const string Flag = "--sync";

    static string StatusFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".status.json");
    public static string LogFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".log");
    static string LockFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".lock");

    /// <summary>Blokada zadania; null, gdy zadanie już trwa (w tym albo innym procesie).</summary>
    public static IDisposable? TryLock(SyncJob job)
    {
        try
        {
            Directory.CreateDirectory(SyncEngine.StateDir);
            return new FileStream(LockFile(job), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static SyncStatus? LoadStatus(SyncJob job)
    {
        try
        {
            var f = StatusFile(job);
            return File.Exists(f) ? JsonSerializer.Deserialize<SyncStatus>(File.ReadAllText(f)) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Zapisuje status i dopisuje przebieg do logu (log przycinany do ok. 1 MB).</summary>
    public static void Record(SyncJob job, SyncResult result, bool scheduled)
    {
        try
        {
            Directory.CreateDirectory(SyncEngine.StateDir);
            var status = new SyncStatus { LastRunUtc = DateTime.UtcNow, Ok = result.Ok, Summary = result.Summary(), Scheduled = scheduled };
            File.WriteAllText(StatusFile(job), JsonSerializer.Serialize(status));

            var sb = new StringBuilder();
            sb.AppendLine($"=== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {job.Name} ({ModeName(job.Mode)}{(scheduled ? ", z harmonogramu" : "")}) - {(result.Ok ? "OK" : "BŁĘDY")}, {result.Duration.TotalSeconds:0.#} s");
            sb.AppendLine(result.Summary());
            foreach (var e in result.Errors.Take(500)) sb.AppendLine("  ! " + e);
            if (result.Errors.Count > 500) sb.AppendLine($"  ... i {result.Errors.Count - 500} więcej");
            var log = LogFile(job);
            File.AppendAllText(log, sb.ToString());
            var info = new FileInfo(log);
            if (info.Length > 1_000_000)
            {
                var text = File.ReadAllText(log);
                File.WriteAllText(log, text[^500_000..]);
            }
        }
        catch { }
    }

    /// <summary>Pełne uruchomienie bez podglądu (harmonogram). Zwraca null, gdy zadanie już trwa.</summary>
    public static SyncResult? RunUnattended(SyncJob job, ISyncTrash trash, CancellationToken ct = default)
    {
        using var lk = TryLock(job);
        if (lk == null) return null;
        SyncResult result;
        try
        {
            var plan = SyncEngine.Plan(job, ct);
            result = SyncEngine.Execute(plan, trash, null, ct);
        }
        catch (OperationCanceledException)
        {
            result = new SyncResult { Cancelled = true };
        }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        Record(job, result, scheduled: true);
        return result;
    }

    /// <summary>Usuwa wszystko, co program zapisał o zadaniu (stan, status, log) - przy usunięciu zadania.</summary>
    public static void Forget(SyncJob job)
    {
        SyncEngine.ForgetState(job);
        foreach (var f in new[] { StatusFile(job), LogFile(job) })
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }

    public static string ModeName(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => "obustronna",
        SyncMode.Mirror => "lustrzana",
        SyncMode.Merge => "scalanie",
        _ => "uaktualnij",
    };

    /// <summary>Kolejność trybów w kreatorze.</summary>
    public static readonly SyncMode[] Modes = { SyncMode.Mirror, SyncMode.TwoWay, SyncMode.Merge, SyncMode.Update };

    public static string ModeGlyph(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => "⇄",
        SyncMode.Merge => "⇉",
        SyncMode.Update => "↗",
        _ => "→",
    };

    /// <summary>Strzałka między folderami pary w podpowiedziach: ⇄ gdy pliki płyną w obie strony, inaczej →.</summary>
    public static string PairArrow(SyncMode mode) => mode is SyncMode.TwoWay or SyncMode.Merge ? "⇄" : "→";

    public static string ModeTitle(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => "Obustronna",
        SyncMode.Merge => "Scalanie",
        SyncMode.Update => "Uaktualnij",
        _ => "Lustrzana",
    } + "  " + ModeGlyph(mode);

    public static string ModeDescription(SyncMode mode) => mode switch
    {
        SyncMode.TwoWay => "Zmiany z obu stron trafiają na drugą stronę. Usunięcie po jednej stronie usuwa plik po drugiej (do kosza). Gdy plik zmienił się po obu stronach, wygrywa nowszy.",
        SyncMode.Mirror => "Prawy folder staje się dokładną kopią lewego. Pliki, których nie ma po lewej, są usuwane z prawego (do kosza).",
        SyncMode.Merge => "Oba foldery dostają pliki z drugiej strony, których im brakuje. Gdy plik różni się po obu stronach, wygrywa nowszy (starsza wersja do kosza). Nic nie jest usuwane: plik skasowany po jednej stronie wraca z drugiej.",
        _ => "Nowe i nowsze pliki z lewego folderu trafiają do prawego. Nic nie jest usuwane.",
    };

    /// <summary>
    /// Nowe zadanie dla folderu z menu „Dodaj do synchronizacji”: lustrzana kopia do podfolderu o tej samej
    /// nazwie w pierwszym domyślnym katalogu (np. Dokumenty → D:\BACKUP\Dokumenty).
    /// </summary>
    public static SyncJob NewJobFor(string folder, IReadOnlyList<string> targets)
    {
        var name = FolderName(folder);
        var job = new SyncJob { Name = name, Mode = SyncMode.Mirror, Excludes = SyncJob.DefaultExcludes() };
        job.Pairs.Add(new SyncPair { Left = folder, Right = targets.Count > 0 ? TargetFor(folder, targets[0]) : "" });
        return job;
    }

    /// <summary>Podfolder w katalogu kopii nazwany jak folder źródłowy.</summary>
    public static string TargetFor(string folder, string targetRoot) => Path.Combine(targetRoot, FolderName(folder));

    /// <summary>Nazwa folderu; dla korzenia dysku litera („D:\” → „D”).</summary>
    public static string FolderName(string folder)
    {
        var trimmed = folder.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        if (name.Length == 0) name = trimmed.TrimEnd(':');
        return name.Length == 0 ? "kopia" : name;
    }

    /// <summary>Id zadania z linii poleceń: <c>--sync abc123</c>.</summary>
    public static string? JobIdFromArgs(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count - 1; i++)
            if (args[i].Equals(Flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
}
