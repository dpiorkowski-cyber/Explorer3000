using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class ScriptLaunchTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    [InlineData("a b  c", new[] { "a", "b", "c" })]
    [InlineData("--port 8080 -v", new[] { "--port", "8080", "-v" })]
    [InlineData("'z spacją' b", new[] { "z spacją", "b" })]
    [InlineData("\"z spacją\" b", new[] { "z spacją", "b" })]
    [InlineData("--name=\"Jan Kowalski\"", new[] { "--name=Jan Kowalski" })]
    [InlineData("a\\ b", new[] { "a b" })]
    [InlineData("'it'\\''s'", new[] { "it's" })]
    [InlineData("\"say \\\"hi\\\"\"", new[] { "say \"hi\"" })]
    [InlineData("'' x", new[] { "", "x" })]
    [InlineData("$HOME;rm *", new[] { "$HOME;rm", "*" })]
    [InlineData("\"$HOME\" '$(id)'", new[] { "$HOME", "$(id)" })]
    [InlineData("a\tb\nc", new[] { "a", "b", "c" })]
    public void Splits_like_shell_without_interpreting(string text, string[] expected)
    {
        Assert.True(ScriptLaunch.TrySplitArgs(text, out var args, out var error));
        Assert.Null(error);
        Assert.Equal(expected, args);
    }

    [Theory]
    [InlineData("'otwarty")]
    [InlineData("\"otwarty")]
    [InlineData("a \"b\\\"")]
    public void Unclosed_quote_is_an_error(string text)
    {
        Assert.False(ScriptLaunch.TrySplitArgs(text, out _, out var error));
        Assert.NotNull(error);
        Assert.Throws<FormatException>(() => ScriptLaunch.SplitArgs(text));
    }

    [Fact]
    public void Windows_mode_keeps_backslashes()
    {
        Assert.Equal(new[] { @"C:\Temp\a b", @"D:\x" }, ScriptLaunch.SplitArgs(@"""C:\Temp\a b"" D:\x", backslashEscapes: false));
    }

    [Fact]
    public void Terminal_order_prefers_setting_then_konsole_on_kde()
    {
        var kde = ScriptLaunch.TerminalOrder("KDE", null);
        Assert.Equal("konsole", kde[0]);
        Assert.Single(kde, t => t == "konsole");
        Assert.Equal(SshCommand.LinuxTerminals.Length, kde.Count);

        var pref = ScriptLaunch.TerminalOrder("ubuntu:GNOME", "alacritty");
        Assert.Equal("alacritty", pref[0]);
        Assert.Equal("x-terminal-emulator", pref[1]);

        Assert.Equal(SshCommand.LinuxTerminals, ScriptLaunch.TerminalOrder(null, ""));
    }

    [Fact]
    public void Pause_passes_command_as_positional_args()
    {
        var a = ScriptLaunch.WithPauseAtEnd(["/home/u/skrypt 'x'.sh", "--a b"]);
        Assert.Equal("sh", a[0]);
        Assert.Equal("-c", a[1]);
        Assert.DoesNotContain("skrypt", a[2]);
        Assert.Contains("read", a[2]);
        Assert.Equal(["/home/u/skrypt 'x'.sh", "--a b"], a[^2..]);
    }

    [Theory]
    [InlineData("true", false, true)]
    [InlineData("false", false, true)]
    [InlineData("true", true, false)]
    [InlineData("false", true, true)]
    public void Pause_only_on_error_closes_after_success(string command, bool onlyOnError, bool pauses)
    {
        if (OperatingSystem.IsWindows()) return;
        // „read” ma od razu dostać koniec wejścia zamiast czekać na Enter
        var result = ProcessCapture.Run("sh", ["-c", "\"$@\" </dev/null", "sh", .. ScriptLaunch.WithPauseAtEnd([command], onlyOnError)], TimeSpan.FromSeconds(15));
        Assert.Equal(command == "true" ? 0 : 1, result!.ExitCode);
        Assert.Equal(pauses, result.Output.Length > 0);
    }

    [Fact]
    public void Detached_wraps_with_systemd_setsid_and_devnull()
    {
        var a = ScriptLaunch.Detached(["/bin/prog", "x y"], "explorer3000-run-t-1", "/tmp/log", systemdVersion: 252);
        Assert.Equal("systemd-run", a[0]);
        Assert.Contains("--scope", a);
        Assert.Contains("--unit=explorer3000-run-t-1", a);
        int s = a.IndexOf("setsid");
        Assert.True(s > a.IndexOf("--"));
        Assert.Equal("/tmp/log", a[s + 5]);
        Assert.Equal(["/bin/prog", "x y"], a[^2..]);

        var b = ScriptLaunch.Detached(["prog"], null, null, systemdVersion: 0);
        Assert.Equal("setsid", b[0]);
        Assert.Contains("/dev/null", b);
    }

    [Fact]
    public void Unit_name_is_safe()
    {
        Assert.Equal("explorer3000-run-m_j_skrypt.sh-ab12", ScriptLaunch.UnitName("mój skrypt.sh", "ab12"));
    }

    [Fact]
    public void Tail_keeps_last_lines()
    {
        Assert.Equal("c\nd", ScriptLaunch.Tail("a\nb\n\nc\r\nd\n\n", 2));
        Assert.StartsWith("…", ScriptLaunch.Tail(new string('x', 1000), 5, 10));
    }
}
