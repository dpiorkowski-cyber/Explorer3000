using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// „Ostatni sukces” i kopia nieaktualna (brief kopii 4.7) oraz obowiązkowy podgląd przed pierwszym przebiegiem
/// z harmonogramu (4.3). Czysta logika na statusie zadania.
/// </summary>
public static class SyncFreshness
{
    /// <summary>
    /// Ostatnie udane uruchomienie (wynik „OK”). Status sprzed 1.5 nie ma tego pola: wtedy ostatnie ręczne /
    /// automatyczne uruchomienie, o ile było udane.
    /// </summary>
    public static DateTime? LastSuccessUtc(SyncStatus? s)
    {
        if (s == null) return null;
        if (s.LastSuccessUtc is { } t) return t;
        DateTime? best = null;
        void Take(DateTime? at, bool? ok)
        {
            if (at is { } a && ok == true && (best == null || a > best)) best = a;
        }
        Take(s.LastManualUtc, s.LastManualOk);
        Take(s.LastScheduledUtc, s.LastScheduledOk);
        if (s.Outcome is null or "OK") Take(s.LastRunUtc, s.Ok);
        return best;
    }

    /// <summary>
    /// Po ilu dniach bez udanej kopii zadanie jest „nieaktualne”: z zadania, a gdy 0 - z harmonogramu (co kilka
    /// minut / godzin / codziennie: 2 dni, co tydzień: 9 dni, tylko przy logowaniu: 7 dni). Null = bez ostrzeżeń
    /// (zadanie bez harmonogramu i bez własnego progu).
    /// </summary>
    public static TimeSpan? StaleAfter(SyncJob job)
    {
        if (job.StaleAfterDays > 0) return TimeSpan.FromDays(job.StaleAfterDays);
        if (!job.IsScheduled) return null;
        int days = job.Schedules.Min(s => s.Kind switch
        {
            SyncScheduleKind.Weekly => 9,
            SyncScheduleKind.AtLogon => 7,
            _ => 2,
        });
        return TimeSpan.FromDays(days);
    }

    /// <summary>
    /// Czy kopia jest nieaktualna: za długo od ostatniego sukcesu, albo zadanie już biegło, a sukcesu nie było
    /// nigdy. Zadanie, które jeszcze nie biegło, ma tyle samo czasu od utworzenia (harmonogram mógł nigdy nie ruszyć).
    /// </summary>
    public static bool IsStale(SyncJob job, SyncStatus? status, DateTime nowUtc)
    {
        if (StaleAfter(job) is not { } limit) return false;
        if (status == null) return job.CreatedUtc is { } created && nowUtc - created > limit;
        return LastSuccessUtc(status) is not { } ok || nowUtc - ok > limit;
    }

    /// <summary>
    /// Harmonogram nie zmienia niczego, dopóki zadanie nie przeszło raz z okna (z listą zmian do przejrzenia)
    /// albo nie miało wcześniej udanego przebiegu (zadania sprzed 1.5).
    /// </summary>
    public static bool NeedsFirstPreview(SyncStatus? status) => LastSuccessUtc(status) == null && status?.LastManualUtc == null;

    public static string FirstPreviewMessage => L.T("Zadanie nie było jeszcze uruchomione z okna. Uruchom je raz ręcznie (▶) i przejrzyj listę zmian - do tego czasu harmonogram niczego nie kopiuje ani nie usuwa.");

    /// <summary>„3 dni temu”, „5 godzin temu” - do panelu i powiadomień.</summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var d = nowUtc - utc;
        if (d.TotalHours < 1) return L.T("przed chwilą");
        if (d.TotalDays < 1) return L.T($"{(int)d.TotalHours} godz. temu");
        return (int)d.TotalDays == 1 ? L.T("1 dzień temu") : L.T($"{(int)d.TotalDays} dni temu");
    }
}
