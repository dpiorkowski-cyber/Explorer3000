using System.Formats.Tar;
using System.IO.Compression;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>„Spakuj…” na serwerze (prywatny sshd): archiwum powstaje obok plików, a po pracy nic po niej nie zostaje.</summary>
[Collection("SshServer")]
public sealed class RemotePackTests : IDisposable
{
    readonly SshServerFixture _s;
    readonly RemoteConnection _c;
    readonly string _root = Directory.CreateTempSubdirectory("e3k-sftp-pakowanie").FullName;
    readonly List<string> _warnings = new();
    readonly List<SyncProgress> _progress = new();

    public RemotePackTests(SshServerFixture s)
    {
        _s = s;
        _c = new RemoteConnection
        {
            Name = "devtest", Protocol = RemoteProtocol.Sftp, Host = "devtest", Port = s.Port, User = s.User,
            Auth = RemoteAuth.Key, KeyPath = s.Available ? s.Key("user_rsa") : null,
        };
        Remote.Secrets = null;
        Remote.ConfirmHostKey = _ => true;
        Remote.AskSecret = null;
        Remote.ConnectionChanged = null;
        Remote.Connections = () => new[] { _c };
        if (!s.Available) return;
        s.AgentClear();
        File.Delete(s.Key("known_hosts"));
        s.Config(agent: false);
    }

    public void Dispose()
    {
        Remote.Disconnect(_c);
        Remote.ConfirmHostKey = null;
        Remote.Connections = null;
        try { Directory.Delete(_root, true); } catch { }
    }

    string Uri(string path) => RemotePath.Format(_c, Path.Combine(_root, path));

