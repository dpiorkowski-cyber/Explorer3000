namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Część kopii telefonu (kontakty, kalendarze, SMS, połączenia, aplikacje). Kopia jest bez roota: tylko to, co Android
/// daje zwykłej aplikacji przez dostawców treści i menedżer pakietów. Folder kopii na serwerze:
/// <code>
/// &lt;root&gt;/dane/&lt;rrrr-MM-dd_GGmm&gt;/   - migawka: pliki części + kopia.json (zapisany na końcu)
/// &lt;root&gt;/aplikacje/&lt;pakiet&gt;/&lt;versionCode&gt;/ - pliki APK (przyrostowo, wspólne dla wszystkich migawek)
/// &lt;root&gt;/pliki/&lt;Folder&gt;/          - foldery telefonu (synchronizacja „kopia na serwer”)
/// </code>
/// </summary>
public interface IBackupPart
{
    /// <summary>Stały identyfikator (ustawienia, kopia.json): contacts, calendar, sms, calls, apps, program.</summary>
    string Id { get; }

    /// <summary>Nazwa w oknach (przetłumaczona).</summary>
    string Title { get; }

    /// <summary>Jedno zdanie pod polem wyboru: co trafia do kopii i jak wygląda przywracanie (przetłumaczone).</summary>
    string Description { get; }

    /// <summary>Uprawnienia czasu działania potrzebne do kopii (pyta o nie okno przed zapisem ustawień).</summary>
    string[] ExportPermissions { get; }

    /// <summary>Uprawnienia potrzebne do przywrócenia (pyta okno przywracania).</summary>
    string[] RestorePermissions { get; }

    /// <summary>
    /// Nazwy plików tej części w migawce (do pobrania przed przywróceniem). Pliki z <see cref="Export"/> muszą mieć
    /// te nazwy.
    /// </summary>
    string[] Files { get; }

    /// <summary>
    /// Kopia: zapisuje pliki do <see cref="BackupExportContext.Dir"/> (folder lokalny, wysyła je program) albo sama
    /// wysyła na serwer (aplikacje - APK do <see cref="BackupExportContext.AppsUri"/>). Nie w wątku UI, także w tle bez
    /// okna - nie pokazuje okien. Wynik: krótkie podsumowanie do statusu (np. „214 kontaktów”). Błąd = wyjątek.
    /// </summary>
    string Export(BackupExportContext ctx);

    /// <summary>
    /// Przywrócenie z migawki pobranej do <see cref="BackupRestoreContext.Dir"/>. W wątku UI, może pokazywać okna
    /// (wybór, potwierdzenie, postęp przez <see cref="Ui.Dialogs"/>). Wynik: podsumowanie do okna albo null, gdy
    /// użytkownik zrezygnował.
    /// </summary>
    Task<string?> RestoreAsync(BackupRestoreContext ctx);
}

public sealed class BackupExportContext
{
    /// <summary>Folder lokalny migawki (pusty na starcie, w pamięci podręcznej aplikacji).</summary>
    public required string Dir { get; init; }

    /// <summary>Folder kopii na serwerze (URI, <see cref="Explorer3000.Services.RemotePath"/>).</summary>
    public required string Root { get; init; }

    /// <summary><c>&lt;root&gt;/aplikacje</c> (URI) - już istnieje.</summary>
    public required string AppsUri { get; init; }

    /// <summary>Aplikacje: także pliki APK aplikacji użytkownika (ustawienie kopii), nie tylko lista.</summary>
    public bool IncludeApks { get; init; }

    /// <summary>Postęp: ułamek 0-1 albo null i tekst (np. „Kontakty: 120 / 214”). Wolno wołać często.</summary>
    public required Action<double?, string> Progress { get; init; }

    public required CancellationToken Token { get; init; }
}

public sealed class BackupRestoreContext
{
    /// <summary>Folder lokalny z pobranymi plikami części (<see cref="IBackupPart.Files"/>, które były w migawce).</summary>
    public required string Dir { get; init; }

    /// <summary>Folder kopii na serwerze (URI).</summary>
    public required string Root { get; init; }

    /// <summary><c>&lt;root&gt;/aplikacje</c> (URI).</summary>
    public required string AppsUri { get; init; }

    /// <summary>Migawka na serwerze (URI <c>&lt;root&gt;/dane/&lt;data&gt;</c>).</summary>
    public required string SnapshotUri { get; init; }
}

/// <summary>Części kopii w kolejności w oknach. Pliki z folderów telefonu obsługuje <see cref="PhoneBackup"/> osobno.</summary>
public static class BackupParts
{
    public static readonly IReadOnlyList<IBackupPart> All = new IBackupPart[]
    {
        new ContactsPart(),
        new CalendarPart(),
        new SmsPart(),
        new CallLogPart(),
        new AppsPart(),
        new ProgramPart(),
    };

    public static IBackupPart? Find(string id) => All.FirstOrDefault(p => p.Id == id);
}
