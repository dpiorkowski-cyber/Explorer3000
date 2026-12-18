using Android.Provider;
using Explorer3000.Android.Ui;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// SMS (bez MMS) w pliku formatu „SMS Backup &amp; Restore”. Przywrócić wiadomości może tylko domyślna aplikacja SMS,
/// więc przywracanie zapisuje plik w Pobranych do zaimportowania tamtą aplikacją.
/// </summary>
sealed class SmsPart : IBackupPart
{
    const string FileName = "sms.xml";

    static readonly string[] Cols =
    {
        "protocol", "address", "date", "type", "subject", "body", "service_center", "read", "status", "locked", "date_sent", "sub_id",
    };

    public string Id => "sms";
    public string Title => L.T("SMS");
    public string Description => L.T("Wiadomości SMS (bez MMS) w pliku formatu „SMS Backup & Restore”. Android pozwala zapisywać wiadomości tylko domyślnej aplikacji SMS - przywraca się je, importując plik w aplikacji ustawionej jako domyślna aplikacja SMS (np. „SMS Backup & Restore”).");
    public string[] ExportPermissions => new[] { global::Android.Manifest.Permission.ReadSms };
    public string[] RestorePermissions => Array.Empty<string>();
    public string[] Files => new[] { FileName };

    public string Export(BackupExportContext ctx)
    {
        var resolver = global::Android.App.Application.Context.ContentResolver!;
        // Bez listy kolumn: kolumny, których nie ma w tej wersji Androida, wychodzą jako „null”.
        using var c = resolver.Query(Telephony.Sms.ContentUri!, null, null, null, "date ASC")
            ?? throw new InvalidOperationException(L.T("Nie udało się odczytać wiadomości SMS."));
        int total = c.Count;
        var ix = SbrXml.Columns(c, Cols);
        int n = 0;
        using (var w = SbrXml.CreateWriter(Path.Combine(ctx.Dir, FileName)))
        {
            SbrXml.WriteRoot(w, "smses", total);
            while (c.MoveToNext())
            {
                ctx.Token.ThrowIfCancellationRequested();
                string date = SbrXml.Get(c, ix[2]);
                w.WriteStartElement("sms");
                w.WriteAttributeString("protocol", SbrXml.Get(c, ix[0]));
                w.WriteAttributeString("address", SbrXml.Get(c, ix[1]));
                w.WriteAttributeString("date", date);
                w.WriteAttributeString("type", SbrXml.Get(c, ix[3]));
                // Google Wiadomości trzymają w temacie własne dane („proto:…”) - to nie jest temat wiadomości.
                var subject = SbrXml.Get(c, ix[4]);
                w.WriteAttributeString("subject", subject.StartsWith("proto:", StringComparison.Ordinal) ? SbrXml.Null : subject);
                w.WriteAttributeString("body", SbrXml.Get(c, ix[5]));
                w.WriteAttributeString("toa", SbrXml.Null);
                w.WriteAttributeString("sc_toa", SbrXml.Null);
                w.WriteAttributeString("service_center", SbrXml.Get(c, ix[6]));
                w.WriteAttributeString("read", SbrXml.Get(c, ix[7]));
                w.WriteAttributeString("status", SbrXml.Get(c, ix[8]));
                w.WriteAttributeString("locked", SbrXml.Get(c, ix[9]));
                w.WriteAttributeString("date_sent", SbrXml.Get(c, ix[10]));
                w.WriteAttributeString("sub_id", SbrXml.Get(c, ix[11]));
                w.WriteAttributeString("readable_date", SbrXml.ReadableDate(date));
                w.WriteAttributeString("contact_name", SbrXml.UnknownContact); // bez szukania w kontaktach (bez READ_CONTACTS)
                w.WriteEndElement();
                if (++n % 100 == 0) ctx.Progress(total > 0 ? (double)n / total : null, L.T($"SMS: {n} / {total}"));
            }
            w.WriteEndElement();
            w.WriteEndDocument();
        }
        return L.T($"{n} SMS");
    }

    public async Task<string?> RestoreAsync(BackupRestoreContext ctx)
    {
        string source = Path.Combine(ctx.Dir, FileName);
        if (!File.Exists(source))
        {
            await Dialogs.MessageAsync(Title, L.T("W tej kopii nie ma wiadomości SMS."));
            return null;
        }
        int r = await Dialogs.ShowAsync(L.T("Przywracanie SMS"),
            Dialogs.Text(L.T("Android pozwala zapisywać wiadomości SMS tylko aplikacji ustawionej jako domyślna aplikacja SMS, więc Explorer3000 nie może ich przywrócić sam. Kopia jest w formacie „SMS Backup & Restore”: zapisz plik w Pobranych i zaimportuj go tą aplikacją (albo inną, która obsługuje ten format).")),
            new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Zapisz w Pobranych"), true) });
        if (r != 1) return null;

        string dir = Path.Combine(global::Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath,
            global::Android.OS.Environment.DirectoryDownloads!, "Explorer3000");
        string target = Path.Combine(dir, $"sms-{DateTime.Now:yyyy-MM-dd_HHmm}.xml");
        await Task.Run(() =>
        {
            Directory.CreateDirectory(dir);
            File.Copy(source, target, overwrite: true);
        });
        return L.T($"Plik z wiadomościami SMS zapisany:\n{target}\n\nZaimportuj go aplikacją „SMS Backup & Restore” (albo inną, która obsługuje ten format) ustawioną jako domyślna aplikacja SMS.");
    }
}
