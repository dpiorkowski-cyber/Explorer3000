using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Hasło archiwum nie trafia do listy procesów: oficjalny 7-Zip dostaje je na standardowe wejście. p7zip 16.02 pyta
/// przez terminal, więc jemu zostaje argument. Atrapa w PATH zapisuje argumenty i uruchamia prawdziwego 7-Zipa.
/// </summary>
[Collection("SyncState")]
public sealed class AuditSevenZipPasswordTests : SyncTestBase
{
    static readonly string? Real = OperatingSystem.IsLinux()
        ? (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').SelectMany(d => new[] { "7zz", "7z" }.Select(n => Path.Combine(d, n))).FirstOrDefault(File.Exists)
        : null;

    /// <summary>Uruchamia <paramref name="test"/> z atrapą „7zz” pierwszą w PATH; zwraca zapisane wiersze argumentów.</summary>
    string[] WithFake(string? banner, Action<string> test)
    {
        var bin = Dir("bin");
        var log = Path.Combine(Root, "args.log");
        var fake = Path.Combine(bin, "7zz");
        var intro = banner == null ? "" : $"[ $# = 0 ] && {{ printf '\\n{banner}\\n'; exit 0; }}\n";
        File.WriteAllText(fake, $"#!/bin/sh\n{intro}echo \"$*\" >> '{log}'\nexec '{Real}' \"$@\"\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", bin + ":" + path);
        SevenZip.Refresh();
        try { test(fake); }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            SevenZip.Refresh();
        }
        return File.ReadAllLines(log);
    }

    const string Secret = "Tajne zażółć \"$x\" ";

    string Encrypted(string name, bool hideNames, string password = Secret)
    {
        var folder = Dir("src-" + name);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "treść");
        var archive = Path.Combine(Root, name);
        var psi = new System.Diagnostics.ProcessStartInfo(Real!) { WorkingDirectory = folder, RedirectStandardOutput = true };
        foreach (var a in new[] { "a", "-y", "-p" + password, hideNames ? "-mhe=on" : "-mtc=off", archive, "a.txt" }) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return archive;
    }

    /// <summary>Pytanie zadane dopiero w trakcie wypakowywania zostawało pod oknem postępu.</summary>
    [Theory]
    [InlineData("a.zip", false)]
    [InlineData("a.7z", false)]
    [InlineData("a.7z", true)]
    public void Password_is_required_before_extracting_starts(string name, bool hideNames)
    {
        if (Real == null) return;
        const string secret = "tajne"; // zip przyjmuje tylko ASCII
        var archive = Encrypted(name, hideNames, secret);
        var inside = Archives.Combine(archive, "a.txt");
        Assert.False(Assert.Throws<ArchivePasswordException>(() => Archives.RequirePassword([inside])).Wrong);
        Archives.SetPassword(archive, secret);
        Archives.RequirePassword([inside]);

        var open = Path.Combine(Root, "jawne.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(open, System.IO.Compression.ZipArchiveMode.Create)) zip.CreateEntry("a.txt");
        Archives.RequirePassword([Archives.Combine(open, "a.txt")]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Password_is_not_passed_in_arguments(bool hideNames)
    {
        if (Real == null) return;
        var archive = Encrypted("a.7z", hideNames);
        var target = Dir("out");
        var args = WithFake(null, _ =>
        {
            Assert.Equal("a.txt", Assert.Single(SevenZip.List(archive, Secret).Entries).Key);
            SevenZip.Extract(archive, Secret, ["a.txt"], target, key => Path.Combine(target, key), default);

            var wrong = Assert.Throws<ArchivePasswordException>(() => SevenZip.Extract(archive, "złe", ["a.txt"], Dir("o2"), key => Path.Combine(Root, "o2", key), default));
            Assert.True(wrong.Wrong);
            if (hideNames) // bez hasła: prośba o hasło, a nie zawieszenie
                Assert.False(Assert.Throws<ArchivePasswordException>(() => SevenZip.List(archive, null)).Wrong);
            Assert.False(Assert.Throws<ArchivePasswordException>(() => SevenZip.Extract(archive, null, ["a.txt"], Dir("o3"), key => Path.Combine(Root, "o3", key), default)).Wrong);
        });
        Assert.Equal("treść", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.NotEmpty(args);
        Assert.DoesNotContain(args, line => line.Contains("Tajne") || line.Contains("złe"));
    }

    [Fact]
    public void P7zip_still_gets_the_password_in_arguments()
    {
        if (Real == null) return;
        var archive = Encrypted("b.7z", hideNames: true);
        var args = WithFake("7-Zip [64] 16.02 : Copyright (c) 1999-2016 Igor Pavlov : 2016-05-21", _ =>
            Assert.Single(SevenZip.List(archive, Secret).Entries));
        Assert.Contains(args, line => line.Contains("-p" + Secret));
    }
}
