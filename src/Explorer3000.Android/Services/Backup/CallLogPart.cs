using System.Globalization;
using System.Xml;
using Android.Content;
using Android.Provider;
using Explorer3000.Android.Ui;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Rejestr połączeń w pliku formatu „SMS Backup &amp; Restore”. Przywracanie dopisuje brakujące połączenia
/// (porównanie po numerze i dacie), istniejących nie zmienia.
/// </summary>
sealed class CallLogPart : IBackupPart
{
    const string FileName = "polaczenia.xml";
    const int Batch = 200;

    static readonly string[] Cols =
    {
        "number", "duration", "date", "type", "presentation", "subscription_id", "post_dial_digits",
        "subscription_component_name", "name",
    };

    /// <summary>Połączenie z pliku kopii.</summary>
    sealed record Call(string Number, long Date, long Duration, int Type, int? Presentation, string? Name);

    public string Id => "calls";
    public string Title => L.T("Rejestr połączeń");
    public string Description => L.T("Połączenia przychodzące, wychodzące i nieodebrane (plik formatu „SMS Backup & Restore”). Przywracanie dopisuje połączenia, których brakuje w telefonie.");
    public string[] ExportPermissions => new[] { global::Android.Manifest.Permission.ReadCallLog };
    public string[] RestorePermissions => new[] { global::Android.Manifest.Permission.ReadCallLog, global::Android.Manifest.Permission.WriteCallLog };
    public string[] Files => new[] { FileName };

    static ContentResolver Resolver => global::Android.App.Application.Context.ContentResolver!;

    public string Export(BackupExportContext ctx)
    {
        // Bez listy kolumn: kolumny, których nie ma w tej wersji Androida, wychodzą jako „null”.
        using var c = Resolver.Query(CallLog.Calls.ContentUri!, null, null, null, "date ASC")
            ?? throw new InvalidOperationException(L.T("Nie udało się odczytać rejestru połączeń."));
        int total = c.Count;
        var ix = SbrXml.Columns(c, Cols);
        int n = 0;
        using (var w = SbrXml.CreateWriter(Path.Combine(ctx.Dir, FileName)))
        {
            SbrXml.WriteRoot(w, "calls", total);
            while (c.MoveToNext())
            {
                ctx.Token.ThrowIfCancellationRequested();
                string date = SbrXml.Get(c, ix[2]);
                string name = SbrXml.Get(c, ix[8]);
                w.WriteStartElement("call");
                w.WriteAttributeString("number", SbrXml.Get(c, ix[0]));
                w.WriteAttributeString("duration", SbrXml.Get(c, ix[1]));
                w.WriteAttributeString("date", date);
                w.WriteAttributeString("type", SbrXml.Get(c, ix[3]));
                w.WriteAttributeString("presentation", SbrXml.Get(c, ix[4]));
                w.WriteAttributeString("subscription_id", SbrXml.Get(c, ix[5]));
                w.WriteAttributeString("post_dial_digits", SbrXml.Get(c, ix[6]));
                w.WriteAttributeString("subscription_component_name", SbrXml.Get(c, ix[7]));
                w.WriteAttributeString("readable_date", SbrXml.ReadableDate(date));
                w.WriteAttributeString("contact_name", name is SbrXml.Null or "" ? SbrXml.UnknownContact : name);
                w.WriteEndElement();
                if (++n % 100 == 0) ctx.Progress(total > 0 ? (double)n / total : null, L.T($"Połączenia: {n} / {total}"));
            }
            w.WriteEndElement();
            w.WriteEndDocument();
        }
        return $"{n} {Calls(n)}";
    }

    static string Calls(long n) => L.Pl(n, "połączenie", "połączenia", "połączeń");

