using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Pomocnik roota (E4, D33): sam skrypt w trybie testowym (bez roota: konfiguracja z E3K_HELPER_TEST_CONF, polecenia
/// btrfs tylko wypisywane) - sprawdzanie argumentów i ścieżek - oraz odczyt jego wyników w <see cref="RootHelper"/>.
/// </summary>
[Collection("RootHelper")]
public sealed class RootHelperTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-helper-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _src, _src2, _target, _conf;
    readonly Func<IReadOnlyList<string>, CancellationToken, (int, string, string)> _oldRunner = RootHelper.Runner;

    static string Script()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "packaging", "linux", "root-helper", "explorer3000-root-helper"))) d = d.Parent;
        return Path.Combine(d!.FullName, "packaging", "linux", "root-helper", "explorer3000-root-helper");
    }

    public RootHelperTests()
    {
        _src = Path.Combine(_dir, "src");
        _src2 = Path.Combine(_dir, "inne");
        _target = Path.Combine(_dir, "kopia");
        foreach (var d in new[] { _src, _src2, _target }) Directory.CreateDirectory(d);
        Directory.CreateDirectory(Path.Combine(_src, ".snapshots", "5", "snapshot"));
        File.WriteAllText(Path.Combine(_src, ".snapshots", "5", "info.xml"), "<snapshot>\n  <num>5</num>\n  <date>2026-12-18 10:00:00</date>\n</snapshot>\n");
        Directory.CreateDirectory(Path.Combine(_src, ".snapshots", "7", "snapshot"));
        File.WriteAllText(Path.Combine(_src, ".snapshots", "7", "info.xml"), "<snapshot><date>2026-12-19 09:30:00</date></snapshot>");
        Directory.CreateDirectory(Path.Combine(_src, ".snapshots", "abc", "snapshot")); // nie numer - pomijany
        Directory.CreateDirectory(Path.Combine(_src, ".explorer3000-migawki", "20261219-101500"));
        Directory.CreateDirectory(Path.Combine(_target, "5", "snapshot"));
        _conf = Path.Combine(_dir, "root-helper.conf");
        File.WriteAllText(_conf, $"# test\nsource={_src}\n\ntarget={_target}   # komentarz\n");
        RootHelper.Runner = (args, ct) => Helper(args.ToArray());
    }

    public void Dispose()
    {
        RootHelper.Runner = _oldRunner;
        try { Directory.Delete(_dir, true); } catch { }
    }

    (int Code, string Stdout, string Stderr) Helper(params string[] args)
    {
        var psi = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(Script());
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["E3K_HELPER_TEST_CONF"] = _conf;
        psi.Environment["E3K_HELPER_DRYRUN"] = "1";
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, o.Result, e.Result);
    }

    static bool Skip => !OperatingSystem.IsLinux() || Environment.UserName == "root";

    [Fact]
    public void Allows_only_configured_sources_targets_and_snapshot_places()
    {
        if (Skip) return;
        Assert.Equal("explorer3000-root-helper 1", Helper("version").Stdout.Trim());
        Assert.Contains($"source={_src}", Helper("config").Stdout);

        var snap = Helper("snapshot", _src);
        Assert.Equal(0, snap.Code);
        Assert.Contains("RUN btrfs subvolume snapshot -r --", snap.Stderr); // polecenie na stderr, na stdout tylko ścieżka
        Assert.Matches(@"\.explorer3000-migawki/\d{8}-\d{6}$", snap.Stdout.Trim().Split('\n')[^1]);

        var send = Helper("send", Path.Combine(_src, ".snapshots", "7", "snapshot"), Path.Combine(_src, ".snapshots", "5", "snapshot"), _target);
        Assert.Equal(0, send.Code);
        Assert.Contains($"RUN btrfs send -p {Path.Combine(_src, ".snapshots", "5", "snapshot")} --", send.Stdout);
        Assert.Contains("RUN btrfs receive -- 7", send.Stdout); // względnie, po cd -P do celu
        Assert.Equal(Path.Combine(_target, "7"), send.Stdout.Trim().Split('\n')[^1]);

        // Odmowy: źródło / cel spoza konfiguracji, „..”, migawka spoza dozwolonych miejsc, cudzy cel, zły identyfikator.
        Assert.Equal(2, Helper("snapshot", _src2).Code);
        Assert.Equal(2, Helper("snapshot", "/").Code);
        Assert.Equal(2, Helper("send", Path.Combine(_src, ".snapshots", "7", "snapshot"), "-", _src2).Code);
        Assert.Equal(2, Helper("send", _src + "/.snapshots/7/../5/snapshot", "-", _target).Code);
        Assert.Equal(2, Helper("send", Path.Combine(_src, ".snapshots", "abc", "snapshot"), "-", _target).Code);
        Assert.Equal(2, Helper("send", _src, "-", _target).Code); // podwolumen źródłowy to nie migawka
        Assert.Equal(2, Helper("send", Path.Combine(_src, ".snapshots", "5", "snapshot"), "-", _target).Code); // już jest w celu
        Assert.Equal(2, Helper("delete-snapshot", Path.Combine(_src, ".snapshots", "5", "snapshot")).Code); // snappera nie usuwamy
        Assert.Equal(2, Helper("delete-received", _target, "../src").Code);
        Assert.Equal(2, Helper("delete-received", _target, "5/snapshot").Code);
        Assert.Equal(2, Helper("snapshot", "src").Code); // ścieżka względna
        Assert.Equal(2, Helper("nieznana").Code);
        Assert.Equal(2, Helper().Code);

        var del = Helper("delete-snapshot", Path.Combine(_src, ".explorer3000-migawki", "20261219-101500"));
        Assert.Equal(0, del.Code);
        Assert.Contains("RUN btrfs subvolume delete --", del.Stderr + del.Stdout);
        var delRecv = Helper("delete-received", _target, "5");
        Assert.Equal(0, delRecv.Code);
    }

    [Fact]
    public void Ignores_symlinks_planted_in_target()
    {
        if (Skip) return;
        // Dowiązanie w miejscu odebranej migawki: delete-received go nie zagłębia (nic poza celem nie jest usuwane).
        Directory.CreateSymbolicLink(Path.Combine(_target, "9"), _src);
        var r = Helper("delete-received", _target, "9");
        Assert.Equal(2, r.Code);
        Assert.DoesNotContain("btrfs subvolume delete", r.Stdout + r.Stderr);
        // Ani send do celu, w którym ktoś podstawił dowiązanie pod nazwą migawki.
        Directory.CreateSymbolicLink(Path.Combine(_target, "7"), _src);
        Assert.Equal(2, Helper("send", Path.Combine(_src, ".snapshots", "7", "snapshot"), "-", _target).Code);
    }

    [Fact]
    public void Rejects_bad_config_lines()
    {
        if (Skip) return;
        File.AppendAllText(_conf, "rm -rf /\n");
        var r = Helper("version");
        Assert.Equal(2, r.Code);
        Assert.Contains("niezrozumiały", r.Stderr);
    }

    [Fact]
    public void Lists_snapshots_and_received_through_wrapper()
    {
        if (Skip) return;
        var list = RootHelper.List(_src);
        Assert.Equal(new[] { "5", "7", "20261219-101500" }, list.Select(s => s.Id));
        Assert.Equal(new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc), list[0].Created);
        Assert.True(list[0].IsSnapper);
        Assert.False(list[2].IsSnapper);
        Assert.Equal(Path.Combine(_src, ".snapshots", "7", "snapshot"), list[1].Path);

        var recv = RootHelper.Received(_target);
        Assert.Single(recv);
        Assert.Equal("5", recv[0].Id);

        var ex = Assert.Throws<RootHelperException>(() => RootHelper.List(_src2));
        Assert.Contains("źródło spoza konfiguracji", ex.Message);
    }
}
