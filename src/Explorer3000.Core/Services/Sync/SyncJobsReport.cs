using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Raport wszystkich zadań do Markdown (brief „kopie zapasowe”, punkt 7): konfiguracja i stan każdego zadania,
/// do wklejenia w dokumentację. Bez haseł - w zadaniach ich nie ma (hasła hostów i repozytoriów są w sejfie).
/// </summary>
public static class SyncJobsReport
{
    /// <summary>Plik, do którego trafia ostatni raport (nadpisywany przy każdym wygenerowaniu).</summary>
    public static string FilePath => Path.Combine(SyncEngine.StateDir, "zadania.md"); // i18n: bez tłumaczenia (nazwa pliku)

    /// <summary>Raport z bieżącym stanem zadań, zapisany do <see cref="FilePath"/> (ścieżka i treść).</summary>
    public static (string Path, string Markdown) Write(IEnumerable<SyncJob> jobs)
    {
        var md = Markdown(jobs, SyncRunner.LoadStatus, DateTime.Now, Environment.MachineName);
        Directory.CreateDirectory(SyncEngine.StateDir);
        File.WriteAllText(FilePath, md);
        return (FilePath, md);
    }

    /// <param name="status">Stan zadania (testy podają własny; w programie <see cref="SyncRunner.LoadStatus"/>).</param>
    public static string Markdown(IEnumerable<SyncJob> jobs, Func<SyncJob, SyncStatus?> status, DateTime nowLocal, string machine)
    {
        var list = jobs.OrderBy(j => j.Group ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var states = list.ToDictionary(j => j, status);
        var nowUtc = nowLocal.ToUniversalTime();
        var sb = new StringBuilder();
        sb.AppendLine(L.T("# Zadania synchronizacji i kopii"));
        sb.AppendLine();
        sb.AppendLine(L.T($"Komputer: {SyncReport.Escape(machine)} · stan na {nowLocal:yyyy-MM-dd HH:mm} · zadań: {list.Count}"));
        sb.AppendLine();
        if (list.Count == 0)
        {
            sb.AppendLine(L.T("Brak zadań."));
            return sb.ToString();
        }

        sb.AppendLine(L.T("| Zadanie | Grupa | Rodzaj | Harmonogram | Ostatnia udana | Ostatni wynik |"));
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var j in list)
        {
            var s = states[j];
            sb.Append("| ").Append(Cell(j.Name))
              .Append(" | ").Append(Cell(GroupText(j)))
              .Append(" | ").Append(Cell(j.IsFolders ? SyncRunner.ModeName(j.Mode) : SyncBackups.KindName(j.Kind)))
              .Append(" | ").Append(Cell(ScheduleText(j)))
              .Append(" | ").Append(Cell(LastSuccessText(j, s, nowUtc)))
              .Append(" | ").Append(Cell(OutcomeText(s)))
              .AppendLine(" |");
        }
        sb.AppendLine();

        foreach (var j in list) AppendJob(sb, j, states[j], nowUtc);
        return sb.ToString();
    }

