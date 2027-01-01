using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Jak pokazać stan zadania: zwykły, ostrzeżenie (żółte) albo coś, co wymaga działania (czerwone).</summary>
public enum SyncStateKind { Plain, Warning, Bad }

/// <summary>
/// Stan zadania jednym krótkim zdaniem, do drugiej linii wiersza w panelu: „wczoraj 21:00, bez błędów”, „nieudana od
/// 9 dni”, „tylko ręcznie”. Wspólne dla obu systemów. Mowa o synchronizacji, stąd rodzaj żeński.
/// </summary>
public readonly record struct SyncStateText(string Text, SyncStateKind Kind)
{
    public static SyncStateText Of(SyncJob job, SyncStatus? s, DateTime nowUtc)
    {
        if (SyncFreshness.IsStale(job, s, nowUtc))
        {
            if (s == null) return new(L.T("jeszcze ani razu nie ruszyła"), SyncStateKind.Bad);
            if (SyncFreshness.LastSuccessUtc(s) is not { } good) return new(L.T("ani razu się nie udała"), SyncStateKind.Bad);
            int days = Math.Max(1, (int)(nowUtc - good).TotalDays);
            var ago = days == 1 ? L.T("1 dnia") : L.T($"{days} dni");
            // Ostatni przebieg się nie powiódł albo nowszych w ogóle nie było (komputer wyłączony, zepsuty harmonogram).
            return new(s.LastRunUtc > good.AddSeconds(1) ? L.T($"nieudana od {ago}") : L.T($"nie ruszyła od {ago}"), SyncStateKind.Bad);
        }
        if (job.IsScheduled && SyncFreshness.NeedsFirstPreview(s)) return new(L.T("czeka, kliknij ▶"), SyncStateKind.Warning);
        if (s == null) return new(L.T("tylko ręcznie"), SyncStateKind.Plain);
        var at = At(s.LastRunUtc.ToLocalTime(), nowUtc.ToLocalTime());
        return s switch
        {
            { Outcome: SyncReport.Held } => new(L.T($"{at}, wstrzymana"), SyncStateKind.Warning),
            { Outcome: "przerwano" } => new(L.T($"{at}, przerwana"), SyncStateKind.Warning), // i18n: bez tłumaczenia (kod wyniku)
            { Ok: false } => new(L.T($"{at}, z błędami"), SyncStateKind.Bad),
            _ => new(L.T($"{at}, bez błędów"), SyncStateKind.Plain),
        };
    }

    /// <summary>To samo o harmonogramie systemu (kopie spoza programu).</summary>
    public static SyncStateText Of(SystemTimer t, DateTime now)
    {
        var at = t.LastAt is { } d ? At(d, now) : null;
        return t.StatusKey switch
        {
            "RUN" => new(L.T("trwa"), SyncStateKind.Plain),
            "ERR" => new(at == null ? L.T("z błędami") : L.T($"{at}, z błędami"), SyncStateKind.Bad),
            "OK" => new(at == null ? L.T("bez błędów") : L.T($"{at}, bez błędów"), SyncStateKind.Plain),
            _ => new(at ?? L.T("jeszcze ani razu nie ruszyła"), SyncStateKind.Plain),
        };
    }

    /// <summary>„dziś 21:00”, „wczoraj 12:15”, dalej „28.12 21:00”, a po pół roku sama data z rokiem.</summary>
    static string At(DateTime t, DateTime now)
    {
        string at = t.ToString("HH:mm");
        if (t.Date == now.Date) return L.T($"dziś {at}");
        if (t.Date == now.Date.AddDays(-1)) return L.T($"wczoraj {at}");
        return t.ToString((now - t).Duration().TotalDays < 180 ? "dd.MM HH:mm" : "dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }
}
