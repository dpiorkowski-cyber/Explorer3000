using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Jedno uruchomienie zadania w historii synchronizacji.</summary>
public sealed class SyncHistoryEntry
{
    public string JobId { get; set; } = "";
    public string JobName { get; set; } = "";
    /// <summary>Początek uruchomienia (czas lokalny).</summary>
    public DateTime Started { get; set; }
    public double Seconds { get; set; }
    /// <summary>Kod wyniku: „OK”, „błędy”, „przerwano” albo „wstrzymano” (<see cref="SyncReport.StatusWord"/>), zawsze po polsku.</summary>
    public string Status { get; set; } = "";
    public bool Scheduled { get; set; }
    /// <summary>Pliki skopiowane, zaktualizowane i usunięte.</summary>
    public int Files { get; set; }
    public int Folders { get; set; }
    public long Bytes { get; set; }
    public int Errors { get; set; }
    /// <summary>Nazwa pliku raportu w <see cref="SyncHistory.ReportsDir"/> (pusta, gdy nie udało się go zapisać).</summary>
    public string Report { get; set; } = "";

    [JsonIgnore] public string? ReportPath => Report.Length == 0 ? null : Path.Combine(SyncHistory.ReportsDir, Report);
    [JsonIgnore] public bool HasReport => ReportPath is { } p && File.Exists(p);
    [JsonIgnore] public TimeSpan Duration => TimeSpan.FromSeconds(Seconds);
    [JsonIgnore] public string StartedText => Started.ToString("yyyy-MM-dd HH:mm:ss");
    [JsonIgnore] public string DurationText => SyncReport.Duration(Duration);
    [JsonIgnore] public string SizeText => Bytes > 0 ? Fmt.Size(Bytes) : "";
    [JsonIgnore] public string FilesText => Files.ToString("N0");
    [JsonIgnore] public string StatusText => Status switch
    {
        "OK" => L.T("bez błędów"),
        "przerwano" => L.T("przerwano"),
        SyncReport.Held => L.T("wstrzymano (zabezpieczenie)"),
        _ => Errors > 0 ? L.T($"błędy ({Errors})") : L.T("błędy"),
    } + (Scheduled ? L.T(" · harmonogram") : "");
}

/// <summary>
/// Pozycja filtru zadań w oknie historii: grupa (wcięcie = poziom) albo zadanie. <see cref="Ids"/> = zadania, których
/// uruchomienia pokazać; null = wszystkie.
/// </summary>
public sealed record SyncJobChoice(string Name, int Depth, IReadOnlySet<string>? Ids, bool IsGroup = false)
{
    /// <summary>Tekst w liście: wcięcie spacjami pod grupą (grupy okno pogrubia).</summary>
    public string Display => new string(' ', Depth * 4) + Name;

    /// <summary>To samo zadanie albo grupa (wybór zostaje po przebudowie listy).</summary>
    public bool Same(SyncJobChoice? other) => other != null && IsGroup == other.IsGroup && Name == other.Name
        && (Ids == null ? other.Ids == null : other.Ids != null && Ids.SetEquals(other.Ids));
}

/// <summary>Filtr okna historii: okres i wynik uruchomienia (wspólny dla Windows i Linuksa).</summary>
public static class SyncHistoryFilter
{
    /// <summary>Okresy w kolejności listy w oknie: wszystko, dzisiaj, 7 dni, 30 dni.</summary>
    public static string[] Periods => new[] { L.T("Cały okres"), L.T("Dzisiaj"), L.T("Ostatnie 7 dni"), L.T("Ostatnie 30 dni") };
    /// <summary>
    /// Wyniki w kolejności listy: wszystkie, udane (bez błędów), nieudane (błędy, przerwane albo wstrzymane),
    /// wstrzymane przez zabezpieczenie.
    /// </summary>
    public static string[] Outcomes => new[] { L.T("Wszystkie wyniki"), L.T("Udane"), L.T("Nieudane"), L.T("Wstrzymane (zabezpieczenie)") };

    /// <param name="jobId">Tylko uruchomienia tego zadania; null = wszystkich.</param>
    public static List<SyncHistoryEntry> Apply(IEnumerable<SyncHistoryEntry> entries, int period, int outcome, DateTime now, string? jobId = null) =>
        Apply(entries, period, outcome, now, jobId == null ? null : new HashSet<string> { jobId });

