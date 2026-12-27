using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja uruchamiania programów (numery P… z raportu audytu).</summary>
public sealed class AuditProcessTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-audit-proc-" + Guid.NewGuid().ToString("N")[..8]);

    public AuditProcessTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    static (int Code, string Out, string Err) Run(IReadOnlyList<string> argv, string? dir = null)
    {
        var psi = new ProcessStartInfo(argv[0]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in argv.Skip(1)) psi.ArgumentList.Add(a);
        if (dir != null) psi.WorkingDirectory = dir;
        using var p = Process.Start(psi)!;
        var e = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o, e.Result);
    }

    static bool UserSystemd =>
        OperatingSystem.IsLinux() && File.Exists("/usr/bin/systemd-run") &&
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r && File.Exists(Path.Combine(r, "systemd", "private"));

    // ---------------------------------------------------------- P1: systemd-run i „$”

    [Theory]
    [InlineData("systemd 262 (262.2-1-arch)\n+PAM +AUDIT\n", 262)]
    [InlineData("systemd 249 (249.11-0ubuntu3.12)\n", 249)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void P1_ParsesSystemdVersion(string? output, int version) => Assert.Equal(version, ScriptLaunch.ParseSystemdVersion(output));

    [Fact]
    public void Preview_shows_one_line_and_says_what_was_cut()
    {
        Assert.Equal("/bin/chmod 600 \"/etc/a b\"", CustomCommand.Preview("/bin/chmod", " 600 \"/etc/a b\" "));
        Assert.Equal("prog", CustomCommand.Preview("prog", ""));
        Assert.DoesNotContain('\n', CustomCommand.Preview("sh", "-c 'echo\nrm -rf /'")); // drugi wiersz nie udaje osobnego zdania
        var cut = CustomCommand.Preview("p", new string('x', 1000), max: 100);
        Assert.StartsWith("p xxx", cut);
        Assert.Contains("902", cut);
    }

    [Fact]
    public void P1_DetachedInScope_PassesDollarSignsUnchanged()
    {
        if (!UserSystemd) return;
        var log = Path.Combine(_dir, "out.log");
        var program = Path.Combine(_dir, "skrypt ${HOME}.sh");
        File.WriteAllText(program, "#!/bin/sh\nfor a in \"$@\"; do printf '[%s]\\n' \"$a\"; done\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var version = ScriptLaunch.ParseSystemdVersion(Run(["systemd-run", "--version"]).Out);
        var argv = ScriptLaunch.Detached([program, "a${HOME}b", "$HOME", "$$", "50%", "x;y"], ScriptLaunch.UnitName("audit", Guid.NewGuid().ToString("N")[..8]), log, version);
        var (code, _, err) = Run(argv, _dir);

        Assert.True(code == 0, err);
        Assert.Equal("[a${HOME}b]\n[$HOME]\n[$$]\n[50%]\n[x;y]\n", File.ReadAllText(log));
    }

    // ---------------------------------------------------------- P2: własne akcje menu (Linux)

    static CustomAction Action(string program, string args, bool terminal = true) =>
        new() { Name = "t", Program = program, Arguments = args, HideWindow = !terminal };

    /// <summary>Uruchamia akcję jak Ops.RunCustom (terminal = skrypt bash z pauzą, stdin pusty) w folderze testu.</summary>
    string RunAction(CustomAction a, params string[] names)
    {
        var batch = names.Select(n => Path.Combine(_dir, n)).ToList();
        foreach (var f in batch) File.WriteAllText(f, "x");
        var argv = CustomCommand.Build(a, batch, _dir, !a.HideWindow, "");
        var (_, o, e) = Run(argv, _dir);
        return o + e;
    }

    public static TheoryData<string, string> Templates => new()
    {
        { "printf", "'%s\\n' \"{path}\"" },
        { "printf", "'%s\\n' {path}" },
        { "printf", "'%s\\n' '{path}'" },
        { "printf", "'%s\\n' {paths}" },
        { "printf", "'%s\\n' \"{dir}/{name}\"" },
        { "printf", "'%s\\n' \"$(echo '{path}')\"" },
        { "bash", "-c \"printf '%s\\n' '{path}'\"" },
        { "sh", "-c 'printf \"%s\\n\" \"{path}\"'" },
    };

    [Theory]
    [MemberData(nameof(Templates))]
    public void P2_HostileFileName_IsDataNotCommand(string program, string args)
    {
        if (!OperatingSystem.IsLinux()) return;
        string[] names = ["a$(touch PWNED).txt", "b`touch PWNED`.txt", "c\"; touch PWNED; \".txt", "d'; touch PWNED; '.txt", "e z spacją & ; $HOME.txt"];
        foreach (var terminal in new[] { true, false })
            foreach (var name in names)
            {
                var output = RunAction(Action(program, args, terminal), name);
                Assert.False(File.Exists(Path.Combine(_dir, "PWNED")), $"{name} wykonało polecenie (terminal={terminal}): {output}");
                // Bez terminala $(…) w szablonie to zwykły tekst - nazwa ma dojść w całości tam, gdzie nie ma powłoki.
                if (terminal || program != "printf" || !args.Contains("$(")) Assert.Contains(Path.Combine(_dir, name) + "\n", output);
            }
    }

    [Fact]
    public void P2_ManyFiles_EachIsOneArgument()
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var terminal in new[] { true, false })
        {
            var output = RunAction(Action("printf", "'[%s]\\n' {paths}", terminal), "a b", "c\"d", "e'f");
            Assert.Contains($"[{_dir}/a b]\n[{_dir}/c\"d]\n[{_dir}/e'f]\n", output);
            var inShell = RunAction(Action("bash", "-c \"printf '[%s]\\n' {paths}\"", terminal), "a b", "c\"d", "e'f");
            Assert.Contains($"[{_dir}/a b]\n[{_dir}/c\"d]\n[{_dir}/e'f]\n", inShell);
        }
    }

    [Fact]
    public void P2_TerminalMode_KeepsShellSyntaxFromTemplate()
    {
        if (!OperatingSystem.IsLinux()) return;
        var output = RunAction(Action("printf", "'%s\\n' {name} {nameNoExt} {ext} | tr a-z A-Z"), "plik.txt");
        Assert.Contains("PLIK.TXT\nPLIK\n.TXT\n", output);
    }

    [Fact]
    public void P2_RunAsAdmin_ProgramIsOneArgument()
    {
        var a = new CustomAction { Program = "/opt/a \"b/prog", Arguments = "\"{path}\"", RunAsAdmin = true, HideWindow = true };
        Assert.Equal(["pkexec", "/opt/a \"b/prog", "/tmp/x y"], CustomCommand.Build(a, ["/tmp/x y"], "/tmp", terminal: false, ""));
    }

    // ---------------------------------------------------------- P20: własne akcje (Windows)

    /// <summary>.NET na Linuksie dzieli linię argumentów tak jak program na Windows.</summary>
    [Theory]
    [InlineData("\"{dir}\" x", "C:\\", "C:\\|x")]
    [InlineData("\"{path}\" x", "D:\\", "D:\\|x")]
    [InlineData("{path} x", "C:\\a b\\c&d.txt", "C:\\a b\\c&d.txt|x")]
    [InlineData("{dir} x", "C:\\a b\\", "C:\\a b\\|x")]
    [InlineData("-o{dir} {name}", "C:\\My Files\\", "-oC:\\My Files\\|My Files")]
    [InlineData("{paths} x", "E:\\", "E:\\|x")]
    public void P20_WindowsArguments_KeepValuesWhole(string template, string value, string expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var line = CustomCommand.WindowsArguments("x.exe", template, [value], value, value);
        var psi = new ProcessStartInfo("printf", "\"%s|\" " + line) { RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        Assert.Equal(expected + "|", p.StandardOutput.ReadToEnd());
    }

    [Fact]
    public void P20_WindowsArguments_PlainValuesUnchanged() =>
        Assert.Equal(@"/select,C:\a\b.txt .txt", CustomCommand.WindowsArguments("explorer.exe", "/select,{path} {ext}", [@"C:\a\b.txt"], @"C:\a", @"C:\a"));

    // ---------------------------------------------------------- P15: ścieżka przekazana do działającego okna

    [Theory]
    [InlineData("/home/a/dwie\nlinie")]
    [InlineData("/home/a/spacja na końcu ")]
    [InlineData("")]
    public async Task P15_MessageToRunningWindow_ArrivesUnchanged(string message)
    {
        var id = "e3k-t-" + Guid.NewGuid().ToString("N")[..8];
        var received = new TaskCompletionSource<string>();
        SingleInstance.StartServer(id, m => received.TrySetResult(m));
        bool sent = false;
        for (int i = 0; i < 20 && !sent; i++) sent = SingleInstance.SendTo(id, message);
        Assert.True(sent);
        Assert.Equal(message, await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void P15_ArgumentPath_KeepsOddNames_AndIsAbsolute()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.Equal("/tmp/zdjęcia ", SingleInstance.ExtractPath(["/tmp/zdjęcia "]));
        Assert.Equal("/tmp/\"cytat\"", SingleInstance.ExtractPath(["/tmp/\"cytat\""]));
        // Druga instancja ma inny folder roboczy niż działające okno, więc „.” musi iść jako pełna ścieżka.
        Assert.Equal(Environment.CurrentDirectory, SingleInstance.ExtractPath(["--background", "."]));
        Assert.Equal(Path.Combine(Environment.CurrentDirectory, "pod"), SingleInstance.ExtractPath(["pod"]));
        Assert.Equal("/tmp/a b", SingleInstance.ExtractPath(["file:///tmp/a%20b"]));
        Assert.Equal("sftp://host/x", SingleInstance.ExtractPath(["sftp://host/x"]));
    }

    // ---------------------------------------------------------- P16: crontab użytkownika nie ginie po błędzie odczytu

    [Theory]
    [InlineData(1, "", "no crontab for jan\n", 0)]
    [InlineData(1, "", "crontab: can't open 'jan': No such file or directory\n", 0)]
    [InlineData(0, "MAILTO=a\n\n# mój\n0 1 * * * x\n", "", 4)]
    [InlineData(0, "", "", 0)]
    public void P16_Crontab_ReadsLinesAsTheyAre(int code, string output, string error, int lines)
    {
        var read = CronTable.Lines(new CapturedProcess(code, output, error, Complete: true));
        Assert.Equal(lines, read.Count);
        if (lines > 0) Assert.Equal(output, string.Join('\n', read) + "\n");
    }

    [Theory]
    [InlineData(1, "You (jan) are not allowed to use this program (crontab)\n")]
    [InlineData(1, "crontab: error while loading shared libraries\n")]
    [InlineData(139, "")]
    [InlineData(127, "crontab: error while loading shared libraries: libx.so: cannot open shared object file: No such file or directory\n")]
    public void P16_Crontab_ReadFailureIsNotAnEmptyTable(int code, string error) =>
        Assert.Throws<InvalidOperationException>(() => CronTable.Lines(new CapturedProcess(code, "", error, Complete: true)));

    // ---------------------------------------------------------- P17: ścieżka programu w plikach startowych

    static readonly string[] OddPrograms =
    [
        "/opt/explorer3000/explorer3000",
        "/home/a/Moje programy/explorer3000",
        "/home/a/100% i $HOME `x` \"q\" \\b/explorer3000",
        "/home/a/(kopia);&|<>'/explorer3000",
    ];

    [Fact]
    public void P17_DesktopExec_GivesBackTheSameProgram()
    {
        foreach (var program in OddPrograms)
        {
            var app = DesktopApps.Parse(["[Desktop Entry]", "Exec=" + ExecQuoting.DesktopExec(program) + " --x"], "t")!;
            var argv = DesktopApps.BuildArgv(app.Exec, "plik");
            Assert.Equal([program, "--x", "plik"], argv);
        }
    }

    [Fact]
    public void P17_ShellCommand_GivesBackTheSameProgram()
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var program in OddPrograms)
        {
            var (code, output, _) = Run(["/bin/sh", "-c", "printf %s " + ExecQuoting.Shell(program)], _dir);
            Assert.Equal((0, program), (code, output));
            // cron: „%” bez „\” kończy polecenie; cron zdejmuje „\” przed oddaniem wiersza powłoce.
            var cron = ExecQuoting.Cron(program);
            Assert.DoesNotContain("%", cron.Replace("\\%", ""));
            (code, output, _) = Run(["/bin/sh", "-c", "printf %s " + cron.Replace("\\%", "%")], _dir);
            Assert.Equal((0, program), (code, output));
        }
        Assert.Throws<InvalidOperationException>(() => ExecQuoting.Cron("/a\nb"));
        Assert.Equal("zadanie  Exec=zle", ExecQuoting.OneLine("zadanie\r\nExec=zle"));
    }

    // ---------------------------------------------------------- P18: polecenie z wyjściem nie może zawiesić programu

    [Fact]
    public async Task P18_Capture_DoesNotDeadlockOnStderr_AndKillsHangingProgram()
    {
        if (!OperatingSystem.IsLinux()) return;
        var noisy = await Task.Run(() => ProcessCapture.Run("/bin/sh", ["-c", "head -c 300000 /dev/zero >&2; echo ok"], TimeSpan.FromSeconds(10)))
            .WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("ok\n", noisy!.Output);
        Assert.True(noisy.Succeeded);
        Assert.Equal(300000, noisy.Error.Length);

        var watch = Stopwatch.StartNew();
        Assert.Null(ProcessCapture.Run("/bin/sh", ["-c", "sleep 30"], TimeSpan.FromMilliseconds(300)));
        // Skończony program, którego „demon” trzyma wyjście: wynik bez czekania na demona, oznaczony jako niepełny.
        var daemon = ProcessCapture.Run("/bin/sh", ["-c", "echo start; sleep 8 &"], TimeSpan.FromSeconds(5));
        Assert.Equal("start\n", daemon!.Output);
        Assert.Equal(0, daemon.ExitCode);
        Assert.False(daemon.Complete);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), watch.Elapsed.ToString());
        Assert.Null(ProcessCapture.Run("/nie/ma/programu", [], TimeSpan.FromSeconds(1)));
    }

    // ---------------------------------------------------------- P19: 7-Zip bierze nazwy dosłownie

    [Fact]
    public void P19_SevenZip_NamesAreNotWildcards()
    {
        if (!SevenZip.Available || !OperatingSystem.IsLinux()) return; // „*” i „?” w nazwie tylko na Linuksie
        var src = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName;
        foreach (var name in new[] { "rap?rt.txt", "raport.txt", "a*.txt", "abc.txt", "@lista.txt", "-x.txt" })
            File.WriteAllText(Path.Combine(src, name), name);
        Directory.CreateDirectory(Path.Combine(src, "kat*"));
        File.WriteAllText(Path.Combine(src, "kat*", "w środku.txt"), "w");
        Directory.CreateDirectory(Path.Combine(src, "katalog"));
        File.WriteAllText(Path.Combine(src, "katalog", "inny.txt"), "i");
        List<string> Names(string archive) => SevenZip.List(archive, null).Entries.Select(e => e.Key.Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

        var chosen = Path.Combine(_dir, "wybrane.7z");
        void Pack(string archive, params string[] sources) => SevenZip.Pack(
            sources.Select(f => new Archives.PackSource(f, Path.GetFileName(f), Directory.Exists(f))).ToList(), [], archive, [], default);
        Pack(chosen, new[] { "rap?rt.txt", "a*.txt", "@lista.txt", "-x.txt", "kat*" }.Select(n => Path.Combine(src, n)).ToArray());
        Assert.Equal(new[] { "-x.txt", "@lista.txt", "a*.txt", "kat*", "kat*/w środku.txt", "rap?rt.txt" }.Order(StringComparer.Ordinal), Names(chosen));

        var all = Path.Combine(_dir, "wszystko.7z");
        Pack(all, src);
        var target = Directory.CreateDirectory(Path.Combine(_dir, "cel")).FullName;
        SevenZip.Extract(all, null, ["src/a*.txt", "src/kat*", "src/@lista.txt"], target, key => Path.Combine(target, key), default);
        var got = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(target, f)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "src/@lista.txt", "src/a*.txt", "src/kat*/w środku.txt" }.Order(StringComparer.Ordinal), got);
    }

    // ---------------------------------------------------------- P23: program nie z folderu, w którym nas uruchomiono

    [Fact]
    public void P23_ArgumentsStayValid_AfterLeavingStartDirectory()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "pod folder"));
        File.WriteAllText(Path.Combine(_dir, "plik"), "x");
        File.WriteAllText(Path.Combine(_dir, "123"), ""); // wartość opcji to nie ścieżka, choćby był taki plik
        string[] args = ["--po-restarcie", "123", "pod folder", "plik", ".", "nie-ma", "file:///tmp", ""];
        Assert.Equal(
            ["--po-restarcie", "123", Path.Combine(_dir, "pod folder"), Path.Combine(_dir, "plik"), Path.TrimEndingDirectorySeparator(_dir), "nie-ma", "file:///tmp", ""],
            SingleInstance.AbsoluteArguments(args, _dir).Select(Path.TrimEndingDirectorySeparator).ToArray());
    }

    // ---------------------------------------------------------- P24: Windows - program nie z przeglądanego folderu

    [Fact]
    public void P24_BareProgramName_ComesFromPath()
    {
        // PATH w zapisie Windows; na Linuksie katalog główny jako „/:” udaje literę dysku.
        var path = OperatingSystem.IsWindows() ? @"C:\Windows\System32;." : "/:/Windows;.";
        var system = OperatingSystem.IsWindows() ? @"C:\Windows\System32\powershell.exe" : @"/:/Windows\powershell.exe";
        Assert.Equal(system, CustomCommand.WindowsProgram("powershell.exe", path, p => p == system || p == "powershell.exe"));
        Assert.Equal("build.bat", CustomCommand.WindowsProgram("build.bat", path, _ => false));
        Assert.Equal(@"D:\x\a.exe", CustomCommand.WindowsProgram(@"D:\x\a.exe", path, _ => true));
    }

    // ---------------------------------------------------------- P25: polecenie do wklejenia w terminalu

    [Fact]
    public void P25_TimerStartCommand_SurvivesShell()
    {
        var timer = new SystemTimer { Service = @"kopia@mnt-moje\x2ddane.service", User = true };
        var command = SystemTimers.StartCommand(timer);
        Assert.StartsWith("systemctl --user start ", command);
        if (!OperatingSystem.IsWindows())
        {
            // Wklejone w terminalu: prawdziwa powłoka musi odczytać dokładnie tę nazwę.
            var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
            foreach (var a in new[] { "-c", "printf %s " + command["systemctl --user start ".Length..] }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            Assert.Equal(timer.Service, p.StandardOutput.ReadToEnd());
        }
        Assert.Equal("sudo systemctl start fstrim.service", SystemTimers.StartCommand(new SystemTimer { Service = "fstrim.service" }));
    }

    // ---------------------------------------------------------- P2: przypadki z rewizji panelu (fix/panel)

    static readonly string[] NastyNames =
    [
        "zwykły plik.txt", "$(touch PWNED).jpg", "`touch PWNED`.jpg", "a\"; touch PWNED; \".txt", "a'; touch PWNED; '.txt",
        "a\\", "x$HOME;y&z|w>v.txt", "{name} {dir}.txt", "nowa\nlinia; touch PWNED", "--help",
    ];

    // Podstawowe przypadki („{path}” w różnym cytowaniu, „bash -c”, potoki, „{paths}”) są w AuditPaneTests.
    [Theory]
    [InlineData("printf", "'%s|' $'a\\'{path}'", "a'")]
    [InlineData("printf", "'%s|' \\{path}", "")] // ukośnik przed {path} w zwykłym tekście powłoka i tak by zjadła
    [InlineData("printf", "'%s|' \"\\{path}\"", "\\")] // w cudzysłowie zostaje ukośnikiem
    [InlineData("printf", "'%s|' '\\{path}'", "\\")]
    [InlineData("bash", "-c 'printf \"%s|\" \\{path}'", "")]
    [InlineData("env", "bash -c \"printf '%s|' '{path}'\"", "")] // powłoka za programem pośrednim
    [InlineData("timeout", "10 sh -c 'printf \"%s|\" {path}'", "")]
    public void P2_PanelCases_NameStaysData(string program, string args, string before)
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var terminal in new[] { true, false })
        {
            // Bez terminala i bez powłoki szablon to zwykłe słowa („$(…)” nie jest niczym uruchamiane).
            if (!terminal && program == "printf") continue;
            foreach (var name in NastyNames)
            {
                var output = RunAction(Action(program, args, terminal), name);
                Assert.False(File.Exists(Path.Combine(_dir, "PWNED")), $"{name} wykonało polecenie (terminal={terminal}): {output}");
                Assert.Contains(before + Path.Combine(_dir, name) + "|", output);
            }
        }
    }

    // ---------------------------------------------------------- P28: akcje z PowerShell (Windows)

    static string Windows(string program, string template, params string[] paths) =>
        CustomCommand.WindowsArguments(program, template, paths, @"C:\", paths[0], v => v is "PATH" or "TEMP");

    /// <summary>To, co po „-Command” zobaczy PowerShell: argumenty podzielone jak na Windows i złączone spacją.</summary>
    static string SeenByPowerShell(string line)
    {
        var psi = new ProcessStartInfo("printf", "\"%s\\n\" " + line) { RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        return string.Join(" ", p.StandardOutput.ReadToEnd().TrimEnd('\n').Split('\n'));
    }

    [Theory]
    [InlineData("-Command Set-Location -LiteralPath '{dir}'", @"C:\a'; calc; '", @"-Command Set-Location -LiteralPath 'C:\a''; calc; '''")]
    [InlineData("-Command Set-Location -LiteralPath '{dir}'", @"C:\a‘’‚‛b", @"-Command Set-Location -LiteralPath 'C:\a‘‘’’‚‚‛‛b'")]
    [InlineData("-Command Set-Location -LiteralPath '{dir}'", @"C:\Moje  Pliki", @"-Command Set-Location -LiteralPath 'C:\Moje  Pliki'")]
    [InlineData("-Command Set-Location {dir}", @"C:\x;calc", @"-Command Set-Location C:\x`;calc")]
    [InlineData("-Command Get-Item {path}", @"C:\$(calc) a&b", @"-Command Get-Item C:\`$`(calc`)` a`&b")]
    [InlineData("-Command Copy-Item {path} {path}.bak", @"C:\a b", @"-Command Copy-Item C:\a` b C:\a` b.bak")]
    [InlineData("-Command Get-Item {path}", @"C:\zwykly.txt", @"-Command Get-Item C:\zwykly.txt")]
    [InlineData("-Command \"Get-Item '{path}'\"", @"C:\a'b", @"-Command Get-Item 'C:\a''b'")]
    [InlineData("-Command Write-Host \\\"{path}\\\"", @"C:\$(calc)", "-Command Write-Host \"C:\\`$(calc)\"")]
    [InlineData("-Command Write-Host \\\"$(Get-Item {path})\\\"", @"C:\x;calc", "-Command Write-Host \"$(Get-Item 'C:\\x;calc')\"")]
    [InlineData("-c Remove-Item {paths}", @"C:\a;b", @"-c Remove-Item C:\a`;b")]
    [InlineData("-Command Write-Host \\\"$(Get-Item {path})\\\"", @"C:\„a”", "-Command Write-Host \"$(Get-Item 'C:\\„„a””')\"")]
    [InlineData("-Command Write-Host \\\"$(Get-Item '{path}')\\\"", @"C:\a'“", "-Command Write-Host \"$(Get-Item 'C:\\a''““')\"")]
    [InlineData("-Command Write-Host \\\"$(Get-Item \\\"{path}\\\")\\\"", @"C:\a„$x", "-Command Write-Host \"$(Get-Item \"C:\\a$([char]0x201E)`$x\")\"")]
    public void P28_PowerShellCommand_NameStaysData(string template, string value, string expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        foreach (var program in new[] { "powershell.exe", @"C:\Program Files\PowerShell\7\pwsh.exe" })
            Assert.Equal(expected, SeenByPowerShell(Windows(program, template, value)));
    }

    [Theory]
    [InlineData("powershell.exe", "-NoExit -File \"C:\\s\\skrypt.ps1\" \"{path}\"")]
    [InlineData("powershell.exe", "-f \"{path}\"")]
    [InlineData("pwsh", "\"{path}\"")] // PowerShell 7 bez parametru = -File
    public void P28_PowerShellFile_ArgumentsAreLiteral(string program, string template)
    {
        const string path = @"C:\a'b $x;y.ps1";
        Assert.Equal(template.Replace("{path}", path), Windows(program, template, path));
    }

    /// <summary>To samo na prawdziwym PowerShell (kontener, tylko przy EXPLORER3000_CONTAINER_TESTS=1).</summary>
    [Theory]
    [InlineData("-Command Write-Output '{name}'", "")]
    [InlineData("-Command Write-Output {name}", "")]
    [InlineData("-Command Write-Output \\\"{name}\\\"", "")]
    [InlineData("-Command \"Write-Output '{name}'\"", "")]
    [InlineData("-Command \"& { Write-Output {name} }\"", "")]
    [InlineData("-Command Write-Output \\\"$(Write-Output {name})\\\"", "")]
    [InlineData("-Command Write-Output {name}.bak", ".bak")]
    public void P28_RealPowerShell_PrintsNameAndRunsNothing(string template, string suffix)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("EXPLORER3000_CONTAINER_TESTS") != "1" || !File.Exists("/usr/bin/podman")) return;
        string[] names =
        [
            "a'; echo ZLE; '", "a;echo ZLE", "$(echo ZLE).txt", "a`b$HOME", "a‘b’ „c” “d”", "x & echo ZLE | y > z", "dwie  spacje", "(echo ZLE)",
            "{echo ZLE}", "@splat", "#hash", "a,b", "-Verbose", "%TEMP% [1]", "“;echo ZLE;“", "”$(echo ZLE)“", "a““b",
        ];
        // Jeden kontener na szablon: każda nazwa jako osobne pwsh z argumentami podzielonymi jak na Windows.
        var script = new System.Text.StringBuilder();
        foreach (var name in names)
        {
            var line = CustomCommand.WindowsArguments("pwsh", template, [@"C:\" + name], @"C:\", @"C:\");
            var psi = new ProcessStartInfo("printf", "\"%s\\0\" " + line) { RedirectStandardOutput = true };
            using var split = Process.Start(psi)!;
            var argv = split.StandardOutput.ReadToEnd().Split('\0', StringSplitOptions.RemoveEmptyEntries);
            script.Append("pwsh -NoProfile -NonInteractive ").AppendJoin(' ', argv.Select(SshCommand.ShellQuote)).Append("; echo '<koniec>'\n");
        }
        var (_, output, error) = Run(["podman", "run", "--rm", "--network", "none", "--name", "e3k-proc-ps-" + Guid.NewGuid().ToString("N")[..8],
            "mcr.microsoft.com/powershell:latest", "bash", "-c", script.ToString()]);
        Assert.Equal(string.Concat(names.Select(n => n + suffix + "\n<koniec>\n")), output);
        Assert.Equal("", error.Trim());
    }

    // ---------------------------------------------------------- P29: Windows Terminal dzieli polecenia na „;”

    [Fact]
    public void P29_WindowsTerminal_SemicolonInFolderIsNotACommand()
    {
        Assert.Equal("-d \"C:\\a\\;calc\"", Windows("wt.exe", "-d \"{dir}\"", @"C:\a;calc"));
        Assert.Equal("-d \"C:\\a\\;calc\"", Windows(@"C:\Users\a\AppData\Local\Microsoft\WindowsApps\wt.exe", "-d {dir}", @"C:\a;calc"));
    }

    // ---------------------------------------------------------- P30: cmd rozwija „%ZMIENNE%” także w nazwie pliku

    [Theory]
    [InlineData("cmd.exe", "/k sigcheck -h \"{path}\"", @"C:\d\%CMDCMDLINE%&calc&.exe")]
    [InlineData("cmd", "/c type {path}", @"C:\d\a%TEMP%.txt")]
    [InlineData(@"C:\VS Code\bin\code.cmd", "\"{path}\"", @"C:\d\a%PATH%.txt")]
    [InlineData("cmd.exe", "/k dir {paths}", @"C:\d\%cd%")]
    public void P30_Cmd_RefusesNameWithVariable(string program, string template, string value) =>
        Assert.Throws<FormatException>(() => Windows(program, template, value));

    [Fact]
    public void P30_Cmd_OrdinaryPercentAndOtherProgramsWork()
    {
        Assert.Equal("/c type \"C:\\100% gotowe%20x%20.txt\"", Windows("cmd.exe", "/c type {path}", @"C:\100% gotowe%20x%20.txt"));
        Assert.Equal("\"C:\\a%PATH%.txt\"", Windows("notepad.exe", "\"{path}\"", @"C:\a%PATH%.txt"));
    }

    /// <summary>cmd usuwa pierwszy cudzysłów po /c i ostatni w linii, więc nazwa z „&amp;” potrzebuje własnych.</summary>
    [Theory]
    [InlineData("/c \"{path}\"", "/c \"\"C:\\a&b\\x.bat\"\"")]
    [InlineData("/d /c \"type {path}\"", "/d /c \"type \"C:\\a&b\\x.bat\"\"")]
    [InlineData("/c \"\"{path}\" x\"", "/c \"\"C:\\a&b\\x.bat\" x\"")]
    [InlineData("/k dir \"{paths}\"", "/k dir \"C:\\a&b\\x.bat\" \"C:\\a&b\\x.bat\"")]
    public void P30_Cmd_QuotesThatCmdStripsDoNotCount(string template, string expected) =>
        Assert.Equal(expected, Windows("cmd.exe", template, template.Contains("paths") ? [@"C:\a&b\x.bat", @"C:\a&b\x.bat"] : [@"C:\a&b\x.bat"]));
}
