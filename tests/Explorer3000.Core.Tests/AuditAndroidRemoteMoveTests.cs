using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

[CollectionDefinition("AuditAndroidRemote", DisableParallelization = true)]
public sealed class AuditAndroidRemoteCollection;

/// <summary>
/// Audyt 2026-12 (część Android, znalezisko A1): PRZENIESIENIE folderu z dysku
/// na serwer (<see cref="RemoteTransfer"/>). Źródło wolno usunąć dopiero, gdy cały folder jest na serwerze - plik
/// pominięty („Pomiń” przy konflikcie) albo nieudany ma zatrzymać usuwanie całego folderu. Na Linuksie i Androidzie
/// tak się nie dzieje: RemoteTransfer.ExecuteAsync szuka elementu nadrzędnego po przedrostku z „\”, a ścieżki lokalne
/// mają tam „/”, więc pliki w środku folderu nie mają „swojego” elementu i ich pominięcie / błąd nie blokuje usunięcia.
/// Na telefonie usunięcie jest trwałe (FilePane.DeleteLocal = Directory.Delete(recursive), bez Kosza).
/// Serwer: własny serwer WebDAV programu na 127.0.0.1 (port losowy), hasło tylko w pamięci testu.
/// </summary>
[Collection("AuditAndroidRemote")]
public sealed class AuditAndroidRemoteMoveTests : IDisposable
{
    const string Pass = "e3k-audyt-android-1";
    readonly string _base = Directory.CreateTempSubdirectory("e3k-audyt-android-").FullName;
    readonly string _share;
    readonly string _local;
    readonly MemSecretStore _secrets = new();

    public AuditAndroidRemoteMoveTests()
    {
        _share = Directory.CreateDirectory(Path.Combine(_base, "serwer")).FullName;
        _local = Directory.CreateDirectory(Path.Combine(_base, "telefon")).FullName;
        Remote.Secrets = _secrets;
        Remote.ConfirmCertificate = _ => true; // certyfikat testowy serwera na 127.0.0.1
        Remote.ConfirmHostKey = null;
        Remote.AskSecret = null;
        Remote.ConnectionChanged = null;
    }

    public void Dispose()
    {
        Remote.Secrets = null;
        Remote.ConfirmCertificate = null;
        Remote.Connections = null;
        try
        {
            foreach (var f in Directory.EnumerateFiles(_base, "*", SearchOption.AllDirectories))
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(_base, true);
        }
        catch { }
    }

    async Task<(HttpServer Server, RemoteConnection Connection, string Root)> Start()
    {
        var share = new SharedFolder { Name = "audyt", Path = _share, Protocol = ShareProtocol.Https, Login = ShareLogin.Password, User = "jan", ReadOnly = false };
        var server = await Https.Start(share, Pass);
        var c = new RemoteConnection
        {
            Name = "audyt", Protocol = RemoteProtocol.WebDav, Host = "127.0.0.1", Port = server.Port,
            User = "jan", Auth = RemoteAuth.Password, StartPath = "/dav",
        };
        _secrets.Set(c.CredentialTarget, c.User, Pass);
        Remote.Connections = () => new[] { c };
        return (server, c, RemotePath.Format(c, "/dav"));
    }

