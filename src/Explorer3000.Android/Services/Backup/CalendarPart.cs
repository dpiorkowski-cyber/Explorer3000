using System.Text;
using Android;
using Android.App;
using Android.Content;
using Android.Provider;
using Explorer3000.Android.Ui;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Kalendarze: wszystkie wydarzenia ze wszystkich kalendarzy telefonu w jednym pliku iCalendar (RFC 5545, czasy w UTC,
/// strefa wydarzenia w X-E3K-TIMEZONE - żeby powtarzanie trzymało godzinę po zmianie czasu). Przywracanie dodaje
/// wydarzenia (z przypomnieniami i zmienionymi wystąpieniami) do wybranego kalendarza i pomija te, które już w nim są.
/// </summary>
sealed class CalendarPart : IBackupPart
{
    const string FileName = "kalendarze.ics";

    /// <summary>Konto kalendarza lokalnego (tylko w telefonie), do którego przywracanie może dodać wydarzenia.</summary>
    const string LocalAccount = "Explorer3000";

    /// <summary>Kolumny CalendarContract (stałe nazwy z API Androida).</summary>
    static class Col
    {
        public const string Id = "_id";
        public const string CalendarId = "calendar_id";
        public const string DisplayName = "calendar_displayName";
        public const string Name = "name";
        public const string AccountName = "account_name";
        public const string AccountType = "account_type";
        public const string Color = "calendar_color";
        public const string AccessLevel = "calendar_access_level";
        public const string OwnerAccount = "ownerAccount";
        public const string Visible = "visible";
        public const string SyncEvents = "sync_events";
        public const string Uid = "uid2445";
        public const string Title = "title";
        public const string Description = "description";
        public const string Location = "eventLocation";
        public const string Start = "dtstart";
        public const string End = "dtend";
        public const string Duration = "duration";
        public const string AllDay = "allDay";
        public const string RRule = "rrule";
        public const string RDate = "rdate";
        public const string ExRule = "exrule";
        public const string ExDate = "exdate";
        public const string Status = "eventStatus";
        public const string Availability = "availability";
        public const string Timezone = "eventTimezone";
        public const string HasAlarm = "hasAlarm";
        public const string Deleted = "deleted";
        public const string OriginalId = "original_id";
        public const string OriginalInstanceTime = "originalInstanceTime";
        public const string OriginalAllDay = "originalAllDay";
        public const string EventId = "event_id";
        public const string Minutes = "minutes";
        public const string Method = "method";
    }

    const int AccessContributor = 500, AccessOwner = 700;
    const int StatusTentative = 0, StatusConfirmed = 1, StatusCanceled = 2;
    const int AvailabilityBusy = 0, AvailabilityFree = 1;
    const int MethodAlert = 1;

    public string Id => "calendar";
    public string Title => L.T("Kalendarze");
    public string Description => L.T("Wydarzenia z Twoich kalendarzy (bez świąt i urodzin) w pliku iCalendar (.ics). Przywracanie dodaje je do wybranego kalendarza i pomija te, które już w nim są.");
    public string[] ExportPermissions => new[] { Manifest.Permission.ReadCalendar };
    public string[] RestorePermissions => new[] { Manifest.Permission.ReadCalendar, Manifest.Permission.WriteCalendar };
    public string[] Files => new[] { FileName };

    // ---------------------------------------------------------------- kopia

    sealed record CalendarInfo(string Name, int Color, string AccountType);

    sealed record EventRow(long Id, long CalendarId, string? Uid, string? Title, string? Description, string? Location,
        long Start, long? End, string? Duration, bool AllDay, string? RRule, string? RDate, string? ExRule, string? ExDate,
        int? Status, int? Availability, string? Timezone, long? OriginalId, long? OriginalTime, bool OriginalAllDay);

    public string Export(BackupExportContext ctx)
    {
        var cr = Application.Context.ContentResolver!;
        ctx.Progress(null, L.T("Kalendarze: odczyt wydarzeń…"));
        var calendars = ReadCalendars(cr);
        // Tylko kalendarze z prawem zapisu: tylko do odczytu (święta, urodziny z kontaktów, subskrypcje) odtwarza ich
        // źródło, a dodane do innego kalendarza tylko by się dublowały.
        var events = ReadEvents(cr, ctx.Token).Where(e => calendars.ContainsKey(e.CalendarId)).ToList();
        var reminders = ReadReminders(cr);

        // UID: z dostawcy albo stały, z konta, kalendarza i numeru wydarzenia. Zmienione wystąpienie dostaje UID
        // wydarzenia powtarzanego i RECURRENCE-ID.
        var uids = events.ToDictionary(e => e.Id, e => string.IsNullOrWhiteSpace(e.Uid)
            ? $"e3k-{calendars.GetValueOrDefault(e.CalendarId)?.AccountType ?? "local"}-{e.CalendarId}-{e.Id}@explorer3000"
            : e.Uid!);
        var byId = events.ToDictionary(e => e.Id);
        var stamp = Ics.FormatUtc(DateTime.UtcNow);

        using (var w = new StreamWriter(Path.Combine(ctx.Dir, FileName), false, new UTF8Encoding(false)))
        {
            Ics.WriteLine(w, "BEGIN:VCALENDAR");
            Ics.WriteLine(w, "PRODID:-//Explorer3000//Android//PL");
            Ics.WriteLine(w, "VERSION:2.0");
            Ics.WriteLine(w, "CALSCALE:GREGORIAN");
            int done = 0;
            foreach (var e in events)
            {
                ctx.Token.ThrowIfCancellationRequested();
                if (done++ % 50 == 0)
                    ctx.Progress((double)done / events.Count, L.T($"Kalendarze: {done} / {events.Count}"));
                EventRow? master = e.OriginalId is long o && byId.TryGetValue(o, out var m) ? m : null;
                WriteEvent(w, e, master, master != null ? uids[master.Id] : uids[e.Id], stamp,
                    calendars.GetValueOrDefault(e.CalendarId), reminders.GetValueOrDefault(e.Id));
            }
            Ics.WriteLine(w, "END:VCALENDAR");
        }

        int n = events.Count, cals = events.Select(e => e.CalendarId).Distinct().Count();
        ctx.Progress(1, L.T($"Kalendarze: {n} / {n}"));
        return L.T($"{n} {L.Pl(n, "wydarzenie", "wydarzenia", "wydarzeń")} w {cals} {L.Pl(cals, "kalendarzu", "kalendarzach", "kalendarzach")}");
    }

    /// <summary>Kalendarze z prawem zapisu: nazwa do X-E3K-CALENDAR („Nazwa (konto)”), kolor i rodzaj konta (do UID).</summary>
    static Dictionary<long, CalendarInfo> ReadCalendars(ContentResolver cr)
    {
        var result = new Dictionary<long, CalendarInfo>();
        using var c = cr.Query(CalendarContract.Calendars.ContentUri!,
            new[] { Col.Id, Col.DisplayName, Col.AccountName, Col.AccountType, Col.Color },
            Col.AccessLevel + ">=?", new[] { AccessContributor.ToString() }, null);
        while (c != null && c.MoveToNext())
        {
            var name = Str(c, 1) ?? "";
            var account = Str(c, 2);
            result[c.GetLong(0)] = new CalendarInfo(string.IsNullOrEmpty(account) || account == name ? name : $"{name} ({account})",
                c.IsNull(4) ? 0 : c.GetInt(4), Str(c, 3) ?? "local");
        }
        return result;
    }

    /// <summary>Nieusunięte wydarzenia, najpierw zwykłe i powtarzane, potem ich zmienione wystąpienia.</summary>
    static List<EventRow> ReadEvents(ContentResolver cr, CancellationToken token)
    {
        var list = new List<EventRow>();
        string[] projection =
        {
            Col.Id, Col.CalendarId, Col.Uid, Col.Title, Col.Description, Col.Location, Col.Start, Col.End, Col.Duration,
            Col.AllDay, Col.RRule, Col.RDate, Col.ExRule, Col.ExDate, Col.Status, Col.Availability, Col.Timezone,
            Col.OriginalId, Col.OriginalInstanceTime, Col.OriginalAllDay,
        };
        using var c = cr.Query(CalendarContract.Events.ContentUri!, projection, Col.Deleted + "=0", null, null);
        while (c != null && c.MoveToNext())
        {
            token.ThrowIfCancellationRequested();
            if (c.IsNull(6)) continue; // bez początku nie ma czego zapisać
            list.Add(new EventRow(c.GetLong(0), c.GetLong(1), Str(c, 2), Str(c, 3), Str(c, 4), Str(c, 5), c.GetLong(6),
                Long(c, 7), Str(c, 8), Int(c, 9) == 1, Str(c, 10), Str(c, 11), Str(c, 12), Str(c, 13), Int(c, 14),
                Int(c, 15), Str(c, 16), Long(c, 17), Long(c, 18), Int(c, 19) == 1));
        }
        return list.OrderBy(e => e.OriginalId != null).ToList();
    }

    /// <summary>Przypomnienia (minuty przed początkiem) według wydarzenia.</summary>
    static Dictionary<long, List<int>> ReadReminders(ContentResolver cr)
    {
        var result = new Dictionary<long, List<int>>();
        using var c = cr.Query(CalendarContract.Reminders.ContentUri!, new[] { Col.EventId, Col.Minutes }, null, null, null);
        while (c != null && c.MoveToNext())
        {
            if (c.IsNull(0) || c.IsNull(1)) continue;
            int minutes = c.GetInt(1);
            if (minutes < 0) continue; // -1 = domyślne konta, bez konkretnego czasu
            var id = c.GetLong(0);
            if (!result.TryGetValue(id, out var list)) result[id] = list = new List<int>();
            if (!list.Contains(minutes)) list.Add(minutes);
        }
        return result;
    }

    static void WriteEvent(TextWriter w, EventRow e, EventRow? master, string uid, string stamp, CalendarInfo? calendar,
        List<int>? reminders)
    {
        void Line(string line) => Ics.WriteLine(w, line);
        void Text(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) Line(name + ":" + Ics.Escape(value));
        }
        string Time(long ms, bool date) => date ? ";VALUE=DATE:" + Ics.FormatDate(Ics.FromMillis(ms)) : ":" + Ics.FormatUtc(Ics.FromMillis(ms));

        Line("BEGIN:VEVENT");
        Line("UID:" + Ics.Escape(uid));
        Line("DTSTAMP:" + stamp);
        if (calendar != null)
        {
            Text("X-E3K-CALENDAR", calendar.Name);
            Line($"X-E3K-CALENDAR-COLOR:#{calendar.Color & 0xFFFFFF:X6}");
        }
        if (!e.AllDay && !string.IsNullOrEmpty(e.Timezone)) Text("X-E3K-TIMEZONE", e.Timezone);
        Line("DTSTART" + Time(e.Start, e.AllDay));

        bool recurring = master == null && (!string.IsNullOrEmpty(e.RRule) || !string.IsNullOrEmpty(e.RDate));
        long length = Ics.TryParseDuration(e.Duration, out var s) ? s * 1000
            : e.End is long end ? end - e.Start
            : e.AllDay ? 86400_000 : 0;
        if (recurring) Line("DURATION:" + Ics.FormatDuration(Math.Max(0, length / 1000)));
        else Line("DTEND" + Time(e.End ?? e.Start + Math.Max(0, length), e.AllDay));

        if (master != null && e.OriginalTime is long instance)
            Line("RECURRENCE-ID" + Time(instance, e.OriginalAllDay || master.AllDay));

        Text("SUMMARY", e.Title);
        Text("DESCRIPTION", e.Description);
        Text("LOCATION", e.Location);
        if (master == null)
        {
            if (!string.IsNullOrEmpty(e.RRule)) Line("RRULE:" + e.RRule.Trim());
            if (!string.IsNullOrEmpty(e.ExRule)) Line("EXRULE:" + e.ExRule.Trim());
            WriteDates(w, "RDATE", ProviderDates(e.RDate, e.Timezone), e.AllDay);
            WriteDates(w, "EXDATE", ProviderDates(e.ExDate, e.Timezone), e.AllDay);
        }
        switch (e.Status)
        {
            case StatusTentative: Line("STATUS:TENTATIVE"); break;
            case StatusConfirmed: Line("STATUS:CONFIRMED"); break;
            case StatusCanceled: Line("STATUS:CANCELLED"); break;
        }
        Line(e.Availability == AvailabilityFree ? "TRANSP:TRANSPARENT" : "TRANSP:OPAQUE");
        foreach (var minutes in reminders ?? new List<int>())
        {
            Line("BEGIN:VALARM");
            Line("ACTION:DISPLAY");
            Line("DESCRIPTION:" + Ics.Escape(string.IsNullOrEmpty(e.Title) ? "Explorer3000" : e.Title));
            Line("TRIGGER:" + Ics.FormatDuration(-minutes * 60L));
            Line("END:VALARM");
        }
        Line("END:VEVENT");
    }

    static void WriteDates(TextWriter w, string name, List<DateTime> dates, bool allDay)
    {
        if (dates.Count == 0) return;
        Ics.WriteLine(w, allDay
            ? name + ";VALUE=DATE:" + string.Join(",", dates.Select(Ics.FormatDate))
            : name + ":" + string.Join(",", dates.Select(Ics.FormatUtc)));
    }

    /// <summary>
    /// Daty RDATE/EXDATE z dostawcy: wiersze „[TZID;]wartość,wartość” (kilka wierszy rozdziela \n). Wartości bez strefy
    /// są w strefie wydarzenia.
    /// </summary>
    static List<DateTime> ProviderDates(string? value, string? eventZone)
    {
        var result = new List<DateTime>();
        if (string.IsNullOrWhiteSpace(value)) return result;
        foreach (var raw in value.Split('\n'))
        {
            var line = raw.Trim();
            string? zone = eventZone;
            int semi = line.IndexOf(';');
            if (semi >= 0)
            {
                zone = line[..semi];
                line = line[(semi + 1)..];
            }
            foreach (var v in line.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Ics.TryParseTime(v, zone ?? "UTC", out var utc, out _)) result.Add(utc);
        }
        return result;
    }

    // ---------------------------------------------------------------- przywracanie

    /// <summary>Wydarzenie z pliku, gotowe do wstawienia (czasy w milisekundach UTC).</summary>
    sealed class Item
    {
        public string? Uid;
        public string? Title, Description, Location;
        public long Start;
        public long? End, DurationSeconds;
        public bool AllDay;
        public string Timezone = "UTC";
        public string? RRule, RDate, ExRule, ExDate;
        public int? Status;
        public bool Free;
        public readonly List<int> Reminders = new();
        public long? RecurrenceId;

        public bool Recurring => RecurrenceId == null && (RRule != null || RDate != null);

        public long LengthMs => DurationSeconds is long d ? d * 1000
            : End is long e ? Math.Max(0, e - Start)
            : AllDay ? 86400_000 : 0;
    }

    sealed record Target(long Id, string Name);

    sealed class Result
    {
        public int Added, Skipped, Failed;
        public bool Cancelled;
        public string? FirstError;
    }

    public async Task<string?> RestoreAsync(BackupRestoreContext ctx)
    {
        if (!await Permissions.RequestAsync(RestorePermissions))
        {
            if (await Dialogs.ConfirmAsync(Title,
                    L.T("Bez dostępu do kalendarza nie da się przywrócić wydarzeń. Zezwól na dostęp w ustawieniach aplikacji (Uprawnienia → Kalendarz) i spróbuj jeszcze raz."),
                    L.T("Ustawienia aplikacji")))
                Permissions.OpenAppSettings();
            return null;
        }
        var path = Path.Combine(ctx.Dir, FileName);
        if (!File.Exists(path))
        {
            await Dialogs.MessageAsync(Title, L.T("W kopii nie ma pliku z kalendarzami."));
            return null;
        }

        var cr = Application.Context.ContentResolver!;
        List<Item> items;
        List<Target> targets;
        try
        {
            items = await Task.Run(() => ParseFile(path));
            targets = await Task.Run(() => WritableCalendars(cr));
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(Title, L.T($"Nie da się odczytać kopii kalendarzy: {ex.Message}"));
            return null;
        }
        if (items.Count == 0)
        {
            await Dialogs.MessageAsync(Title, L.T("Kopia nie zawiera wydarzeń."));
            return null;
        }

        var options = new List<string> { L.T("Nowy kalendarz w telefonie „Explorer3000 - przywrócone”") };
        options.AddRange(targets.Select(t => t.Name));
        int chosen = await Dialogs.ChooseAsync(L.T($"Dokąd przywrócić wydarzenia ({items.Count})?"), options);
        if (chosen < 0) return null;

        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(L.T("Przywracanie kalendarzy"), cts);
        Result result;
        try
        {
            result = await Task.Run(() =>
            {
                long calendarId = chosen == 0 ? LocalCalendar(cr) : targets[chosen - 1].Id;
                return Insert(cr, calendarId, items, progress.Report, cts.Token);
            });
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(Title, L.T($"Nie udało się przywrócić wydarzeń: {ex.Message}"));
            return null;
        }
        finally
        {
            progress.Close();
        }

        var summary = L.T($"Dodane wydarzenia: {result.Added}, pominięte (już były w kalendarzu): {result.Skipped}, błędy: {result.Failed}.");
        if (result.Cancelled) summary += " " + L.T("Przerwano.");
        if (result.FirstError != null) summary += "\n" + L.T($"Pierwszy błąd: {result.FirstError}");
        return summary;
    }

    /// <summary>Wydarzenia z pliku .ics (także z innych programów: strefy TZID, daty dzienne, przypomnienia).</summary>
    static List<Item> ParseFile(string path)
    {
        var items = new List<Item>();
        var roots = Ics.Parse(File.ReadAllText(path));
        foreach (var ev in roots.SelectMany(r => r.Name == "VEVENT" ? new[] { r } : r.Children.Where(c => c.Name == "VEVENT")))
            if (ParseEvent(ev) is { } item) items.Add(item);
        return items;
    }

    static Item? ParseEvent(IcsComponent ev)
    {
        if (ev.Get("DTSTART") is not { } start
            || !Ics.TryParseTime(start.Value, start.Param("TZID"), out var startUtc, out var allDay))
            return null;
        var item = new Item
        {
            Uid = ev.Get("UID")?.Text.Trim() is { Length: > 0 } uid ? uid : null,
            Title = ev.Get("SUMMARY")?.Text,
            Description = ev.Get("DESCRIPTION")?.Text,
            Location = ev.Get("LOCATION")?.Text,
            Start = Ics.ToMillis(startUtc),
            AllDay = allDay,
        };
        if (!allDay)
        {
            // Strefa: zapisana przez kopię, z TZID początku, dla czasu „pływającego” - strefa telefonu, inaczej UTC.
            var zone = Ics.FindZone(ev.Get("X-E3K-TIMEZONE")?.Text ?? start.Param("TZID"));
            if (zone == null && !start.Value.Trim().EndsWith('Z')) zone = TimeZoneInfo.Local;
            if (zone != null) item.Timezone = IanaId(zone);
        }
        if (ev.Get("DTEND") is { } end && Ics.TryParseTime(end.Value, end.Param("TZID"), out var endUtc, out _))
            item.End = Ics.ToMillis(endUtc);
        if (Ics.TryParseDuration(ev.Get("DURATION")?.Value, out var seconds) && seconds >= 0)
            item.DurationSeconds = seconds;
        if (ev.Get("RECURRENCE-ID") is { } rid && Ics.TryParseTime(rid.Value, rid.Param("TZID"), out var ridUtc, out _))
            item.RecurrenceId = Ics.ToMillis(ridUtc);

        item.RRule = ev.Get("RRULE")?.Value.Trim() is { Length: > 0 } rrule ? rrule : null;
        item.ExRule = ev.Get("EXRULE")?.Value.Trim() is { Length: > 0 } exrule ? exrule : null;
        item.RDate = JoinDates(ev.All("RDATE"));
        item.ExDate = JoinDates(ev.All("EXDATE"));
        item.Status = ev.Get("STATUS")?.Value.Trim().ToUpperInvariant() switch
        {
            "TENTATIVE" => StatusTentative,
            "CONFIRMED" => StatusConfirmed,
            "CANCELLED" => StatusCanceled,
            _ => null,
        };
        item.Free = ev.Get("TRANSP")?.Value.Trim().Equals("TRANSPARENT", StringComparison.OrdinalIgnoreCase) == true;

        foreach (var alarm in ev.Children.Where(c => c.Name == "VALARM"))
        {
            // Tylko przypomnienia względem początku (nie o stałej godzinie) i nie po początku.
            if (alarm.Get("TRIGGER") is not { } trigger
                || string.Equals(trigger.Param("VALUE"), "DATE-TIME", StringComparison.OrdinalIgnoreCase)
                || !Ics.TryParseDuration(trigger.Value, out var t) || t > 0)
                continue;
            int minutes = (int)(-t / 60);
            if (!item.Reminders.Contains(minutes)) item.Reminders.Add(minutes);
        }
        return item;
    }

    /// <summary>Identyfikator strefy w zapisie IANA (dostawca kalendarza nie zna nazw stref Windows).</summary>
    static string IanaId(TimeZoneInfo zone) =>
        !zone.HasIanaId && TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;

    /// <summary>Daty RDATE/EXDATE jako tekst dla dostawcy: czasy UTC po przecinku (okresy PERIOD są pomijane).</summary>
    static string? JoinDates(IEnumerable<IcsProperty> props)
    {
        var dates = new List<string>();
        foreach (var p in props)
            foreach (var v in p.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Ics.TryParseTime(v, p.Param("TZID"), out var utc, out _))
                    dates.Add(Ics.FormatUtc(utc));
        return dates.Count > 0 ? string.Join(",", dates.Distinct()) : null;
    }

    /// <summary>Kalendarze, do których wolno dodawać wydarzenia (bez lokalnego kalendarza programu - to pierwsza opcja).</summary>
    static List<Target> WritableCalendars(ContentResolver cr)
    {
        var list = new List<Target>();
        using var c = cr.Query(CalendarContract.Calendars.ContentUri!,
            new[] { Col.Id, Col.DisplayName, Col.AccountName, Col.AccountType },
            Col.AccessLevel + ">=?", new[] { AccessContributor.ToString() }, null);
        while (c != null && c.MoveToNext())
        {
            var name = Str(c, 1) ?? "";
            var account = Str(c, 2);
            if (account == LocalAccount && Str(c, 3) == CalendarContract.AccountTypeLocal) continue;
            list.Add(new Target(c.GetLong(0), string.IsNullOrEmpty(account) || account == name ? name : $"{name} ({account})"));
        }
        return list;
    }

    /// <summary>Lokalny kalendarz „Explorer3000 - przywrócone” (tylko w telefonie); tworzy go, gdy go nie ma.</summary>
    static long LocalCalendar(ContentResolver cr)
    {
        using (var c = cr.Query(CalendarContract.Calendars.ContentUri!, new[] { Col.Id },
                   Col.AccountName + "=? AND " + Col.AccountType + "=?", new[] { LocalAccount, CalendarContract.AccountTypeLocal }, null))
        {
            if (c != null && c.MoveToFirst()) return c.GetLong(0);
        }
        var uri = CalendarContract.Calendars.ContentUri!.BuildUpon()!
            .AppendQueryParameter(CalendarContract.CallerIsSyncadapter, "true")!
            .AppendQueryParameter(Col.AccountName, LocalAccount)!
            .AppendQueryParameter(Col.AccountType, CalendarContract.AccountTypeLocal)!
            .Build()!;
        var name = L.T("Explorer3000 - przywrócone");
        var v = new ContentValues();
        v.Put(Col.AccountName, LocalAccount);
        v.Put(Col.AccountType, CalendarContract.AccountTypeLocal);
        v.Put(Col.Name, name);
        v.Put(Col.DisplayName, name);
        v.Put(Col.Color, unchecked((int)0xFF2E7D32));
        v.Put(Col.AccessLevel, AccessOwner);
        v.Put(Col.OwnerAccount, LocalAccount);
        v.Put(Col.Visible, 1);
        v.Put(Col.SyncEvents, 1);
        var created = cr.Insert(uri, v) ?? throw new InvalidOperationException(L.T("System nie utworzył kalendarza."));
        return ContentUris.ParseId(created);
    }

    /// <summary>
    /// Wstawia wydarzenia do kalendarza: najpierw zwykłe i powtarzane, potem zmienione wystąpienia (do wstawionych
    /// wydarzeń powtarzanych). Pomija wydarzenia z tym samym UID albo tym samym tytułem i początkiem.
    /// </summary>
    static Result Insert(ContentResolver cr, long calendarId, List<Item> items, Action<double?, string> progress, CancellationToken token)
    {
        var result = new Result();
        var uids = new HashSet<string>();
        var keys = new HashSet<string>();
        using (var c = cr.Query(CalendarContract.Events.ContentUri!, new[] { Col.Uid, Col.Title, Col.Start },
                   Col.CalendarId + "=? AND " + Col.Deleted + "=0", new[] { calendarId.ToString() }, null))
        {
            while (c != null && c.MoveToNext())
            {
                if (Str(c, 0) is { Length: > 0 } uid) uids.Add(uid);
                if (!c.IsNull(2)) keys.Add(Key(Str(c, 1), c.GetLong(2)));
            }
        }

        // UID wydarzenia powtarzanego → numer wstawionego (albo -1, gdy pominięte jako już istniejące).
        var masters = new Dictionary<string, long>();
        var ordered = items.Where(i => i.RecurrenceId == null).Concat(items.Where(i => i.RecurrenceId != null)).ToList();
        int done = 0;
        foreach (var item in ordered)
        {
            if (token.IsCancellationRequested)
            {
                result.Cancelled = true;
                break;
            }
            if (done++ % 10 == 0) progress((double)done / ordered.Count, L.T($"Wydarzenia: {done} / {ordered.Count}"));
            try
            {
                if (item.RecurrenceId != null && item.Uid != null && masters.TryGetValue(item.Uid, out var masterId))
                {
                    if (masterId < 0) result.Skipped++;
                    else
                    {
                        InsertException(cr, masterId, item);
                        result.Added++;
                    }
                    continue;
                }
                if (item.RecurrenceId != null && item.Status == StatusCanceled)
                {
                    result.Skipped++; // odwołane wystąpienie wydarzenia, którego nie ma w kopii
                    continue;
                }
                if ((item.Uid != null && uids.Contains(item.Uid)) || keys.Contains(Key(item.Title, item.Start)))
                {
                    if (item.Uid != null && item.RecurrenceId == null) masters.TryAdd(item.Uid, -1);
                    result.Skipped++;
                    continue;
                }
                long id = InsertEvent(cr, calendarId, item);
                if (item.Uid != null && item.RecurrenceId == null) masters.TryAdd(item.Uid, id);
                if (item.Uid != null) uids.Add(item.Uid);
                keys.Add(Key(item.Title, item.Start));
                result.Added++;
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.FirstError ??= ex.Message;
            }
        }
        progress(1, L.T($"Wydarzenia: {done} / {ordered.Count}"));
        return result;
    }

    static string Key(string? title, long start) => (title ?? "") + "\n" + start;

    static long InsertEvent(ContentResolver cr, long calendarId, Item item)
    {
        var v = Values(item);
        v.Put(Col.CalendarId, calendarId);
        if (item.Uid != null) v.Put(Col.Uid, item.Uid);
        if (item.Recurring)
        {
            // Wydarzenie powtarzane: czas trwania zamiast końca (wymóg dostawcy), w zapisie Androida.
            long seconds = item.LengthMs / 1000;
            v.Put(Col.Duration, item.AllDay && seconds % 86400 == 0 && seconds > 0 ? $"P{seconds / 86400}D" : $"P{seconds}S");
            if (item.RRule != null) v.Put(Col.RRule, item.RRule);
            if (item.RDate != null) v.Put(Col.RDate, item.RDate);
            if (item.ExRule != null) v.Put(Col.ExRule, item.ExRule);
            if (item.ExDate != null) v.Put(Col.ExDate, item.ExDate);
        }
        var uri = cr.Insert(CalendarContract.Events.ContentUri!, v) ?? throw new InvalidOperationException(L.T("System nie dodał wydarzenia."));
        long id = ContentUris.ParseId(uri);
        InsertReminders(cr, id, item);
        return id;
    }

    /// <summary>Zmienione albo odwołane wystąpienie wydarzenia powtarzanego.</summary>
    static void InsertException(ContentResolver cr, long masterId, Item item)
    {
        ContentValues v;
        if (item.Status == StatusCanceled)
        {
            v = new ContentValues();
            v.Put(Col.Status, StatusCanceled);
        }
        else v = Values(item);
        v.Put(Col.OriginalInstanceTime, item.RecurrenceId!.Value);
        var uri = cr.Insert(ContentUris.WithAppendedId(CalendarContract.Events.ContentExceptionUri!, masterId)!, v)
            ?? throw new InvalidOperationException(L.T("System nie dodał zmienionego wystąpienia wydarzenia."));
        if (item.Status != StatusCanceled) InsertReminders(cr, ContentUris.ParseId(uri), item);
    }

    /// <summary>Pola wspólne wydarzenia i zmienionego wystąpienia (bez kalendarza, UID i powtarzania).</summary>
    static ContentValues Values(Item item)
    {
        var v = new ContentValues();
        v.Put(Col.Title, item.Title ?? "");
        if (item.Description != null) v.Put(Col.Description, item.Description);
        if (item.Location != null) v.Put(Col.Location, item.Location);
        v.Put(Col.Start, item.Start);
        if (!item.Recurring) v.Put(Col.End, item.End ?? item.Start + item.LengthMs);
        v.Put(Col.AllDay, item.AllDay ? 1 : 0);
        // Wydarzenia całodniowe dostawca trzyma w UTC (północ).
        v.Put(Col.Timezone, item.AllDay ? "UTC" : item.Timezone);
        v.Put(Col.Availability, item.Free ? AvailabilityFree : AvailabilityBusy);
        if (item.Status is int status) v.Put(Col.Status, status);
        v.Put(Col.HasAlarm, item.Reminders.Count > 0 ? 1 : 0);
        return v;
    }

    static void InsertReminders(ContentResolver cr, long eventId, Item item)
    {
        foreach (var minutes in item.Reminders)
        {
            var v = new ContentValues();
            v.Put(Col.EventId, eventId);
            v.Put(Col.Minutes, minutes);
            v.Put(Col.Method, MethodAlert);
            cr.Insert(CalendarContract.Reminders.ContentUri!, v);
        }
    }

    // ---------------------------------------------------------------- kursor

    static string? Str(global::Android.Database.ICursor c, int i) => c.IsNull(i) ? null : c.GetString(i);
    static long? Long(global::Android.Database.ICursor c, int i) => c.IsNull(i) ? null : c.GetLong(i);
    static int? Int(global::Android.Database.ICursor c, int i) => c.IsNull(i) ? null : c.GetInt(i);
}
