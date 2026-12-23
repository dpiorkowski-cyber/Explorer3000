using System.Net;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

// Audyt 2026-12 (sieć): testy, które w dniu dopisania PADAJĄ - każdy pokazuje jeden błąd z raportu audytu.

/// <summary>Adresy zdalne: nazwa z listy serwera musi wrócić z adresu bez zmian (bez drugiego odkodowania).</summary>
public sealed class AuditNetRemotePathTests
{
    static readonly RemoteConnection C = new() { Protocol = RemoteProtocol.Sftp, Host = "nas.lan", Port = 22, User = "jan" };

    [Theory]
    [InlineData("raport%20roczny.pdf")] // plik pobrany kiedyś z przeglądarki / wget: nazwa z dosłownym %20
    [InlineData("100%25 pewne.txt")]
    [InlineData("a%2Fb.txt")]
    [InlineData("zdj%C4%99cie.jpg")]
    public void Name_with_percent_sequence_round_trips_through_uri(string name)
    {
        var dir = RemotePath.Format(C, "/home/jan");
        var uri = RemotePath.Combine(dir, name);
        // Ten adres dostaje Remote.DeleteAsync / RenameAsync / DownloadAsync: ma wskazywać TEN plik, nie inny.
        Assert.Equal("/home/jan/" + name, RemotePath.ServerPath(uri));
        Assert.Equal(name, RemotePath.Name(uri));
    }

    [Fact]
    public void Folder_with_percent_sequence_keeps_children_inside_it()
    {
        // Folder „kopia%20zapasowa” i obok „kopia zapasowa”: wejście do pierwszego nie może pokazać (ani usuwać) drugiego.
        var folder = RemotePath.Combine(RemotePath.Format(C, "/srv"), "kopia%20zapasowa");
        var child = RemotePath.Combine(folder, "plik.txt");
        Assert.Equal("/srv/kopia%20zapasowa/plik.txt", RemotePath.ServerPath(child));
        Assert.Equal("/srv/kopia%20zapasowa", RemotePath.ServerPath(RemotePath.Parent(child)!));
    }
}

/// <summary>known_hosts: klucz oznaczony @revoked nie może przejść, bez względu na kolejność wierszy.</summary>
public sealed class AuditNetKnownHostsTests
{
    static byte[] Blob(byte fill)
    {
        var t = Encoding.ASCII.GetBytes("ssh-ed25519");
        var b = new List<byte>();
        b.AddRange(new byte[] { 0, 0, 0, (byte)t.Length });
        b.AddRange(t);
        b.AddRange(new byte[] { 0, 0, 0, 4, fill, fill, fill, fill });
        return b.ToArray();
    }