    static void AppendJob(StringBuilder sb, SyncJob j, SyncStatus? s, DateTime nowUtc)
    {
        sb.Append("## ").AppendLine(SyncReport.Escape(j.Name));
        sb.AppendLine();
        sb.AppendLine(L.T($"- Identyfikator: {SyncReport.Code(j.Id)}"));
        if (!string.IsNullOrEmpty(j.Group)) sb.AppendLine(L.T($"- Grupa: {SyncReport.Escape(GroupText(j))}"));
        sb.AppendLine(L.T($"- Rodzaj: {(j.IsFolders ? SyncRunner.ModeName(j.Mode) : SyncBackups.KindName(j.Kind))}"));
        sb.AppendLine(L.T($"- Harmonogram: {SyncReport.Escape(ScheduleText(j))}"));
        if (j.RunOnTargetMount) sb.AppendLine(L.T("- Uruchamiane także po podłączeniu dysku celu"));
        sb.AppendLine();
        if (!j.IsFolders)
        {
            AppendBackup(sb, j);
            AppendState(sb, j, s, nowUtc);
            return;
        }

        sb.AppendLine(L.T("**Pary folderów**"));
        sb.AppendLine();
        foreach (var p in j.Pairs)
        {
            sb.Append($"- {SyncReport.Code(p.Left)} {SyncRunner.PairArrow(j.Mode)} {SyncReport.Code(p.Right)}");
            var marks = new[] { TargetText(p.LeftTarget, L.T("lewa")), TargetText(p.RightTarget, L.T("prawa")) }.Where(x => x != null);
            if (marks.Any()) sb.Append(" (").Append(string.Join("; ", marks)).Append(')');
            sb.AppendLine();
        }
        sb.AppendLine();

        sb.AppendLine(L.T("**Ustawienia**"));
        sb.AppendLine();
        sb.AppendLine(L.T($"- Usunięte i zastąpione pliki: {SyncReport.Escape(VersioningText(j))}"));
        sb.AppendLine(L.T($"- Limit usuwania: {(j.MaxDeletePercent == 0 ? L.T("bez limitu") : $"{j.MaxDeletePercent}%")}"));
        sb.AppendLine(L.T($"- Weryfikacja po kopiowaniu: {SyncVerification.Label(j.Verify)}"));
        if (j.IgnoreHourShift) sb.AppendLine(L.T("- Godzina różnicy = ten sam plik"));
        if (j.Sensitive) sb.AppendLine(L.T("- Dane wrażliwe: chmura tylko przez remote rclone typu crypt"));
        if (j.Pairs.Any(p => RclonePath.IsRclone(p.Left) || RclonePath.IsRclone(p.Right)))
            sb.AppendLine(L.T($"- Limity rclone: {j.RcloneTpsLimit} zapytań/s, {j.RcloneCheckers} równoległych sprawdzeń (0 = bez limitu)"));
        if (j.StaleAfterDays > 0) sb.AppendLine(L.T($"- Ostrzeżenie „nieaktualna” po {j.StaleAfterDays} dniach bez udanej kopii"));
        sb.AppendLine(L.T($"- Znaczniki celu: {(j.MarkTargets switch { true => L.T("tak"), false => L.T("nie"), null => L.T("jeszcze nie pytano") })}"));
        if (j.Excludes.Count > 0) sb.AppendLine(L.T($"- Wykluczenia: {string.Join(", ", j.Excludes.Select(SyncReport.Code))}"));
        if (j.Includes.Count > 0) sb.AppendLine(L.T($"- Tylko: {string.Join(", ", j.Includes.Select(SyncReport.Code))}"));
        if (j.Before is { IsSet: true } before) sb.AppendLine(L.T($"- Polecenie przed: {HookText(before)}"));
        if (j.After is { IsSet: true } after) sb.AppendLine(L.T($"- Polecenie po: {HookText(after)}"));
        if (j.SnapshotSource) sb.AppendLine(L.T("- Źródło czytane z migawki btrfs"));
        sb.AppendLine();
        AppendState(sb, j, s, nowUtc);
    }

    static void AppendBackup(StringBuilder sb, SyncJob j)
    {
        var b = j.Backup ?? new SyncBackupSettings();
        sb.AppendLine(L.T("**Kopia**"));
        sb.AppendLine();
        switch (j.Kind)
        {
            case SyncJobKind.BtrfsSend:
                sb.AppendLine(L.T($"- Podwolumen: {SyncReport.Code(b.Source)}"));
                sb.AppendLine(L.T($"- Folder kopii: {SyncReport.Code(b.Target)}"));
                break;
            case SyncJobKind.Libvirt:
                sb.AppendLine(L.T($"- Maszyna: {SyncReport.Code(b.Source)} ({SyncReport.Code(b.Connection)})"));
                sb.AppendLine(L.T($"- Folder kopii: {SyncReport.Code(b.Target)}"));
                break;
            case SyncJobKind.Restic:
                sb.AppendLine(L.T($"- Foldery: {string.Join(", ", b.Sources.Select(SyncReport.Code))}"));
                sb.AppendLine(L.T($"- Repozytorium: {SyncReport.Code(b.Target)}"));
                if (b.Check) sb.AppendLine(L.T("- Sprawdzanie repozytorium po kopii"));
                break;
        }
        sb.AppendLine(L.T($"- Retencja: {b.KeepDaily} dziennych, {b.KeepWeekly} tygodniowe, {b.KeepMonthly} miesięcznych"));
        if (j.Before is { IsSet: true } before) sb.AppendLine(L.T($"- Polecenie przed: {HookText(before)}"));
        if (j.After is { IsSet: true } after) sb.AppendLine(L.T($"- Polecenie po: {HookText(after)}"));
        sb.AppendLine();
    }

