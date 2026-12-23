using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja aktualizacji (numery P… z raportu audytu).</summary>
public sealed class AuditUpdateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-audit-upd-" + Guid.NewGuid().ToString("N")[..8]);
    readonly List<string> _downloaded = new();
    readonly List<TcpListener> _servers = new();

    public AuditUpdateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var s in _servers) s.Stop();
        foreach (var f in _downloaded)
        {
            try { File.Delete(f); } catch { }
        }
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>Serwer HTTP na jedno pobranie: nagłówki (długość <paramref name="declared"/>), treść, potem koniec albo cisza.</summary>
    string Serve(byte[] body, long? declared = null, bool stall = false)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _servers.Add(listener);
        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var request = new byte[4096];
            _ = await stream.ReadAsync(request);
            var head = $"HTTP/1.1 200 OK\r\nContent-Length: {declared ?? body.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            await stream.WriteAsync(body);
            await stream.FlushAsync();
            if (stall) await Task.Delay(TimeSpan.FromSeconds(30));
        });
        return $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/plik";
    }

    static UpdateInfo Info(string url, string? sha, string name) =>
        new(new Version(9, 0, 0), "v9.0.0", "https://example.invalid", null, url, name, 0, sha);

    static string Name() => $"explorer3000_audit-{Guid.NewGuid():N}_amd64.deb";

    static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // ---------------------------------------------------------- P3: brak sumy przerywa

    [Fact]
    public async Task P3_ReleaseWithoutSha256_IsNotDownloaded()
    {
        var url = Serve("pakiet"u8.ToArray());
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            _downloaded.Add(await Updates.DownloadAsync(Info(url, null, Name()), null)));
    }

    // ---------------------------------------------------------- P4: nie we wspólnym /tmp

    [Fact]
    public async Task P4_DownloadGoesToPrivateFolder_NotSharedTmp()
    {
        if (!OperatingSystem.IsLinux()) return;
        var data = "pakiet"u8.ToArray();
        var file = await Updates.DownloadAsync(Info(Serve(data), Sha(data), Name()), null);
        _downloaded.Add(file);

        Assert.False(file.StartsWith(Path.GetTempPath(), StringComparison.Ordinal), file);
        var mode = File.GetUnixFileMode(Path.GetDirectoryName(file)!);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
    }

    // ---------------------------------------------------------- P8: urwane i stojące pobieranie

    [Fact]
    public async Task P8_StalledDownload_TimesOutAndRemovesPartFile()
    {
        var url = Serve("po"u8.ToArray(), declared: 1000, stall: true);
        var name = Name();
        var task = Updates.DownloadAsync(Info(url, Sha("x"u8.ToArray()), name), null, _dir, TimeSpan.FromSeconds(1), default);
        var first = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(first == task, "pobieranie wisi bez końca");
        await Assert.ThrowsAsync<TimeoutException>(() => task);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task P8_TruncatedDownload_FailsAndRemovesPartFile()
    {
        var url = Serve("po"u8.ToArray(), declared: 1000);
        await Assert.ThrowsAnyAsync<Exception>(() => Updates.DownloadAsync(Info(url, Sha("x"u8.ToArray()), Name()), null, _dir, TimeSpan.FromSeconds(5), default));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    // ---------------------------------------------------------- P6: aktualizacja z tar.gz nie kasuje cudzych plików

    /// <summary>Folder programu z archiwum w <paramref name="name"/>, przy <paramref name="extra"/> z cudzymi plikami obok.</summary>
    string AppDir(string name, bool extra)
    {
        var app = Path.Combine(_dir, "home", name);
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, "explorer3000"), "old");
        File.WriteAllText(Path.Combine(app, "LICENSE"), "MIT");
        File.WriteAllText(Path.Combine(app, "explorer3000.desktop"), "[Desktop Entry]");
        if (extra)
        {
            Directory.CreateDirectory(Path.Combine(app, "zdjęcia"));
            File.WriteAllText(Path.Combine(app, "zdjęcia", "a.jpg"), "foto");
            File.WriteAllText(Path.Combine(app, ".ukryte"), "moje");
        }
        return app;
    }

    string Archive()
    {
        var src = Path.Combine(_dir, "pack", "explorer3000");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "explorer3000"), "new");
        File.WriteAllText(Path.Combine(src, "LICENSE"), "MIT");
        File.WriteAllText(Path.Combine(src, "explorer3000.desktop"), "[Desktop Entry]");
        var archive = Path.Combine(_dir, "Explorer3000-9.0.0-linux-x64.tar.gz");
        using (var fs = File.Create(archive))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            TarFile.CreateFromDirectory(src, gz, includeBaseDirectory: true);
        return archive;
    }

    static int Sh(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-c", script, "sh" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        _ = err.Result;
        return p.ExitCode;
    }

    [Theory]
    [InlineData("apps", false)]
    [InlineData("apps", true)]
    public void P6_TarballUpdate_RefusesToDeleteForeignFiles(string folder, bool root)
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir(folder, extra: true);
        var archive = Archive();
        if (root) Assert.NotEqual(0, Sh(UpdateCommands.SystemTarballScript, archive, app, Sha(File.ReadAllBytes(archive))));
        else Assert.NotNull(TarballInstall.Apply(archive, app));

        Assert.Equal("foto", File.ReadAllText(Path.Combine(app, "zdjęcia", "a.jpg")));
        Assert.Equal("moje", File.ReadAllText(Path.Combine(app, ".ukryte")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "explorer3000")));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!)); // bez folderów pośrednich
    }

    [Theory]
    [InlineData("e3k", false, false)]          // zmieniona nazwa, same pliki programu
    [InlineData("e3k", false, true)]
    [InlineData("explorer3000", true, false)]  // folder programu użytkownika: jego pliki przechodzą do nowej wersji
    [InlineData("explorer3000", true, true)]   // folder roota (/opt/explorer3000): dokładnie to, co w archiwum
    public void P6_TarballUpdate_StillReplacesProgramFolder(string folder, bool extra, bool root)
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir(folder, extra);
        File.WriteAllText(Path.Combine(app, ".directory"), "[Desktop Entry]"); // ustawienia widoku z Dolphina
        var archive = Archive();
        if (root) Assert.Equal(0, Sh(UpdateCommands.SystemTarballScript, archive, app, Sha(File.ReadAllBytes(archive))));
        else Assert.Null(TarballInstall.Apply(archive, app));
        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "explorer3000")));
        if (extra && !root)
        {
            Assert.Equal("foto", File.ReadAllText(Path.Combine(app, "zdjęcia", "a.jpg")));
            Assert.Equal("moje", File.ReadAllText(Path.Combine(app, ".ukryte")));
        }
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!)); // bez folderów pośrednich
    }

    // ---------------------------------------------------------- program jest na swoim miejscu w każdej chwili

    /// <summary>
    /// Przerwanie w dowolnym momencie (wyłączenie komputera, zabity proces) nie może zostawić programu pod nazwą
    /// tymczasową. Obserwator sprawdza w kółko, czy plik programu jest; podmiana dwiema zmianami nazw ma chwilę,
    /// w której go nie ma.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TarballUpdate_ProgramIsInPlaceAtEveryMoment(bool root)
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir("explorer3000", extra: false);
        var exe = Path.Combine(app, "explorer3000");
        var archive = Archive();
        var sha = Sha(File.ReadAllBytes(archive));
        int missing = 0;
        using var done = new CancellationTokenSource();
        var watcher = new Thread(() =>
        {
            while (!done.IsCancellationRequested)
                if (!File.Exists(exe)) missing++;
        });
        watcher.Start();
        try
        {
            for (int i = 0; i < (root ? 60 : 300); i++)
                if (root) Assert.Equal(0, Sh(UpdateCommands.SystemTarballScript, archive, app, sha));
                else Assert.Null(TarballInstall.Apply(archive, app));
        }
        finally
        {
            done.Cancel();
            watcher.Join();
        }
        Assert.Equal(0, missing);
        Assert.Equal("new", File.ReadAllText(exe));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!));
    }

    [Fact]
    public void TarballUpdate_UserFilesLeftByAnInterruptedUpdateComeBack()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir("explorer3000", extra: false);
        // Poprzednia aktualizacja przerwana po podmianie: stara wersja z plikami użytkownika została obok.
        var left = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(app)!, ".explorer3000-old")).FullName;
        File.WriteAllText(Path.Combine(left, "explorer3000"), "starsza");
        File.WriteAllText(Path.Combine(left, "moje.txt"), "moje");

        Assert.Null(TarballInstall.Apply(Archive(), app));

        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "explorer3000")));
        Assert.Equal("moje", File.ReadAllText(Path.Combine(app, "moje.txt")));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!));
    }

    [Fact]
    public void TarballUpdate_WithoutExchange_StillWorks()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir("explorer3000", extra: true);
        var old = TarballInstall.Exchange;
        TarballInstall.Exchange = (_, _) => false; // system plików bez RENAME_EXCHANGE
        try { Assert.Null(TarballInstall.Apply(Archive(), app)); }
        finally { TarballInstall.Exchange = old; }

        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "explorer3000")));
        Assert.Equal("moje", File.ReadAllText(Path.Combine(app, ".ukryte")));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!));
    }

    [Fact]
    public void RootScript_WithMvWithoutExchange_StillWorks()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir("explorer3000", extra: false);
        var bin = Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName;
        var mv = Path.Combine(bin, "mv"); // coreutils sprzed 9.5 nie zna --exchange
        File.WriteAllText(mv, "#!/bin/sh\n[ \"$1\" = --exchange ] && exit 1\nexec /bin/mv \"$@\"\n");
        File.SetUnixFileMode(mv, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var archive = Archive();

        Assert.Equal(0, Sh($"PATH='{bin}':$PATH\n" + UpdateCommands.SystemTarballScript, archive, app, Sha(File.ReadAllBytes(archive))));

        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "explorer3000")));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!));
    }

    // ---------------------------------------------------------- P5: plik sprawdzany przez roota, na kopii

    [Fact]
    public void P5_RootScript_VerifiesCopyBeforeInstalling()
    {
        if (!OperatingSystem.IsLinux()) return;
        var package = Path.Combine(_dir, "pakiet $(x).deb");
        File.WriteAllText(package, "pakiet");
        var seen = Path.Combine(_dir, "seen");
        // Zamiast apt: zapisuje, który plik dostał i z jaką treścią.
        var installer = Path.Combine(_dir, "instalator.sh");
        File.WriteAllText(installer, "#!/bin/sh\nfor f in \"$@\"; do last=$f; done\nprintf '%s\\n' \"$last\" > \"$1\"\ncat \"$last\" >> \"$1\"\n");
        File.SetUnixFileMode(installer, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var ok = UpdateCommands.Verified(Sha("pakiet"u8.ToArray()), [installer, seen, package]);
        Assert.Equal("/bin/sh", ok[0]);
        Assert.Equal(0, Sh(ok[2], ok[4..]));
        var lines = File.ReadAllText(seen).Split('\n');
        Assert.NotEqual(package, lines[0]);                  // instaluje kopię, której użytkownik nie podmieni
        Assert.EndsWith("/pakiet $(x).deb", lines[0]);
        Assert.Equal("pakiet", lines[1]);
        Assert.False(File.Exists(lines[0]));                 // sprzątnięta po instalacji

        File.Delete(seen);
        File.WriteAllText(package, "podmieniony");
        Assert.Equal(UpdateCommands.ChangedFileExit, Sh(ok[2], ok[4..]));
        Assert.False(File.Exists(seen));
    }

    [Fact]
    public void P5_SystemTarball_RejectsChangedArchive()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = AppDir("explorer3000", extra: false);
        var archive = Archive();
        Assert.Equal(UpdateCommands.ChangedFileExit, Sh(UpdateCommands.SystemTarballScript, archive, app, Sha("inny"u8.ToArray())));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "explorer3000")));
    }

    // ---------------------------------------------------------- P7: zypper „udane z uwagami”

    [Theory]
    [InlineData(UpdateCommands.Zypper, 0, true)]
    [InlineData(UpdateCommands.Zypper, 102, true)]
    [InlineData(UpdateCommands.Zypper, 103, true)]
    [InlineData(UpdateCommands.Zypper, 106, true)]
    [InlineData(UpdateCommands.Zypper, 107, true)]
    [InlineData(UpdateCommands.Zypper, 104, false)]
    [InlineData(UpdateCommands.Zypper, 4, false)]
    [InlineData(UpdateCommands.Dnf, 106, false)]
    public void P7_ZypperInformationalCodes_AreSuccess(string program, int code, bool ok) => Assert.Equal(ok, UpdateCommands.Succeeded(program, code));

    // ---------------------------------------------------------- P9: „Co nowego” niczego nie wyrzuca

    [Theory]
    [InlineData("{\"body\": \"op", 500)]   // urwane w połowie
    [InlineData("[1, 2]", null)]           // inny kształt
    [InlineData("{\"body\": 5}", null)]
    [InlineData("<html>zaloguj</html>", null)]
    public async Task P9_BrokenReleaseNotes_GiveNull(string response, int? declared)
    {
        var url = Serve(Encoding.UTF8.GetBytes(response), declared);
        Assert.Null(await WhatsNew.FetchFromAsync(url, false, default));
    }

    // ---------------------------------------------------------- P22: aktualizacja w to samo miejsce (Windows)

    [Theory]
    [InlineData(@"C:\Program Files\Explorer3000\", null, true)]
    [InlineData(@"C:\Users\a\AppData\Local\Programs\Explorer3000\", null, false)]
    [InlineData(@"D:\Programy\Explorer3000\", @"D:\Programy\Explorer3000\", true)] // dla wszystkich, poza Program Files
    [InlineData(@"D:\Programy\Explorer3000\", @"d:\programy\explorer3000", true)]
    [InlineData(@"D:\Moje\Explorer3000\", @"C:\Program Files\Explorer3000\", false)] // obok jest druga, dla wszystkich
    [InlineData(@"C:\Program Files (x86)\Explorer3000\", null, false)]
    public void P22_InstallScope(string appDir, string? machine, bool allUsers) =>
        Assert.Equal(allUsers, InstallScope.AllUsers(appDir, @"C:\Program Files", [machine, null]));

    // ---------------------------------------------------------- P26: kopia ustawień przed cofnięciem wersji

    [Fact]
    public void P26_ConfigBackup_IsPrivate()
    {
        if (!OperatingSystem.IsLinux()) return;
        var config = Path.Combine(_dir, "Explorer3000");
        Directory.CreateDirectory(Path.Combine(config, "pod"));
        File.WriteAllText(Path.Combine(config, "pod", "config.json"), "{}");
        var copy = Updates.BackupConfigBeforeDowngrade(config, "1.4.0", DateTime.Now);
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Assert.Equal(owner, File.GetUnixFileMode(copy));
        Assert.Equal(owner, File.GetUnixFileMode(Path.Combine(copy, "pod")));
    }
}