    string Put(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    sealed class Listed(List<SyncProgress> list) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) { lock (list) list.Add(value); }
    }

    async Task<string> Pack(string name, Archives.PackFormat format, string[] sources, string? password = null, CancellationToken ct = default, IProgress<SyncProgress>? progress = null)
    {
        using var job = new RemotePack(sources.Select(Uri).ToList(), RemotePath.Format(_c, _root));
        return await job.RunAsync(name, format, PackLevel.Normal, password, progress ?? new Listed(_progress), _warnings, ct);
    }

    static void NothingLeft() => Assert.Empty(Directory.GetFileSystemEntries(RemotePack.Place));

    string[] Names() => Directory.GetFileSystemEntries(_root).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Fact]
    public async Task Zip_of_folder_and_file_appears_next_to_them()
    {
        if (!_s.Available) return;
        Put("projekt/src/główny.txt", "zażółć");
        Put("projekt/pusty/.zostaw", "");
        Put("list żółty.txt", "gęślą");
        using (var job = new RemotePack([Uri("projekt"), Uri("list żółty.txt")], RemotePath.Format(_c, _root)))
        {
            var count = await job.CountAsync();
            Assert.Equal((3L, 18L), (count.Files, count.Bytes));
            Assert.False(await job.ExistsAsync("paczka.zip"));
        }
        var summary = await Pack("paczka.zip", Archives.PackFormat.Zip, ["projekt", "list żółty.txt"]);

        Assert.Contains("paczka.zip", summary);
        Assert.Empty(_warnings);
        Assert.Equal(["list żółty.txt", "paczka.zip", "projekt"], Names());
        using var zip = ZipFile.OpenRead(Path.Combine(_root, "paczka.zip"));
        Assert.Equal("zażółć", new StreamReader(zip.GetEntry("projekt/src/główny.txt")!.Open()).ReadToEnd());
        Assert.Equal("gęślą", new StreamReader(zip.GetEntry("list żółty.txt")!.Open()).ReadToEnd());
        lock (_progress)
            foreach (var stage in new[] { "1", "2", "3" }) Assert.Contains(_progress, p => p.Current.Contains($" {stage} ")); // trzy etapy po kolei
        NothingLeft();
    }

    [Fact]
    public async Task Tar_keeps_rights_and_follows_links()
    {
        if (!_s.Available || OperatingSystem.IsWindows()) return;
        var run = Put("program/start.sh", "#!/bin/sh\n");
        File.SetUnixFileMode(run, (UnixFileMode)0b111_101_101);
        File.SetLastWriteTimeUtc(run, new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc));
        File.CreateSymbolicLink(Path.Combine(_root, "program/skrót.sh"), run);
        Directory.CreateSymbolicLink(Path.Combine(_root, "program/w kółko"), _root);

        await Pack("program.tar.gz", Archives.PackFormat.TarGz, ["program"]);

        var entries = new Dictionary<string, TarEntry>();
        await using (var file = new GZipStream(File.OpenRead(Path.Combine(_root, "program.tar.gz")), CompressionMode.Decompress))
        await using (var tar = new TarReader(file))
            while (await tar.GetNextEntryAsync(copyData: true) is { } e) entries[e.Name.TrimEnd('/')] = e;
        Assert.Equal((UnixFileMode)0b111_101_101, entries["program/start.sh"].Mode);
        Assert.Equal(new DateTime(2024, 5, 6, 7, 8, 10, DateTimeKind.Utc), entries["program/start.sh"].ModificationTime.UtcDateTime);
        Assert.Equal(TarEntryType.RegularFile, entries["program/skrót.sh"].EntryType);
        Assert.Contains("w kółko", Assert.Single(_warnings)); // do folderów spoza zaznaczenia nie wchodzi i mówi o tym
        NothingLeft();
    }

    [Fact]
    public async Task Same_names_from_two_folders_both_go_in()
    {
        if (!_s.Available) return;
        Put("a/raport.txt", "pierwszy");
        Put("b/raport.txt", "drugi");
        await Pack("raporty.zip", Archives.PackFormat.Zip, ["a/raport.txt", "b/raport.txt"]);
        using var zip = ZipFile.OpenRead(Path.Combine(_root, "raporty.zip"));
        Assert.Equal(["drugi", "pierwszy"], zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()).Order());
        Assert.Empty(_warnings);
    }

    [Fact]
    public async Task Taken_name_is_refused_and_the_file_stays()
    {
        if (!_s.Available) return;
        Put("dane.txt", "x");
        Put("dane.zip", "czyjeś");
        var ex = await Assert.ThrowsAsync<IOException>(() => Pack("dane.zip", Archives.PackFormat.Zip, ["dane.txt"]));
        Assert.Contains("dane.zip", ex.Message);
        Assert.Equal("czyjeś", File.ReadAllText(Path.Combine(_root, "dane.zip")));
        NothingLeft();
    }

    [Fact]
    public async Task Unreadable_file_is_skipped_with_a_warning()
    {
        if (!_s.Available || OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        Put("folder/dobry.txt", "dobry");
        File.SetUnixFileMode(Put("folder/tajny.txt", "tajny"), UnixFileMode.None);
        await Pack("folder.zip", Archives.PackFormat.Zip, ["folder"]);
        Assert.Contains("tajny.txt", Assert.Single(_warnings));
        using var zip = ZipFile.OpenRead(Path.Combine(_root, "folder.zip"));
        Assert.NotNull(zip.GetEntry("folder/dobry.txt"));
        Assert.Null(zip.GetEntry("folder/tajny.txt"));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("3")]
    public async Task Interrupted_work_leaves_nothing(string stage)
    {
        if (!_s.Available) return;
        var random = new byte[3_000_000];
        Random.Shared.NextBytes(random);
        for (int i = 0; i < 5; i++) File.WriteAllBytes(Path.Combine(_root, $"duży {i}.bin"), random);
        var before = Names();
        using var stop = new CancellationTokenSource();
        var progress = new StopAt(p => p.Current.Contains($" {stage} ") && p.BytesDone > 0, stop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Pack("duże.zip", Archives.PackFormat.Zip, before, ct: stop.Token, progress: progress));
        Assert.Equal(before, Names());
        NothingLeft();
    }

    sealed class StopAt(Func<SyncProgress, bool> when, CancellationTokenSource stop) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) { if (when(value)) stop.Cancel(); }
    }

    [Fact]
    public async Task Password_protects_the_archive_on_the_server()
    {
        if (!_s.Available || PackPassword.Unavailable(Archives.PackFormat.Zip) != null) return;
        Put("umowa.txt", "tajne");
        await Pack("umowa.zip", Archives.PackFormat.Zip, ["umowa.txt"], password: "mocne-haslo");
        Assert.DoesNotContain("tajne", File.ReadAllText(Path.Combine(_root, "umowa.zip")));
        using var zip = ZipFile.OpenRead(Path.Combine(_root, "umowa.zip"));
        Assert.ThrowsAny<Exception>(() => new StreamReader(zip.GetEntry("umowa.txt")!.Open()).ReadToEnd());
        NothingLeft();
    }

    [Fact]
    public void Window_says_what_it_costs()
    {
        var count = new PackCount(12, 600, 0);
        Assert.False(RemotePack.MayNotFit(count, 1200));
        Assert.True(RemotePack.MayNotFit(count, 1199)); // pobrane pliki i archiwum obok nich
        Assert.False(RemotePack.MayNotFit(count, null));
        Assert.Contains("12", RemotePack.SizeText(count, false, null));
        Assert.NotEqual(RemotePack.SizeText(count, false, 1200), RemotePack.SizeText(count, false, 1199));
    }

    [Fact]
    public void Free_space_is_known_before_the_work_folder_exists()
    {
        Assert.NotNull(RemotePack.FreeSpace(Path.Combine(_root, "nie", "ma", "jeszcze")));
        Assert.True(RemotePack.MayNotFit(new PackCount(1, long.MaxValue / 2, 0), RemotePack.FreeSpace(_root)));
    }

    [Fact]
    public void Speed_counts_from_zero_in_the_next_stage()
    {
        var m = new SyncSpeedMeter();
        for (int i = 0; i <= 10; i++) m.Add(i, i * 10_000_000L, 0);
        for (int i = 0; i <= 5; i++) m.Add(11 + i, i * 1_000_000L, 0);
        Assert.Equal(1_000_000, m.BytesPerSecond, 0);
    }
}