    [Fact]
    public void Revoked_key_is_rejected_even_when_listed_after_the_host_line()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-audit-kh").FullName;
        try
        {
            var key = Blob(7);
            var b64 = Convert.ToBase64String(key);
            var file = Path.Combine(dir, "known_hosts");
            // Tak wygląda unieważnienie w praktyce: stary wiersz hosta zostaje, @revoked dopisany na końcu pliku.
            File.WriteAllText(file, $"nas.lan ssh-ed25519 {b64}\n@revoked * ssh-ed25519 {b64}\n");
            Assert.Equal(HostKeyVerdict.Revoked, KnownHosts.Check(new[] { file }, "nas.lan", key).Verdict);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Revoked_key_in_system_file_beats_trusted_line_in_user_file()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-audit-kh").FullName;
        try
        {
            var key = Blob(9);
            var b64 = Convert.ToBase64String(key);
            var user = Path.Combine(dir, "known_hosts");
            var system = Path.Combine(dir, "ssh_known_hosts");
            File.WriteAllText(user, $"nas.lan ssh-ed25519 {b64}\n");
            File.WriteAllText(system, $"@revoked * ssh-ed25519 {b64}\n");
            Assert.Equal(HostKeyVerdict.Revoked, KnownHosts.Check(new[] { user, system }, "nas.lan", key).Verdict);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>Przenoszenie i kopiowanie z udziałem serwera (RemoteTransfer) wobec atrapy WebDAV na 127.0.0.1.</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class AuditNetTransferTests : IDisposable
{
    readonly AuditNetFakeDav _dav = new();
    readonly RemoteConnection _c;
    readonly AuditNetRemoteScope _scope;
    readonly string _tmp = Directory.CreateTempSubdirectory("e3k-audit-xfer").FullName;

    public AuditNetTransferTests()
    {
        _c = _dav.Connection();
        _scope = new AuditNetRemoteScope(_c);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _dav.Dispose();
        try { Directory.Delete(_tmp, true); } catch { }
    }

    string Uri(string path) => RemotePath.Format(_c, path);

    string LocalDir(string name, params (string Name, string Text)[] files)
    {
        var dir = Path.Combine(_tmp, name);
        Directory.CreateDirectory(dir);
        foreach (var f in files)
        {
            var p = Path.Combine(dir, f.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, f.Text);
        }
        return dir;
    }

    [Fact]
    public async Task Atrapa_dziala_kopiowanie_folderu_na_serwer()
    {
        // Kontrola samej atrapy: zwykłe kopiowanie przechodzi (ten test ma być zielony).
        var src = LocalDir("zdjecia", ("a.txt", "AAA"), ("pod/b.txt", "BBB"));
        _dav.AddDir("/cel");
        var plan = await RemoteTransfer.PlanAsync(new[] { src }, Uri("/cel"), isMove: false, CancellationToken.None);
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: false, null, null, CancellationToken.None);
        Assert.Empty(r.Errors);
        Assert.Equal("AAA", _dav.Text("/cel/zdjecia/a.txt"));
        Assert.Equal("BBB", _dav.Text("/cel/zdjecia/pod/b.txt"));
    }

    [Fact]
    public async Task Move_of_local_folder_keeps_it_when_a_file_inside_was_skipped()
    {
        // Na serwerze jest już /cel/zdjecia/a.txt (inna treść). Użytkownik wybiera „Pomiń istniejące”.
        var src = LocalDir("zdjecia", ("a.txt", "NOWA WERSJA"), ("b.txt", "BBB"));
        _dav.AddDir("/cel");
        _dav.AddDir("/cel/zdjecia");
        _dav.AddFile("/cel/zdjecia/a.txt", "stara");
        var plan = await RemoteTransfer.PlanAsync(new[] { src }, Uri("/cel"), isMove: true, CancellationToken.None);
        var trashed = new List<string>();
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: false, null, paths => { trashed.AddRange(paths); return Task.CompletedTask; }, CancellationToken.None);
        Assert.Equal(1, r.Skipped);
        Assert.Equal("stara", _dav.Text("/cel/zdjecia/a.txt")); // pominięty: na serwerze dalej stara treść
        // „NOWA WERSJA” istnieje już tylko na dysku: folder źródłowy nie może trafić do kosza.
        Assert.Empty(trashed);
    }

    [Fact]
    public async Task Move_of_local_folder_keeps_it_when_a_file_inside_failed_to_upload()
    {
        var src = LocalDir("dokumenty", ("a.txt", "AAA"), ("wazne.txt", "JEDYNA KOPIA"));
        _dav.AddDir("/cel");
        // Serwer odmawia jednego pliku (brak miejsca): 507.
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "PUT" || !path.Contains("/wazne.txt", StringComparison.Ordinal)) return false; // także plik tymczasowy
            AuditNetFakeDav.Reply(ctx, 507);
            return true;
        };
        var plan = await RemoteTransfer.PlanAsync(new[] { src }, Uri("/cel"), isMove: true, CancellationToken.None);
        var trashed = new List<string>();
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: true, null, paths => { trashed.AddRange(paths); return Task.CompletedTask; }, CancellationToken.None);
        Assert.Single(r.Errors);
        Assert.Null(_dav.Text("/cel/dokumenty/wazne.txt")); // nie dotarł na serwer
        Assert.Empty(trashed); // …więc oryginał zostaje
    }

    [Fact]
    public async Task Upload_redirected_by_server_sends_the_whole_file_again()
    {
        // Serwer (albo proxy przed nim) odpowiada na PUT przekierowaniem 307 na ten sam serwer; klient ponawia zapytanie.
        var src = LocalDir("jeden", ("film.bin", new string('x', 200_000)));
        _dav.AddDir("/cel");
        _dav.AddDir("/prawdziwy");
        _dav.AddDir("/prawdziwy/cel");
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "PUT" || !path.StartsWith("/cel/", StringComparison.Ordinal)) return false;
            ctx.Response.RedirectLocation = "/prawdziwy" + ctx.Request.Url!.AbsolutePath;
            AuditNetFakeDav.Reply(ctx, 307);
            return true;
        };
        await using (var input = File.OpenRead(Path.Combine(src, "film.bin")))
            await Remote.UploadAsync(input, Uri("/cel/film.bin"), overwrite: true, null);
        // Wysyłanie zakończyło się bez błędu, więc na serwerze ma być cały plik, a nie pusty.
        Assert.Equal(200_000, _dav.Nodes["/prawdziwy/cel/film.bin"]!.Length);
    }

    [Fact]
    public async Task Delete_reports_failure_when_server_answers_207_multistatus()
    {
        // RFC 4918 9.6.1: 207 przy DELETE = części folderu nie udało się usunąć (np. plik zablokowany, 423).
        _dav.AddDir("/dane");
        _dav.AddFile("/dane/zablokowany.docx", "x");
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "DELETE") return false;
            AuditNetFakeDav.Reply(ctx, 207, "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\"><D:response>" +
                "<D:href>/dane/zablokowany.docx</D:href><D:status>HTTP/1.1 423 Locked</D:status></D:response></D:multistatus>");
            return true;
        };
        await Assert.ThrowsAnyAsync<IOException>(() => Remote.DeleteAsync(Uri("/dane")));
    }

    [Fact]
    public async Task Cancelled_login_stops_the_whole_batch_instead_of_asking_for_every_file()
    {
        var a = LocalDir("partia", ("1.txt", "1"), ("2.txt", "2"), ("3.txt", "3"), ("4.txt", "4"), ("5.txt", "5"));
        var sources = Directory.GetFiles(a).OrderBy(x => x).ToArray();
        _dav.AddDir("/cel");
        var plan = await RemoteTransfer.PlanAsync(sources, Uri("/cel"), false, CancellationToken.None);
        // Po zaplanowaniu serwer zaczyna żądać hasła (wygasła sesja, zmienione hasło); użytkownik zamyka pytanie („Anuluj”).
        _dav.Hook = (ctx, _, _) =>
        {
            ctx.Response.AddHeader("WWW-Authenticate", "Digest realm=\"audyt\", nonce=\"abc\", qop=\"auth\"");
            AuditNetFakeDav.Reply(ctx, 401);
            return true;
        };
        int asked = 0;
        Remote.AskSecret = _ => { asked++; return null; };
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: false, null, null, CancellationToken.None);
        Assert.Equal(0, r.Done);
        // Jedno „Anuluj” ma zakończyć całą partię; dziś pytanie o hasło wraca przy każdym kolejnym pliku.
        Assert.True(asked <= 1, $"pytań o hasło: {asked}");
    }
}

