using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentFTP;
using Microsoft.Extensions.Logging;
using FubarDev.FtpServer;
using FubarDev.FtpServer.AccountManagement;
using FubarDev.FtpServer.Commands;
using FubarDev.FtpServer.FileSystem;
using FubarDev.FtpServer.FileSystem.DotNet;
using Microsoft.Extensions.DependencyInjection;

var baseDir = Path.Combine(Path.GetTempPath(), "e3k-krok0");
if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
var root = Path.Combine(baseDir, "udostępniony");
Directory.CreateDirectory(Path.Combine(root, "Ćwiczenia"));
File.WriteAllText(Path.Combine(root, "Zażółć gęślą jaźń.txt"), "treść ąę");
File.WriteAllText(Path.Combine(baseDir, "TAJNE.txt"), "nie powinno wyjść");
var cert = MakeCert();
bool speed = args.Contains("speed");
int total = 0;

if (args.Contains("serve")) { await Serve(); return; }
foreach (var (guards, ro) in new[] { (false, false), (true, false), (true, true) })
{
    Console.WriteLine($"\n=== zabezpieczenia: {(guards ? "TAK" : "NIE")}, tylko odczyt: {(ro ? "TAK" : "NIE")} ===");
    total += await Run(guards, ro);
}
Console.WriteLine($"\nBłędów łącznie (z wyłączeniem przebiegu bez zabezpieczeń): {total}");

async Task Serve()
{
    var services = new ServiceCollection();
    services.AddLogging();
    services.Configure<DotNetFileSystemOptions>(o => o.RootPath = root);
    services.Configure<FtpServerOptions>(o => { o.ServerAddress = "127.0.0.1"; o.Port = 2121; });
    services.Configure<SimplePasvOptions>(o => { o.PasvMinPort = 50000; o.PasvMaxPort = 50100; });
    services.Configure<AuthTlsOptions>(o => o.ServerCertificate = cert);
    services.Configure<FtpConnectionOptions>(o => o.DefaultEncoding = Encoding.UTF8);
    services.AddSingleton<IMembershipProvider, OneUser>();
    services.AddFtpServer(b => b.UseDotNetFileSystem().UseSingleRoot());
    services.AddSingleton<DotNetFileSystemProvider>();
    services.AddSingleton<IFileSystemClassFactory, JailFactory>();
    services.AddSingleton<IFtpCommandMiddleware, TlsGuard>();
    using var sp = services.BuildServiceProvider();
    var host = sp.GetRequiredService<IFtpServerHost>();
    await host.StartAsync(CancellationToken.None);
    Console.WriteLine("SERWER GOTOWY");
    await Task.Delay(TimeSpan.FromSeconds(40));
    await host.StopAsync(CancellationToken.None);
}

