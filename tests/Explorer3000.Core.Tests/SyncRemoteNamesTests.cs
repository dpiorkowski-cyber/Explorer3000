using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Nazwy i błędy z serwera w synchronizacji: atrapy WebDAV i FTP na 127.0.0.1.</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class SyncRemoteNamesTests : IDisposable
{
    readonly AuditNetFakeDav _dav = new();
    readonly AuditNetFakeFtp _ftp = new();
    readonly AuditNetRemoteScope _scope;
    readonly RemoteConnection _davC, _ftpC;
    readonly string _tmp = Directory.CreateTempSubdirectory("e3k-sync-remote").FullName;
    readonly string? _oldConfig = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);

    public SyncRemoteNamesTests()
    {
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, Path.Combine(_tmp, "config"));
        _davC = _dav.Connection();
        _ftpC = _ftp.Connection();
        _scope = new AuditNetRemoteScope(_davC, _ftpC);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _dav.Dispose();
        _ftp.Dispose();
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _oldConfig);
        try { Directory.Delete(_tmp, true); } catch { }
    }

    string Local(params string[] parts) => Directory.CreateDirectory(Path.Combine([_tmp, .. parts])).FullName;

    static SyncPlan Plan(string left, string right, SyncMode mode = SyncMode.Mirror) => SyncEngine.Plan(
        new SyncJob { Name = "zdalne", Mode = mode, Pairs = { new SyncPair { Left = left, Right = right } } },
        new SyncPlanOptions(Interactive: true));

    [Theory]
    [InlineData("a%20b", "a b")]
    [InlineData(@"c\d", "c/d")]
    public void Upload_goes_into_the_folder_with_exactly_that_name(string name, string wrong)
    {
        if (OperatingSystem.IsWindows()) return; // „\” w nazwie tylko na Linuksie
        _dav.AddDir("/cel");
        var source = Local("zrodlo");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(source, name)).FullName, "plik.txt"), "treść");

        var result = SyncEngine.Execute(Plan(source, RemotePath.Format(_davC, "/cel")), new DeletingTrash());

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.Equal("treść", _dav.Text($"/cel/{name}/plik.txt"));
        Assert.DoesNotContain("/cel/" + wrong, _dav.Nodes.Keys);
    }

    [Fact]
    public void Server_name_that_cannot_be_a_local_file_is_reported_and_not_written()
    {
        _dav.AddDir("/dane");
        _dav.AddFile("/dane/zwykły.txt", "ok");
        _dav.AddFile(@"/dane/a\..\..\ucieczka.txt", "zła nazwa");
        var target = Local("g", "cel");

        var plan = Plan(RemotePath.Format(_davC, "/dane"), target);
        var result = SyncEngine.Execute(plan, new DeletingTrash());

        Assert.Equal(["zwykły.txt"], Directory.GetFiles(target).Select(Path.GetFileName));
        Assert.Contains(result.Errors, e => e.Contains("ucieczka.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void Server_name_with_slashes_never_leaves_the_pair_folder()
    {
        _ftp.Lists["/dane"] = ["-rw-r--r--    1 0        0               4 Jan 01 10:00 ../../ucieczka.txt"];
        _ftp.Files["/dane/../../ucieczka.txt"] = "zle!"u8.ToArray();
        _ftp.Files["/ucieczka.txt"] = "zle!"u8.ToArray();
        var target = Local("g", "h", "cel");

        var result = SyncEngine.Execute(Plan(RemotePath.Format(_ftpC, "/dane"), target), new DeletingTrash());

        Assert.False(File.Exists(Path.Combine(_tmp, "g", "ucieczka.txt")), string.Join("; ", result.Errors));
        Assert.False(File.Exists(Path.Combine(_tmp, "g", "h", "ucieczka.txt")));
    }

    [Fact]
    public void Folder_the_ftp_server_refuses_to_list_is_not_treated_as_empty()
    {
        _ftp.Lists["/dane"] = ["drwxr-xr-x    2 0        0            4096 Jan 01 10:00 pod"]; // „pod”: 550
        var target = Local("cel");
        File.WriteAllText(Path.Combine(Local("cel", "pod"), "kopia.txt"), "jedyna kopia");

        var result = SyncEngine.Execute(Plan(RemotePath.Format(_ftpC, "/dane"), target), new DeletingTrash());

        Assert.True(File.Exists(Path.Combine(target, "pod", "kopia.txt")));
        Assert.False(result.Ok);
    }
}