    /// <param name="jobIds">Tylko uruchomienia tych zadań (grupa, wyniki szukania); null = wszystkich.</param>
    public static List<SyncHistoryEntry> Apply(IEnumerable<SyncHistoryEntry> entries, int period, int outcome, DateTime now, IReadOnlySet<string>? jobIds)
    {
        DateTime? from = period switch
        {
            1 => now.Date,
            2 => now.AddDays(-7),
            3 => now.AddDays(-30),
            _ => null,
        };
        return entries.Where(e =>
            (jobIds == null || jobIds.Contains(e.JobId)) &&
            (from == null || e.Started >= from) &&
            (outcome switch
            {
                1 => e.Status == "OK",
                2 => e.Status != "OK",
                3 => e.Status == SyncReport.Held,
                _ => true,
            })).ToList();
    }

    /// <summary>Pierwsza pozycja listy zadań w oknie historii.</summary>
    public static string AllJobs => L.T("Wszystkie zadania");

    /// <summary>
    /// Lista filtru zadań ułożona jak panel Synchronizacja: grupy (wybór = wszystkie zadania grupy i podgrup) z wciętymi
    /// zadaniami, na końcu „Usunięte zadania” z historii. <paramref name="search"/> (nazwa zadania albo grupy, bez
    /// wielkości liter) zostawia pasujące zadania z ich grupami; pierwsza pozycja to wtedy wszystkie pasujące.
    /// </summary>
    public static List<SyncJobChoice> JobTree(AppConfig cfg, IEnumerable<SyncHistoryEntry> entries, string? search)
    {
        var q = (search ?? "").Trim();
        bool Hit(string text) => q.Length == 0 || text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        var body = new List<SyncJobChoice>();
        var all = new HashSet<string>();

        // Zadania pasują same albo przez nazwę swojej grupy lub grupy nadrzędnej (wtedy wszystkie zadania tej grupy).
        IEnumerable<string> Matching(GroupNode<SyncJob> g, bool groupHit) =>
            g.Groups.SelectMany(sub => Matching(sub, groupHit || (q.Length > 0 && Hit(sub.Name))))
                .Concat(g.Items.Where(j => groupHit || Hit(j.Name)).Select(j => j.Id));

        void AddGroup(GroupNode<SyncJob> node, int depth, bool groupHit)
        {
            foreach (var g in node.Groups)
            {
                bool hit = groupHit || (q.Length > 0 && Hit(g.Name));
                var ids = Matching(g, hit).ToHashSet();
                if (ids.Count == 0) continue;
                body.Add(new SyncJobChoice(g.Name, depth, ids, IsGroup: true));
                AddGroup(g, depth + 1, hit);
            }
            foreach (var j in node.Items)
                if (groupHit || Hit(j.Name))
                {
                    body.Add(new SyncJobChoice(j.Name, depth, new HashSet<string> { j.Id }));
                    all.Add(j.Id);
                }
        }
        AddGroup(Trees.Sync(cfg).Build(), 0, false);

        // Usunięte zadania (zostały w historii): wpisy od najnowszych, więc pierwszy ma ostatnią nazwę.
        var known = cfg.SyncJobs.Select(j => j.Id).ToHashSet();
        var deleted = new List<SyncJobChoice>();
        var seen = new HashSet<string>();
        foreach (var e in entries)
            if (e.JobId.Length > 0 && !known.Contains(e.JobId) && seen.Add(e.JobId) && Hit(e.JobName))
            {
                deleted.Add(new SyncJobChoice(e.JobName, 1, new HashSet<string> { e.JobId }));
                all.Add(e.JobId);
            }
        if (deleted.Count > 0)
        {
            body.Add(new SyncJobChoice(L.T("Usunięte zadania"), 0, deleted.SelectMany(d => d.Ids!).ToHashSet(), IsGroup: true));
            body.AddRange(deleted);
        }

        var first = q.Length == 0
            ? new SyncJobChoice(AllJobs, 0, null)
            : new SyncJobChoice(L.T($"Wszystkie pasujące ({all.Count})"), 0, all);
        return body.Prepend(first).ToList();
    }