/// <summary>Serwer, który zwraca złośliwe nazwy na liście folderu: pobieranie nie może wyjść poza folder docelowy.</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class AuditNetMaliciousServerTests : IDisposable
{
    readonly AuditNetFakeFtp _ftp = new();
    readonly RemoteConnection _c;
    readonly AuditNetRemoteScope _scope;
    readonly string _tmp = Directory.CreateTempSubdirectory("e3k-audit-zly").FullName;

    public AuditNetMaliciousServerTests()
    {
        _c = _ftp.Connection();
        _scope = new AuditNetRemoteScope(_c);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _ftp.Dispose();
        try { Directory.Delete(_tmp, true); } catch { }
    }

    [Fact]
    public async Task Atrapa_ftp_dziala_zwykla_lista()
    {
        // Kontrola atrapy: zwykła lista folderu (ten test ma być zielony).
        _ftp.Lists["/"] = new[] { "drwxr-xr-x 2 u g 4096 Jan 01 2026 zdjecia", "-rw-r--r-- 1 u g 5 Jan 01 2026 plik.txt" };
        var list = await Remote.ListAsync(RemotePath.Format(_c, "/"));
        Assert.Equal(new[] { "plik.txt", "zdjecia" }, list.Select(e => e.Name).OrderBy(n => n).ToArray());
        Assert.True(list.Single(e => e.Name == "zdjecia").IsDirectory);
    }

    [Fact]
    public async Task Server_name_with_slashes_is_reduced_to_its_last_part()
    {
        // „../../wyszedl.txt” na liście: FluentFTP zostawia sam ostatni człon, więc pobieranie nie wychodzi z folderu (ma być zielony).
        _ftp.Lists["/"] = new[] { "drwxr-xr-x 2 u g 4096 Jan 01 2026 zdjecia" };
        _ftp.Lists["/zdjecia"] = new[] { "-rw-r--r-- 1 u g 5 Jan 01 2026 ../../wyszedl.txt" };
        var target = Path.Combine(_tmp, "a", "pobrane");
        Directory.CreateDirectory(target);
        var plan = await RemoteTransfer.PlanAsync(new[] { RemotePath.Format(_c, "/zdjecia") }, target, isMove: false, CancellationToken.None);
        Assert.All(plan.Steps, s => Assert.DoesNotContain("..", s.Target.Split('/', '\\')));
    }

    [Fact]
    public async Task Download_of_folder_never_plans_a_path_with_dot_dot_from_a_server_name()
    {
        // Serwer (złośliwy albo przejęty) w folderze /zdjecia podaje plik o nazwie „..\..\wyszedl.txt”. Na Windows „\” to
        // separator: Path.Combine(cel, nazwa) wychodzi dwa poziomy nad folder docelowy (np. do Autostartu). Na Linuksie
        // powstaje plik o dziwnej nazwie, ale ta sama ścieżka planu trafia do okna Windows - nazwa z serwera nie może
        // wnosić członów „..” ani separatorów do ścieżki lokalnej na żadnym systemie.
        _ftp.Lists["/"] = new[] { "drwxr-xr-x 2 u g 4096 Jan 01 2026 zdjecia", "-rw-r--r-- 1 u g 5 Jan 01 2026 wyszedl.txt" };
        _ftp.Lists["/zdjecia"] = new[] { "-rw-r--r-- 1 u g 5 Jan 01 2026 ..\\..\\wyszedl.txt" };
        _ftp.Files["/wyszedl.txt"] = Encoding.UTF8.GetBytes("ZLE!!");
        var target = Path.Combine(_tmp, "a", "pobrane");
        Directory.CreateDirectory(target);
        RemotePlan plan;
        try
        {
            plan = await RemoteTransfer.PlanAsync(new[] { RemotePath.Format(_c, "/zdjecia") }, target, isMove: false, CancellationToken.None);
        }
        catch (Exception)
        {
            return; // odmowa całej operacji z powodu złej nazwy też jest w porządku
        }
        Assert.All(plan.Steps, s => Assert.DoesNotContain("..", s.Target.Split('/', '\\')));
    }

    [Fact]
    public async Task Rename_onto_existing_name_is_refused_like_on_other_protocols()
    {
        _ftp.Lists["/"] = new[] { "-rw-r--r-- 1 u g 3 Jan 01 2026 szkic.txt", "-rw-r--r-- 1 u g 5 Jan 01 2026 umowa.txt" };
        _ftp.Files["/szkic.txt"] = Encoding.UTF8.GetBytes("abc");
        _ftp.Files["/umowa.txt"] = Encoding.UTF8.GetBytes("WAŻNE");

        await Assert.ThrowsAnyAsync<IOException>(() => Remote.RenameAsync(RemotePath.Format(_c, "/szkic.txt"), RemotePath.Format(_c, "/umowa.txt")));

        Assert.Equal("WAŻNE", Encoding.UTF8.GetString(_ftp.Files["/umowa.txt"]));
    }

    [Theory]
    [InlineData("426 przerwane")]
    [InlineData("226 koniec")] // serwer, który nie zauważył, że wysłał za mało
    public async Task Download_cut_short_is_an_error_not_a_shorter_file(string reply)
    {
        _ftp.Lists["/"] = new[] { "-rw-r--r-- 1 u g 1000 Jan 01 2026 film.bin" };
        _ftp.Files["/film.bin"] = new byte[400];
        _ftp.Sizes["/film.bin"] = 1000;
        _ftp.RetrReply = reply;
        var target = Path.Combine(_tmp, "pobrane");
        Directory.CreateDirectory(target);

        var plan = await RemoteTransfer.PlanAsync(new[] { RemotePath.Format(_c, "/film.bin") }, target, isMove: false, CancellationToken.None);
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: false, null, null, CancellationToken.None);

        Assert.Single(r.Errors);
        Assert.Empty(Directory.GetFiles(target));
    }
}