    static void AppendState(StringBuilder sb, SyncJob j, SyncStatus? s, DateTime nowUtc)
    {
        sb.AppendLine(L.T("**Stan**"));
        sb.AppendLine();
        if (s == null) sb.AppendLine(L.T("- Jeszcze nie uruchamiane"));
        else
        {
            sb.AppendLine(L.T($"- Ostatnie uruchomienie: {s.LastRunUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({(s.Scheduled ? L.T("z harmonogramu") : L.T("ręcznie"))}) - {OutcomeText(s)}"));
            if (s.Summary.Length > 0) sb.AppendLine(L.T($"- Podsumowanie: {SyncReport.Escape(s.Summary)}"));
            sb.AppendLine(L.T($"- Ostatnia udana: {LastSuccessText(j, s, nowUtc)}"));
        }
        sb.AppendLine();
    }

    static string GroupText(SyncJob j) => (j.Group ?? "").Replace("/", " › ");

    static string ScheduleText(SyncJob j) => j.IsScheduled ? j.DescribeSchedules() : L.T("tylko ręcznie");

    static string OutcomeText(SyncStatus? s) =>
        s == null ? "-" : SyncReport.StatusLabel(s.Outcome ?? (s.Ok ? "OK" : "błędy")); // i18n: bez tłumaczenia (kody wyniku)

    static string LastSuccessText(SyncJob j, SyncStatus? s, DateTime nowUtc)
    {
        var t = SyncFreshness.LastSuccessUtc(s);
        if (t == null) return L.T("jeszcze nie");
        var text = t.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        return SyncFreshness.IsStale(j, s, nowUtc) ? L.T($"{text} ⚠ nieaktualna") : text;
    }

    static string VersioningText(SyncJob j)
    {
        if (!j.Versioning) return L.T("do kosza");
        var where = string.IsNullOrWhiteSpace(j.VersioningFolder) ? L.T("folder wersji w folderze pary") : L.T($"folder wersji {j.VersioningFolder}");
        var keep = j.VersionGfs ? L.T($"dzienne {j.VersionKeepDaily} / tygodniowe {j.VersionKeepWeekly} / miesięczne {j.VersionKeepMonthly}")
            : j.VersionKeepDays == 0 ? L.T("bez limitu dni") : L.T($"{j.VersionKeepDays} dni");
        var size = j.VersionMaxMB > 0 ? L.T($", najwyżej {Fmt.Size(j.VersionMaxMB * 1024 * 1024)}") : "";
        return $"{where}, {keep}{size}";
    }

    static string? TargetText(SyncTargetIdentity? t, string side)
    {
        if (t == null) return null;
        var parts = new List<string>();
        if (t.Marker != null) parts.Add(L.T("znacznik"));
        if (t.FsUuid != null) parts.Add(L.T($"dysk {SyncReport.Code(t.FsUuid)}")); // w Windows „\\?\Volume{…}\”: bez kodu Markdown gubił ukośniki
        return parts.Count == 0 ? null : L.T($"{side} strona: {string.Join(", ", parts)}");
    }

    static string HookText(SyncHook h) =>
        SyncReport.Code((h.Program + " " + h.Arguments).Trim()) + L.T($", limit {h.TimeoutMinutes} min");

    /// <summary>Komórka tabeli: <see cref="SyncReport.Escape"/> zamienia też „|” i nowe linie, które psułyby wiersz.</summary>
    static string Cell(string text) => SyncReport.Escape(text);
}