    /// <summary>Ostatnie uruchomienia zadania: ręczne, z harmonogramu i kilka najnowszych (wpisy od najnowszych).</summary>
    public static (SyncHistoryEntry? Manual, SyncHistoryEntry? Scheduled, List<SyncHistoryEntry> Recent) ForJob(IEnumerable<SyncHistoryEntry> entries, string jobId, int recent)
    {
        var mine = entries.Where(e => e.JobId == jobId).ToList();
        return (mine.FirstOrDefault(e => !e.Scheduled), mine.FirstOrDefault(e => e.Scheduled), mine.Take(recent).ToList());
    }

    /// <summary>Liczba stron (co najmniej jedna, także dla pustej listy).</summary>
    public static int Pages(int count) => Math.Max(1, (count + SyncHistory.PageSize - 1) / SyncHistory.PageSize);

    /// <summary>Opis stopki: „Pokazano 101–200 z 1 234 (wszystkich: 5 000)”.</summary>
    public static string Footer(int page, int filtered, int total)
    {
        if (total == 0) return L.T("Brak uruchomień. Historia zbiera synchronizacje od wersji 1.1 (z panelu i z harmonogramu).");
        if (filtered == 0) return L.T($"Żadne uruchomienie nie pasuje do filtru (wszystkich: {total:N0}).");
        int first = page * SyncHistory.PageSize + 1, last = Math.Min(filtered, (page + 1) * SyncHistory.PageSize);
        var text = L.T($"Pokazano {first:N0}–{last:N0} z {filtered:N0}");
        if (filtered != total) text += L.T($" (wszystkich: {total:N0})");
        return text + L.T(" · dwuklik pokazuje podsumowanie");
    }
}

/// <summary>
/// Historia synchronizacji wszystkich zadań: wiersz JSON na uruchomienie w <c>history.jsonl</c> i pełny raport
/// (z dziennikiem) w osobnym pliku <c>Reports/&lt;data&gt; &lt;zadanie&gt;.md</c>. Dopisują do niej i okno programu,
/// i uruchomienia z harmonogramu (osobny proces), dlatego każdy zapis to tylko dopisanie wiersza.
/// </summary>
public static class SyncHistory
{
    /// <summary>Wpisy w historii: kilka zadań co 5 minut daje ~1000 na dobę, a filtr okresu sięga 30 dni wstecz.</summary>
    public const int MaxEntries = 30_000;
    /// <summary>Wpisów na stronę w oknie historii.</summary>
    public const int PageSize = 100;
    public const int MaxReports = 300;
    public const long MaxReportBytes = 200L * 1024 * 1024;
    /// <summary>Wpisy dziennika w pliku raportu z jednego uruchomienia.</summary>
    public const int ReportEntries = 100_000;

    public static string HistoryFile => Path.Combine(SyncEngine.StateDir, "history.jsonl");
    public static string ReportsDir => Path.Combine(SyncEngine.StateDir, "Reports");

    /// <summary>Nowy wpis w tym procesie (okno historii odświeża się samo).</summary>
    public static event Action? Changed;

    static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Zapisuje raport i wpis historii. Zwraca wpis (także wtedy, gdy zapis pliku się nie udał).</summary>
    public static SyncHistoryEntry Add(SyncJob job, SyncResult r, bool scheduled, string reportMarkdown)
    {
        var e = new SyncHistoryEntry
        {
            JobId = job.Id,
            JobName = job.Name,
            Started = r.Started,
            Seconds = Math.Round(r.Duration.TotalSeconds, 1),
            Status = SyncReport.StatusWord(r),
            Scheduled = scheduled,
            Files = r.Copied + r.Overwritten + r.Deleted,
            Folders = r.CreatedDirs,
            Bytes = r.Bytes,
            Errors = r.Errors.Count,
        };
        try
        {
            Directory.CreateDirectory(ReportsDir);
            var name = ReportName(job, r.Started);
            File.WriteAllText(Path.Combine(ReportsDir, name), reportMarkdown, new UTF8Encoding(false));
            e.Report = name;
        }
        catch { }
        try
        {
            Directory.CreateDirectory(SyncEngine.StateDir);
            Append(HistoryFile, JsonSerializer.Serialize(e, Json) + "\n");
            Prune();
        }
        catch { }
        Changed?.Invoke();
        return e;
    }

