using Android;
using Android.App;
using Android.Content;
using Android.Provider;
using AndroidX.Core.Content;
using Explorer3000.Android.Ui;
using AUri = Android.Net.Uri;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Kontakty: kopia to jeden plik vCard ze wszystkimi kontaktami (eksport dostawcy kontaktów, ten sam co „Eksportuj”
/// w aplikacji Kontakty). Przywracanie importuje plik systemowa aplikacja Kontakty - ona wybiera konto docelowe.
/// </summary>
sealed class ContactsPart : IBackupPart
{
    const string FileName = "kontakty.vcf";

    /// <summary>Kontaktów w jednym zapytaniu o wiele wizytówek (adres URI rośnie z liczbą kluczy).</summary>
    const int ChunkSize = 50;

    /// <summary>Granica długości zakodowanej listy kluczy w adresie URI.</summary>
    const int MaxKeysLength = 6000;

    public string Id => "contacts";
    public string Title => L.T("Kontakty");
    public string Description => L.T("Wszystkie kontakty w jednym pliku vCard. Przywraca je aplikacja Kontakty (import pliku).");
    public string[] ExportPermissions => new[] { Manifest.Permission.ReadContacts };
    public string[] RestorePermissions => Array.Empty<string>();
    public string[] Files => new[] { FileName };

    public string Export(BackupExportContext ctx)
    {
        var cr = Application.Context.ContentResolver!;
        var keys = LookupKeys(cr, ctx.Token);
        int done = 0, failed = 0;
        using (var output = File.Create(Path.Combine(ctx.Dir, FileName)))
        {
            foreach (var chunk in Chunks(keys))
            {
                ctx.Token.ThrowIfCancellationRequested();
                ctx.Progress(keys.Count > 0 ? (double)done / keys.Count : null, L.T($"Kontakty: {done} / {keys.Count}"));
                if (TryReadMulti(cr, chunk) is { } data)
                {
                    output.Write(data);
                    done += chunk.Count;
                    continue;
                }
                // Zbiorcza wizytówka nie wyszła (albo zabrakło w niej kontaktów) - po jednym.
                foreach (var key in chunk)
                {
                    ctx.Token.ThrowIfCancellationRequested();
                    if (TryRead(cr, AUri.WithAppendedPath(ContactsContract.Contacts.ContentVcardUri, AUri.Encode(key))) is { Length: > 0 } one)
                    {
                        output.Write(one);
                        done++;
                    }
                    else failed++;
                }
            }
        }
        ctx.Progress(1, L.T($"Kontakty: {done} / {keys.Count}"));
        var summary = $"{done} {L.Pl(done, "kontakt", "kontakty", "kontaktów")}";
        return failed > 0 ? summary + " " + L.T($"(bez {failed} - błąd odczytu)") : summary;
    }

    /// <summary>Klucze wyszukiwania (LOOKUP_KEY) wszystkich kontaktów.</summary>
    static List<string> LookupKeys(ContentResolver cr, CancellationToken token)
    {
        var keys = new List<string>();
        using var c = cr.Query(ContactsContract.Contacts.ContentUri!, new[] { ContactsContract.Contacts.InterfaceConsts.LookupKey }, null, null, null);
        if (c == null) return keys;
        while (c.MoveToNext())
        {
            token.ThrowIfCancellationRequested();
            if (!c.IsNull(0) && c.GetString(0) is { Length: > 0 } key) keys.Add(key);
        }
        return keys;
    }

    /// <summary>Paczki kluczy: najwyżej <see cref="ChunkSize"/> i <see cref="MaxKeysLength"/> znaków po zakodowaniu.</summary>
    static IEnumerable<List<string>> Chunks(List<string> keys)
    {
        var chunk = new List<string>();
        int length = 0;
        foreach (var key in keys)
        {
            if (chunk.Count > 0 && (chunk.Count >= ChunkSize || length + key.Length + 1 > MaxKeysLength))
            {
                yield return chunk;
                chunk = new List<string>();
                length = 0;
            }
            chunk.Add(key);
            length += key.Length + 1;
        }
        if (chunk.Count > 0) yield return chunk;
    }

    /// <summary>Wizytówki paczki kontaktów jednym zapytaniem; null, gdy się nie udało albo brakuje w nich kontaktów.</summary>
    static byte[]? TryReadMulti(ContentResolver cr, List<string> keys)
    {
        var uri = AUri.WithAppendedPath(ContactsContract.Contacts.ContentMultiVcardUri, AUri.Encode(string.Join(":", keys)));
        var data = TryRead(cr, uri);
        if (data == null || CountCards(System.Text.Encoding.UTF8.GetString(data)) < keys.Count) return null;
        return data;
    }

    static byte[]? TryRead(ContentResolver cr, AUri? uri)
    {
        if (uri == null) return null;
        try
        {
            using var fd = cr.OpenAssetFileDescriptor(uri, "r");
            using var input = fd?.CreateInputStream();
            if (input == null) return null;
            using var buffer = new MemoryStream();
            // Z rozmiarem bufora: CopyTo() bez niego pyta o Position, a potok dostawcy rzuca wtedy „Illegal seek”.
            input.CopyTo(buffer, 81920);
            return buffer.ToArray();
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Explorer3000", $"vCard {uri}: {ex}");
        }
        // Drugi sposób (niektórzy dostawcy nie dają deskryptora pliku dla potoku).
        try
        {
            using var input = cr.OpenInputStream(uri);
            if (input == null) return null;
            using var buffer = new MemoryStream();
            input.CopyTo(buffer, 81920);
            return buffer.ToArray();
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Explorer3000", $"vCard stream {uri}: {ex}");
            return null;
        }
    }

    /// <summary>Liczba wizytówek (wierszy BEGIN:VCARD).</summary>
    static int CountCards(string text)
    {
        int n = 0;
        foreach (var line in text.Split('\n'))
            if (line.Trim().Equals("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    public async Task<string?> RestoreAsync(BackupRestoreContext ctx)
    {
        var source = Path.Combine(ctx.Dir, FileName);
        if (!File.Exists(source))
        {
            await Dialogs.MessageAsync(Title, L.T("W kopii nie ma pliku z kontaktami."));
            return null;
        }
        int count = CountCards(await File.ReadAllTextAsync(source));
        if (count == 0)
        {
            await Dialogs.MessageAsync(Title, L.T("Kopia nie zawiera kontaktów."));
            return null;
        }
        if (!await Dialogs.ConfirmAsync(L.T("Przywracanie kontaktów"),
                L.T($"Plik z kontaktami ({count}) zaimportuje systemowa aplikacja Kontakty - wybierz w niej konto, do którego mają trafić. Kontakty, które już są w telefonie, mogą się powtórzyć."),
                L.T("Otwórz w Kontaktach")))
            return null;

        var context = (Context?)MainActivity.Current ?? Application.Context;
        var dir = Path.Combine(context.CacheDir!.AbsolutePath, "kopia-przywracanie");
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, FileName);
        File.Copy(source, copy, overwrite: true);
        try
        {
            var uri = FileProvider.GetUriForFile(context, context.PackageName + ".files", new Java.IO.File(copy));
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "text/x-vcard");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            await Dialogs.MessageAsync(Title,
                L.T("W telefonie nie ma aplikacji, która importuje kontakty z pliku vCard. Zainstaluj aplikację Kontakty (np. Kontakty Google) i spróbuj jeszcze raz."));
            return null;
        }
        return L.T($"Plik z kontaktami ({count}) otwarty w aplikacji Kontakty.");
    }
}