    public async Task<string?> RestoreAsync(BackupRestoreContext ctx)
    {
        string source = Path.Combine(ctx.Dir, FileName);
        if (!File.Exists(source))
        {
            await Dialogs.MessageAsync(Title, L.T("W tej kopii nie ma rejestru połączeń."));
            return null;
        }
        if (!await Permissions.RequestAsync(RestorePermissions))
        {
            if (await Dialogs.ConfirmAsync(Title,
                    L.T("Bez dostępu do rejestru połączeń nie da się go przywrócić. Jeśli Android już nie pyta o zgodę, włącz uprawnienie „Rejestr połączeń” w ustawieniach aplikacji."),
                    L.T("Otwórz ustawienia")))
                Permissions.OpenAppSettings();
            return null;
        }

        var calls = await Task.Run(() => Read(source));
        if (calls.Count == 0)
        {
            await Dialogs.MessageAsync(Title, L.T("Rejestr połączeń w kopii jest pusty."));
            return null;
        }
        if (!await Dialogs.ConfirmAsync(L.T("Przywracanie rejestru połączeń"),
                L.T($"W kopii: {calls.Count} {Calls(calls.Count)}. Brakujące zostaną dopisane do rejestru połączeń, te, które już są w telefonie, zostaną pominięte."),
                L.T("Przywróć")))
            return null;

        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(L.T("Przywracanie rejestru połączeń"), cts);
        int added = 0, skipped = 0;
        try
        {
            await Task.Run(() => Insert(calls, progress, cts.Token, ref added, ref skipped));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return L.T($"Przerwano. Dodano: {added}, pominięto (już były): {skipped}.");
        }
        finally
        {
            progress.Close();
        }
        return L.T($"Rejestr połączeń: dodano {added}, pominięto {skipped} (już były w telefonie).");
    }

    /// <summary>Połączenia z pliku kopii (rekordy bez numeru albo daty są pomijane).</summary>
    static List<Call> Read(string path)
    {
        var list = new List<Call>();
        using var r = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, CheckCharacters = false });
        while (r.Read())
        {
            if (r.NodeType != XmlNodeType.Element || r.Name != "call") continue;
            string? number = SbrXml.Attr(r, "number");
            if (number == null || !long.TryParse(SbrXml.Attr(r, "date"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long date))
                continue;
            long.TryParse(SbrXml.Attr(r, "duration"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long duration);
            int type = int.TryParse(SbrXml.Attr(r, "type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) ? t : 1;
            int? presentation = int.TryParse(SbrXml.Attr(r, "presentation"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : null;
            string? name = SbrXml.Attr(r, "contact_name") is { } cn && cn != SbrXml.UnknownContact && cn.Length > 0 ? cn : null;
            list.Add(new Call(number, date, duration, type, presentation, name));
        }
        return list;
    }

    /// <summary>Dopisuje połączenia, których nie ma w telefonie (numer + data), paczkami przez BulkInsert.</summary>
    static void Insert(List<Call> calls, Dialogs.Progress progress, CancellationToken token, ref int added, ref int skipped)
    {
        progress.Report(null, L.T("Odczyt rejestru połączeń w telefonie…"));
        var existing = new HashSet<(string, long)>();
        using (var c = Resolver.Query(CallLog.Calls.ContentUri!, new[] { CallLog.Calls.Number, CallLog.Calls.Date }, null, null, null))
        {
            if (c != null)
                while (c.MoveToNext())
                    existing.Add((c.GetString(0) ?? "", c.GetLong(1)));
        }

        var batch = new List<ContentValues>(Batch);
        void Flush()
        {
            if (batch.Count == 0) return;
            Resolver.BulkInsert(CallLog.Calls.ContentUri!, batch.ToArray());
            foreach (var v in batch) v.Dispose();
            batch.Clear();
        }

        int done = 0;
        foreach (var call in calls)
        {
            token.ThrowIfCancellationRequested();
            if (!existing.Add((call.Number, call.Date)))
                skipped++;
            else
            {
                var v = new ContentValues();
                v.Put(CallLog.Calls.Number, call.Number);
                v.Put(CallLog.Calls.Date, call.Date);
                v.Put(CallLog.Calls.Duration, call.Duration);
                v.Put(CallLog.Calls.Type, call.Type);
                v.Put(CallLog.Calls.New, 0);
                if (call.Presentation is int p) v.Put(CallLog.Calls.NumberPresentation, p);
                if (call.Name != null) v.Put(CallLog.Calls.CachedName, call.Name);
                batch.Add(v);
                if (batch.Count >= Batch)
                {
                    int count = batch.Count;
                    Flush();
                    added += count;
                }
            }
            if (++done % 50 == 0) progress.Report((double)done / calls.Count, L.T($"Połączenia: {done} / {calls.Count}"));
        }
        int rest = batch.Count;
        Flush();
        added += rest;
    }
}
