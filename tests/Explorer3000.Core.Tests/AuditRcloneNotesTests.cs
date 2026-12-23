using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// rclone na remote typu „local” pomija dowiązania (tylko wpis NOTICE): synchronizacja ma o nich wiedzieć (nie usuwać
/// drugiej strony) i napisać w raporcie. Nieudane ustawienie daty też ma być w raporcie, a nie po cichu.
/// </summary>
[Collection("SyncState")]
public sealed class AuditRcloneNotesTests : SyncTestBase
{
    static bool HaveRclone()
    {
        try { return OperatingSystem.IsLinux() && RcloneCli.RunRaw(["version"], default, TimeSpan.FromSeconds(20)).Code == 0; }
        catch { return false; }
    }

    [Fact]
    public void Links_skipped_by_rclone_are_reported_and_protect_the_other_side()
    {
        if (!HaveRclone()) return;
        Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KTEST_TYPE", "local");
        try
        {
            var src = Dir("chmura", 1);
            var outside = Dir("gdzie-indziej", 1);
            Directory.CreateDirectory(Path.Combine(src, "pod"));
            File.CreateSymbolicLink(Path.Combine(src, "pod", "zdjecie.jpg"), Path.Combine(outside, "plik000.txt"));
            Directory.CreateSymbolicLink(Path.Combine(src, "album"), outside);
            var dst = Dir("lokalny");
            Directory.CreateDirectory(Path.Combine(dst, "pod"));
            File.WriteAllText(Path.Combine(dst, "pod", "zdjecie.jpg"), "moja kopia");
            Directory.CreateDirectory(Path.Combine(dst, "album"));
            File.WriteAllText(Path.Combine(dst, "album", "moje.txt"), "moje");
            var job = Job($"rclone:e3ktest:{src}", dst);

            var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true, Overrides: SyncOverride.DeleteThreshold));
            var r = Run(plan);

            Assert.True(File.Exists(Path.Combine(dst, "pod", "zdjecie.jpg")));
            Assert.True(File.Exists(Path.Combine(dst, "album", "moje.txt")));
            Assert.True(File.Exists(Path.Combine(dst, "plik000.txt")));
            Assert.Contains(r.Log, e => e.Path.EndsWith("/pod/zdjecie.jpg", StringComparison.Ordinal) && e.Action.Contains("dowiązanie") && e.Error == null);
            Assert.Contains(r.Log, e => e.Path.EndsWith("/album", StringComparison.Ordinal) && e.Action.Contains("dowiązanie"));
            Assert.Empty(r.Errors);
        }
        finally
        {
            Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KTEST_TYPE", null);
        }
    }

    [Fact]
    public void Failed_date_on_rclone_remote_is_noted()
    {
        if (!HaveRclone()) return;
        // rclone, któremu nie udaje się „touch” (np. plik innego właściciela albo backend bez zmiany daty).
        var fake = Path.Combine(Root, "rclone-bez-daty");
        File.WriteAllText(fake, "#!/bin/sh\n[ \"$1\" = touch ] && { echo 'ERROR : x: chtimes: operation not permitted' >&2; exit 1; }\nexec rclone \"$@\"\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("EXPLORER3000_RCLONE", fake);
        Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KTEST_TYPE", "local");
        try
        {
            var local = Path.Combine(Dir("tmp"), "pobrany.txt");
            File.WriteAllText(local, "treść");
            var side = new RcloneSide($"rclone:e3ktest:{Dir("cel")}", CancellationToken.None);

            side.Upload(local, "a.txt", DateTime.UtcNow.AddDays(-30), null, CancellationToken.None);

            var (name, why) = Assert.Single(side.DateProblems);
            Assert.Equal("a.txt", name);
            Assert.Contains("chtimes", why);
        }
        finally
        {
            Environment.SetEnvironmentVariable("EXPLORER3000_RCLONE", null);
            Environment.SetEnvironmentVariable("RCLONE_CONFIG_E3KTEST_TYPE", null);
        }
    }
}

/// <summary>Serwer, który przy jednym pliku odmawia daty: wpis w raporcie zamiast ciszy i kopiowania w kółko.</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class AuditServerDateNoteTests : IDisposable
{
    readonly AuditNetFakeDav _dav = new();
    readonly AuditNetRemoteScope _scope;
    readonly RemoteConnection _c;
    readonly string _local = Directory.CreateTempSubdirectory("e3k-data").FullName;

    public AuditServerDateNoteTests()
    {
        _c = _dav.Connection();
        _scope = new AuditNetRemoteScope(_c);
        Remote.Secrets = null;
        Remote.AskSecret = _ => new SecretAnswer("x", false);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _dav.Dispose();
        try { Directory.Delete(_local, true); }
        catch { }
    }

    [Fact]
    public void Refused_date_is_noted()
    {
        _dav.AddDir("/cel");
        _dav.Hook = (ctx, path, body) =>
        {
            if (ctx.Request.HttpMethod != "PROPPATCH") return false;
            if (path.EndsWith("zablokowany.txt", StringComparison.Ordinal)) { AuditNetFakeDav.Reply(ctx, 423); return true; }
            var text = Encoding.UTF8.GetString(body);
            var m = System.Text.RegularExpressions.Regex.Match(text, @"lastmodified>(\d+)<");
            if (!m.Success) { AuditNetFakeDav.Reply(ctx, 403); return true; }
            _dav.Times[path] = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value)).UtcDateTime;
            AuditNetFakeDav.Reply(ctx, 204);
            return true;
        };
        var file = Path.Combine(_local, "zablokowany.txt");
        File.WriteAllText(file, "x");
        var side = new RemoteSide(RemotePath.Format(_c, "/cel"), CancellationToken.None);
        Assert.True(side.PreservesTimes);

        side.Upload(file, "zablokowany.txt", DateTime.UtcNow.AddDays(-30), null, CancellationToken.None);

        Assert.Equal("zablokowany.txt", Assert.Single(side.DateProblems).Path);
    }
}