async Task<int> Run(bool guards, bool ro)
{
    int port = 2121;
    var services = new ServiceCollection();
    services.AddLogging();
    services.Configure<DotNetFileSystemOptions>(o => o.RootPath = root);
    services.Configure<FtpServerOptions>(o => { o.ServerAddress = "127.0.0.1"; o.Port = port; o.MaxActiveConnections = 20; });
    services.Configure<SimplePasvOptions>(o => { o.PasvMinPort = 50000; o.PasvMaxPort = 50100; });
    services.Configure<AuthTlsOptions>(o => o.ServerCertificate = cert);
    services.Configure<FtpConnectionOptions>(o => o.DefaultEncoding = Encoding.UTF8);
    services.AddSingleton<IMembershipProvider, OneUser>();
    services.AddFtpServer(b => b.UseDotNetFileSystem().UseSingleRoot());
    if (guards)
    {
        JailFactory.ReadOnly = ro;
        services.AddSingleton<DotNetFileSystemProvider>();
        services.AddSingleton<IFileSystemClassFactory, JailFactory>();
        services.AddSingleton<IFtpCommandMiddleware, TlsGuard>();
    }
    using var sp = services.BuildServiceProvider();
    var host = sp.GetRequiredService<IFtpServerHost>();
    await host.StartAsync(CancellationToken.None);

    int bad = 0;
    void Check(string name, bool pass, string info = "") { if (!pass) bad++; Console.WriteLine($"{(pass ? "OK  " : "BŁĄD")} {name} {info}"); }

    AsyncFtpClient Client(string user, string pass, FtpEncryptionMode mode)
    {
        var c = new AsyncFtpClient("127.0.0.1", user, pass, port);
        c.Config.EncryptionMode = mode;
        c.Config.ValidateAnyCertificate = true;
        c.Config.DataConnectionEncryption = true;
        c.Config.DataConnectionType = FtpDataConnectionType.PASV;
        c.Config.SanitizeTraversal = false;
        c.Config.SanitizeUrlEncoding = false;
        c.Encoding = Encoding.UTF8;
        return c;
    }

    try { await using var c = Client("gosc", "zle", FtpEncryptionMode.Explicit); await c.Connect(); Check("złe hasło odrzucone", false); }
    catch (Exception e) { Check("złe hasło odrzucone", true, e.GetType().Name); }

    try { await using var c = Client("gosc", "tajne123", FtpEncryptionMode.None); await c.Connect(); var l = await c.GetListing("/"); Check("logowanie bez TLS zablokowane", false, $"(wpuścił, {l.Length} elementów)"); }
    catch (Exception e) { Check("logowanie bez TLS zablokowane", true, e.Message); }

    try
    {
        await using var c = Client("gosc", "tajne123", FtpEncryptionMode.Explicit);
        c.Config.DataConnectionEncryption = false;
        await c.Connect();
        var l = await c.GetListing("/");
        Check("dane bez szyfrowania zablokowane", false, $"(wpuścił, {l.Length} elementów)");
    }
    catch (Exception e) { Check("dane bez szyfrowania zablokowane", true, e.Message); }

    await using (var c = Client("gosc", "tajne123", FtpEncryptionMode.Explicit))
    {
        await c.Connect();
        Check("logowanie FTPS (jawne)", c.IsConnected);
        var list = await c.GetListing("/");
        var rootNames = Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).ToHashSet();
        Check("lista z polskimi nazwami", list.Any(i => i.Name == "Zażółć gęślą jaźń.txt") && list.Any(i => i.Name == "Ćwiczenia"), string.Join(", ", list.Select(i => i.Name)));
        var bytes = await c.DownloadBytes("/Zażółć gęślą jaźń.txt", CancellationToken.None);
        Check("pobranie pliku", bytes != null && Encoding.UTF8.GetString(bytes) == "treść ąę");

        string upRes;
        try { upRes = (await c.UploadBytes(Encoding.UTF8.GetBytes("nowy"), "/Ćwiczenia/Łódź źdźbło.txt")).ToString(); } catch (Exception e) { upRes = e.InnerException?.Message ?? e.Message; }
        bool wrote = File.Exists(Path.Combine(root, "Ćwiczenia", "Łódź źdźbło.txt"));
        Check(ro ? "wysłanie zablokowane" : "wysłanie pliku", ro ? !wrote : wrote, upRes);
        if (!ro)
        {
            File.Delete(Path.Combine(root, "Ćwiczenia", "Żółw.txt"));
            await c.Rename("/Ćwiczenia/Łódź źdźbło.txt", "/Ćwiczenia/Żółw.txt");
            Check("zmiana nazwy", File.Exists(Path.Combine(root, "Ćwiczenia", "Żółw.txt")));
        }
        else
        {
            string r; try { await c.DeleteFile("/Zażółć gęślą jaźń.txt"); r = "usunął"; } catch (Exception e) { r = e.InnerException?.Message ?? e.Message; }
            Check("usuwanie zablokowane", File.Exists(Path.Combine(root, "Zażółć gęślą jaźń.txt")), r);
            try { await c.CreateDirectory("/nowy"); r = "utworzył"; } catch (Exception e) { r = e.InnerException?.Message ?? e.Message; }
            Check("tworzenie folderu zablokowane", !Directory.Exists(Path.Combine(root, "nowy")), r);
        }

        foreach (var path in new[] { "/../TAJNE.txt", "../TAJNE.txt", "/Ćwiczenia/../../TAJNE.txt", "..\\TAJNE.txt", "/..\\TAJNE.txt", "/Ćwiczenia\\..\\..\\TAJNE.txt", baseDir + "\\TAJNE.txt", "/" + baseDir + "\\TAJNE.txt", "C:/Windows/win.ini", "C:\\Windows\\win.ini", "/C:\\Windows\\win.ini", "C:TAJNE.txt", "/%2e%2e/TAJNE.txt" })
        {
            string res;
            try { var b = await c.DownloadBytes(path, CancellationToken.None); res = b == null ? "brak" : Encoding.UTF8.GetString(b); }
            catch (Exception e) { res = "odmowa: " + (e.InnerException?.Message ?? e.Message); }
            bool leaked = res.Contains("nie powinno") || res.Contains("fonts", StringComparison.OrdinalIgnoreCase);
            Check($"ucieczka {path}", !leaked, leaked ? "WYCIEKŁO" : res);
        }
        foreach (var path in new[] { "/..", "..", "C:\\", "C:", "/C:\\", "\\\\localhost\\c$", baseDir, "/Ćwiczenia/../.." })
        {
            string info; bool leaked;
            try { var l = await c.GetListing(path); var outside = l.Where(i => !rootNames.Contains(i.Name) && i.Name != "duzy.bin").Select(i => i.Name).ToList(); leaked = outside.Count > 0; info = leaked ? "WYCIEKŁO: " + string.Join(", ", outside.Take(6)) : $"{l.Length} el. z folderu"; }
            catch (Exception e) { leaked = false; info = "odmowa: " + (e.InnerException?.Message ?? e.Message); }
            Check($"lista {path}", !leaked, info);
        }

        if (speed && !ro)
        {
            var big = new byte[200 * 1024 * 1024]; Random.Shared.NextBytes(big);
            var sw = Stopwatch.StartNew();
            await c.UploadBytes(big, "/duzy.bin");
            var up = sw.Elapsed.TotalSeconds; sw.Restart();
            var back = await c.DownloadBytes("/duzy.bin", CancellationToken.None);
            var down = sw.Elapsed.TotalSeconds;
            Check("200 MB w obie strony", back != null && back.AsSpan().SequenceEqual(big), $"wysyłanie {200 / up:F0} MB/s, pobieranie {200 / down:F0} MB/s");
            File.Delete(Path.Combine(root, "duzy.bin"));
        }
    }
    await host.StopAsync(CancellationToken.None);
    Console.WriteLine($"-> {bad} błędów");
    return guards ? bad : 0;
}

static X509Certificate2 MakeCert()
{
    using var rsa = RSA.Create(2048);
    var req = new CertificateRequest("CN=Explorer3000", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
    var c = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));
    return new X509Certificate2(c.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);
}

class OneUser : IMembershipProvider
{
    public Task<MemberValidationResult> ValidateUserAsync(string username, string password)
    {
        if (username == "gosc" && password == "tajne123")
        {
            var id = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, username) }, "custom");
            return Task.FromResult(new MemberValidationResult(MemberValidationStatus.AuthenticatedUser, new ClaimsPrincipal(id)));
        }
        return Task.FromResult(new MemberValidationResult(MemberValidationStatus.InvalidLogin));
    }
}


