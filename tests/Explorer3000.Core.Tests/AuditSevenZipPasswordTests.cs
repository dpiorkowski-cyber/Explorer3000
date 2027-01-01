using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Hasło archiwum nie trafia do listy procesów: oficjalny 7-Zip dostaje je na standardowe wejście. p7zip 16.02 pyta
/// przez terminal, więc jemu zostaje argument. Atrapa w PATH zapisuje argumenty i uruchamia prawdziwego 7-Zipa.
/// </summary>
[Collection("SyncState")]
public sealed class AuditSevenZipPasswordTests : SyncTestBase
{
    static readonly string? Real = (OperatingSystem.IsWindows()
        ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe")]
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').SelectMany(d => new[] { "7zz", "7z" }.Select(n => Path.Combine(d, n)))).FirstOrDefault(File.Exists);

    /// <summary>Atrapa jest skryptem powłoki, więc na Windows sprawdza się samo działanie, bez podglądu argumentów.</summary>
    static readonly bool CanFake = Real != null && !OperatingSystem.IsWindows();

    /// <summary>Uruchamia <paramref name="test"/> z atrapą „7zz” pierwszą w PATH; zwraca zapisane wiersze argumentów.</summary>
    string[] WithFake(string? banner, Action<string> test)
    {
        if (!CanFake)
        {
            test(Real!);
            return ["(bez podglądu)"];
        }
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

    const string SecretText = "Tajne zażółć \"$x\" ";
    static readonly string Secret = Typed(SecretText);

    /// <summary>7-Zip na Windows gubi cudzysłów z argumentu, a testy podają mu tak hasło obok programu. Program podaje je inną drogą.</summary>
    static string Typed(string password) => OperatingSystem.IsWindows() ? password.Replace("\"", "") : password;

    string Encrypted(string name, bool hideNames, string? password = null)
    {
        password ??= Secret;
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
        if (!CanFake) return;
        var archive = Encrypted("b.7z", hideNames: true);
        var args = WithFake("7-Zip [64] 16.02 : Copyright (c) 1999-2016 Igor Pavlov : 2016-05-21", _ =>
            Assert.Single(SevenZip.List(archive, Secret).Entries));
        Assert.Contains(args, line => line.Contains("-p" + Secret));
    }

    /// <summary>
    /// „Spakuj” z hasłem: kilka folderów naraz, dwa pliki o tej samej nazwie i hasło, którego nie widać w argumentach.
    /// Pod Wine wypakowanie zip pada, bo Wine nie liczy klucza z hasła (BCryptKeyDerivation). 7-Zip otwiera tam to archiwum.
    /// </summary>
    [Theory]
    [InlineData(Archives.PackFormat.SevenZip, SecretText, PackLevel.Fast)]
    [InlineData(Archives.PackFormat.SevenZip, "x", PackLevel.Small)]
    [InlineData(Archives.PackFormat.Zip, "Tajne \"$x\" ~", PackLevel.Normal)]
    public async Task Packing_with_a_password(Archives.PackFormat format, string password, PackLevel level)
    {
        if (Real == null) return;
        password = Typed(password);
        string a = Dir("a"), b = Dir("b");
        File.WriteAllText(Path.Combine(a, "umowa.txt"), "pierwsza");
        File.WriteAllText(Path.Combine(b, "umowa.txt"), "druga");
        Directory.CreateDirectory(Path.Combine(b, "zażółć"));
        File.WriteAllText(Path.Combine(b, "zażółć", "gęślą.txt"), "trzecia");
        var archive = Path.Combine(Root, "sejf" + Archives.Extension(format));
        IReadOnlyList<string> warnings = [];
        var args = WithFake(null, _ => warnings = Archives.PackAsync([Path.Combine(a, "umowa.txt"), Path.Combine(b, "umowa.txt"), Path.Combine(b, "zażółć")],
            archive, format, null, default, level: level, password: password).GetAwaiter().GetResult());
        Assert.Empty(warnings);
        Assert.NotEmpty(args);
        Assert.DoesNotContain(args, line => line.Contains(password.Trim()) && password.Length > 1 || line.Contains("-p" + password));

        var bytes = await File.ReadAllBytesAsync(archive);
        bool names = System.Text.Encoding.UTF8.GetString(bytes).Contains("umowa.txt") || System.Text.Encoding.Unicode.GetString(bytes).Contains("umowa.txt");
        Assert.Equal(format == Archives.PackFormat.Zip, names); // 7z ukrywa też nazwy

        // Hasło w argumencie: tak jak wpisałby je ktoś w innym programie.
        var (code, listing) = Direct("l", "-slt", "-p" + password, archive);
        Assert.Equal(0, code);
        Assert.Contains(format == Archives.PackFormat.Zip ? "AES-256" : "7zAES", listing);
        Assert.Equal(0, Direct("t", "-p" + password, archive).Code);
        Assert.NotEqual(0, Direct("t", "-pzłe", archive).Code);

        Archives.SetPassword(archive, password);
        var target = Dir("wynik");
        await Archives.ExtractAsync([Archives.Combine(archive, "")], target, null, default);
        Assert.Equal(["druga", "pierwsza", "trzecia"], Directory.EnumerateFiles(target, "*.txt", SearchOption.AllDirectories).Select(File.ReadAllText).Order());
    }

    static (int Code, string Out) Direct(params string[] args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Real!, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text);
    }

    /// <summary>p7zip pokazałby hasło na liście procesów, więc program nie szyfruje i mówi dlaczego.</summary>
    [Fact]
    public void Old_7_zip_does_not_encrypt()
    {
        if (!CanFake) return;
        File.WriteAllText(Path.Combine(Root, "a.txt"), "treść");
        var archive = Path.Combine(Root, "p.7z");
        var args = WithFake("7-Zip [64] 16.02 : Copyright (c) 1999-2016 Igor Pavlov : 2016-05-21", _ =>
        {
            Assert.Equal(PackPassword.TooOldText, PackPassword.Unavailable(Archives.PackFormat.SevenZip));
            var refused = Assert.Throws<IOException>(() => Archives.PackAsync([Path.Combine(Root, "a.txt")], archive, Archives.PackFormat.SevenZip, null, default, password: Secret).GetAwaiter().GetResult());
            Assert.Equal(PackPassword.TooOldText, refused.Message);
            Archives.PackAsync([Path.Combine(Root, "a.txt")], archive, Archives.PackFormat.SevenZip, null, default).GetAwaiter().GetResult(); // bez hasła działa
        });
        Assert.True(File.Exists(archive));
        Assert.DoesNotContain(args, line => line.Contains("Tajne"));
    }

    [Theory]
    [InlineData(Archives.PackFormat.SevenZip, "", "", true)]
    [InlineData(Archives.PackFormat.SevenZip, "", "x", false)]
    [InlineData(Archives.PackFormat.SevenZip, "zażółć", "zażółć", true)]
    [InlineData(Archives.PackFormat.SevenZip, "a", "", false)]
    [InlineData(Archives.PackFormat.SevenZip, "a", "A", false)]
    [InlineData(Archives.PackFormat.SevenZip, "a\nb", "a\nb", false)]
    [InlineData(Archives.PackFormat.Zip, "zażółć", "zażółć", false)] // 7-Zip odrzuca takie hasło w zip
    [InlineData(Archives.PackFormat.Zip, "ab c~", "ab c~", true)]
    public void Password_is_checked_before_packing(Archives.PackFormat format, string password, string repeated, bool fine) =>
        Assert.Equal(fine, PackPassword.Problem(format, password, repeated) == null);

    [Fact]
    public void Password_for_zip_has_a_limit()
    {
        Assert.Null(PackPassword.Problem(Archives.PackFormat.Zip, new string('a', 99), new string('a', 99)));
        Assert.NotNull(PackPassword.Problem(Archives.PackFormat.Zip, new string('a', 100), new string('a', 100)));
        if (Real == null) return;
        File.WriteAllText(Path.Combine(Root, "a.txt"), "treść");
        Assert.Equal(0, Direct("a", "-tzip", "-mem=AES256", "-p" + new string('a', 99), Path.Combine(Root, "l.zip"), Path.Combine(Root, "a.txt")).Code);
        Assert.NotEqual(0, Direct("a", "-tzip", "-mem=AES256", "-p" + new string('a', 100), Path.Combine(Root, "za.zip"), Path.Combine(Root, "a.txt")).Code);
    }
}