    /// <summary>
    /// Kolejka piszących (też z innych procesów). Dopisanie w .NET na Linuksie nie jest niepodzielne (zapis pod wyliczoną
    /// wcześniej pozycją), więc dwa zadania kończące się naraz nadpisywały sobie wiersze historii. Czytający nie czekają.
    /// </summary>
    static FileStream? LockWriters(string file)
    {
        for (int i = 0; i < 200; i++)
        {
            try { return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1); }
            catch (IOException) { Thread.Sleep(20); }
        }
        return null; // coś trzyma blokadę od 4 s: lepiej dopisać bez niej niż zgubić wpis
    }

    /// <summary>Dopisanie z ponowieniem: drugi proces (harmonogram) może akurat pisać.</summary>
    internal static void Append(string file, string line)
    {
        using var gate = LockWriters(file);
        for (int i = 0; ; i++)
        {
            try
            {
                File.AppendAllText(file, line, new UTF8Encoding(false));
                return;
            }
            catch (IOException) when (i < 10)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Nazwa pliku raportu: data i nazwa zadania, bez znaków niedozwolonych w nazwach plików.</summary>
    public static string ReportName(SyncJob job, DateTime started)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }).ToHashSet();
        var safe = new string(job.Name.Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (safe.Length > 60) safe = safe[..60].Trim();
        if (safe.Length == 0) safe = job.Id;
        var baseName = $"{started:yyyy-MM-dd HHmmss} {safe}";
        var name = baseName + ".md";
        for (int i = 2; File.Exists(Path.Combine(ReportsDir, name)); i++) name = $"{baseName} ({i}).md";
        return name;
    }

    /// <summary>
    /// Znacznik pliku historii (czas zapisu i długość): okno historii odświeża się przy każdej aktywacji,
    /// a przy kilku tysiącach wpisów nie ma sensu czytać pliku, który się nie zmienił.
    /// </summary>
    public static (DateTime, long) Stamp()
    {
        try
        {
            var fi = new FileInfo(HistoryFile);
            return fi.Exists ? (fi.LastWriteTimeUtc, fi.Length) : default;
        }
        catch { return default; }
    }

    /// <summary>Wszystkie wpisy, najnowsze pierwsze. Uszkodzone wiersze są pomijane.</summary>
    public static List<SyncHistoryEntry> Load()
    {
        var list = new List<SyncHistoryEntry>();
        try
        {
            if (!File.Exists(HistoryFile)) return list;
            using var fs = new FileStream(HistoryFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (sr.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                try
                {
                    if (JsonSerializer.Deserialize<SyncHistoryEntry>(line, Json) is { } e) list.Add(e);
                }
                catch { }
            }
        }
        catch { }
        return list.OrderByDescending(e => e.Started).ToList();
    }

    /// <summary>Przycina historię do <see cref="MaxEntries"/> (z zapasem, żeby nie przepisywać pliku przy każdym uruchomieniu) i stare raporty.</summary>
    static void Prune()
    {
        try
        {
            // Wiersz ma kilkaset bajtów: mniejszego pliku nie ma po co liczyć przy każdym uruchomieniu.
            if (new FileInfo(HistoryFile).Length >= MaxEntries * 150L)
            {
                using var gate = LockWriters(HistoryFile);
                var lines = File.ReadAllLines(HistoryFile).Where(l => l.Length > 0).ToList();
                if (lines.Count > MaxEntries + 100)
                {
                    // Przez plik obok: przerwany zapis (pełny dysk) zostawia starą historię.
                    File.WriteAllLines(HistoryFile + ".tmp", lines.Skip(lines.Count - MaxEntries), new UTF8Encoding(false));
                    File.Move(HistoryFile + ".tmp", HistoryFile, overwrite: true);
                }
            }
        }
        catch { }
        PruneReports(ReportsDir, MaxReports, MaxReportBytes);
    }

    /// <summary>Zostawia najnowsze raporty: najwyżej <paramref name="maxFiles"/> plików i <paramref name="maxBytes"/> razem.</summary>
    public static void PruneReports(string dir, int maxFiles, long maxBytes)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            var files = new DirectoryInfo(dir).GetFiles("*.md").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            for (int i = 0; i < files.Count; i++)
            {
                total += files[i].Length;
                if (i >= maxFiles || (i > 0 && total > maxBytes))
                {
                    try { files[i].Delete(); } catch { }
                }
            }
        }
        catch { }
    }
}