    /// <summary>Folder „Zdjęcia” z dwoma plikami na „telefonie”.</summary>
    string LocalFolder()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_local, "Zdjęcia")).FullName;
        File.WriteAllText(Path.Combine(dir, "a.txt"), "plik A z telefonu");
        File.WriteAllText(Path.Combine(dir, "b.txt"), "plik B z telefonu - NOWSZA wersja, której nie ma na serwerze");
        return dir;
    }

    static async Task<(RemoteResult Result, List<string> Deleted)> Move(string source, string targetDir, bool overwrite)
    {
        var deleted = new List<string>();
        var plan = await RemoteTransfer.PlanAsync(new[] { source }, targetDir, isMove: true, CancellationToken.None);
        var result = await RemoteTransfer.ExecuteAsync(plan, overwrite, null, paths =>
        {
            deleted.AddRange(paths); // tak jak aplikacja: tu oryginały idą do Kosza (desktop) albo znikają na stałe (telefon)
            return Task.CompletedTask;
        }, CancellationToken.None);
        return (result, deleted);
    }

    /// <summary>Pobranie zaznaczenia z pustym folderem liczyło pliki: „Skopiowano 4 elementy” po wklejeniu pięciu.</summary>
    [Fact]
    public async Task Download_summary_counts_selected_items_not_files()
    {
        var (server, c, root) = await Start();
        await using var _ = server;
        foreach (var name in new[] { "a.txt", "b.txt" }) File.WriteAllText(Path.Combine(_share, name), name);
        Directory.CreateDirectory(Path.Combine(_share, "pusty"));
        Directory.CreateDirectory(Path.Combine(_share, "folder"));
        foreach (var name in new[] { "w1.txt", "w2.txt", "w3.txt" }) File.WriteAllText(Path.Combine(_share, "folder", name), name);
        var target = Directory.CreateDirectory(Path.Combine(_local, "pobrane")).FullName;
        var sources = new[] { "a.txt", "b.txt", "pusty", "folder" }.Select(n => RemotePath.Combine(root, n)).ToList();

        var plan = await RemoteTransfer.PlanAsync(sources, target, isMove: false, CancellationToken.None);
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: false, null, null, CancellationToken.None);

        Assert.Empty(r.Errors);
        Assert.StartsWith("Skopiowano 4 elementy → pobrane", RemoteTransfer.Summary(r, TransferKind.Copy, "pobrane"));
    }

    /// <summary>Kontrola (dziś przechodzi): pojedynczy plik, który już jest na serwerze i został pominięty, zostaje na dysku.</summary>
    [Fact]
    public async Task Control_skipped_top_level_file_keeps_the_source()
    {
        var (server, c, root) = await Start();
        await using var _ = server;
        try
        {
            var file = Path.Combine(_local, "b.txt");
            File.WriteAllText(file, "wersja z telefonu");
            File.WriteAllText(Path.Combine(_share, "b.txt"), "wersja z serwera");

            var (r, deleted) = await Move(file, root, overwrite: false);

            Assert.Empty(r.Errors);
            Assert.Equal(1, r.Skipped);
            Assert.Empty(deleted);
            Assert.Equal("wersja z serwera", File.ReadAllText(Path.Combine(_share, "b.txt")));
        }
        finally { Remote.Disconnect(c); }
    }

    /// <summary>
    /// Przeniesienie folderu, w którym jeden plik już jest na serwerze, odpowiedź „Pomiń”: pominięty plik NIE trafił
    /// na serwer, więc folderu źródłowego nie wolno usuwać (na serwerze zostaje stara wersja, nowa zniknęłaby z telefonu).
    /// </summary>
    [Fact]
    public async Task Move_folder_with_skipped_file_must_not_delete_the_local_folder()
    {
        var (server, c, root) = await Start();
        await using var _ = server;
        try
        {
            var dir = LocalFolder();
            Directory.CreateDirectory(Path.Combine(_share, "Zdjęcia"));
            File.WriteAllText(Path.Combine(_share, "Zdjęcia", "b.txt"), "stara wersja na serwerze");

            var (r, deleted) = await Move(dir, root, overwrite: false);

            Assert.Empty(r.Errors);
            Assert.Equal(1, r.Done);     // a.txt wysłany
            Assert.Equal(1, r.Skipped);  // b.txt pominięty
            Assert.Equal("stara wersja na serwerze", File.ReadAllText(Path.Combine(_share, "Zdjęcia", "b.txt")));
            // Dziś pada: do usunięcia trafia cały folder „Zdjęcia” razem z b.txt, którego nowej wersji nigdzie indziej nie ma.
            Assert.Empty(deleted);
        }
        finally { Remote.Disconnect(c); }
    }

    /// <summary>
    /// Przeniesienie folderu, w którym wysłanie jednego pliku się nie udało (tu: na serwerze pod tą nazwą jest folder):
    /// błąd jest na liście, a mimo to cały folder źródłowy idzie do usunięcia - razem z plikiem, którego nie wysłano.
    /// </summary>
    [Fact]
    public async Task Move_folder_with_failed_upload_must_not_delete_the_local_folder()
    {
        var (server, c, root) = await Start();
        await using var _ = server;
        try
        {
            var dir = LocalFolder();
            Directory.CreateDirectory(Path.Combine(_share, "Zdjęcia", "b.txt")); // folder o nazwie pliku: wysłanie b.txt musi się nie udać

            var (r, deleted) = await Move(dir, root, overwrite: true);

            Assert.Single(r.Errors);     // b.txt: błąd wysyłania
            Assert.Equal(1, r.Done);     // a.txt wysłany
            Assert.True(Directory.Exists(Path.Combine(_share, "Zdjęcia", "b.txt")));
            // Dziś pada: folder „Zdjęcia” trafia do usunięcia, choć b.txt nie ma na serwerze.
            Assert.Empty(deleted);
        }
        finally { Remote.Disconnect(c); }
    }

    /// <summary>
    /// To samo dla błędu po stronie telefonu: pliku nie da się odczytać (brak uprawnień) - nie został wysłany,
    /// a folder z nim idzie do usunięcia.
    /// </summary>
    [Fact]
    public async Task Move_folder_with_unreadable_file_must_not_delete_the_local_folder()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // prawa uniksowe; root czyta wszystko
        var (server, c, root) = await Start();
        await using var _ = server;
        try
        {
            var dir = LocalFolder();
            File.SetUnixFileMode(Path.Combine(dir, "b.txt"), UnixFileMode.None);

            var (r, deleted) = await Move(dir, root, overwrite: false);

            Assert.Single(r.Errors);     // b.txt: brak dostępu
            Assert.Equal(1, r.Done);     // a.txt wysłany
            Assert.False(File.Exists(Path.Combine(_share, "Zdjęcia", "b.txt")));
            // Dziś pada: folder „Zdjęcia” trafia do usunięcia, choć b.txt nie ma na serwerze.
            Assert.Empty(deleted);
        }
        finally { Remote.Disconnect(c); }
    }
}
