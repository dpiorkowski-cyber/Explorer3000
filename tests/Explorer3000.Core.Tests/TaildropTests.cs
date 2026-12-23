using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class TaildropTests
{
    [Fact]
    public void Parses_targets_online_first()
    {
        var t = Taildrop.ParseTargets("100.64.0.2\ttelefon\toffline; last seen 2h ago\n100.64.0.3\tlaptop\n\n100.64.0.4\tserwer\tunknown-status\n");
        Assert.Equal(["laptop", "serwer", "telefon"], t.Select(x => x.Name));
        Assert.True(t[0].Online);
        Assert.False(t[2].Online);
        Assert.Equal("100.64.0.2", t[2].Address);
    }

    [Fact]
    public void Detects_operator_error() =>
        Assert.True(Taildrop.IsAccessDenied("Access denied: file access denied\nUse 'sudo tailscale set --operator=$USER'"));

    [Theory]
    [InlineData("Failed to connect to local Tailscale daemon for /localapi/v0/file-targets; systemd tailscaled.service not running. Error: dial unix /var/run/tailscale/tailscaled.sock: connect: no such file or directory", TaildropProblem.NotRunning)]
    [InlineData("not connected to the tailnet", TaildropProblem.NotConnected)]
    [InlineData("getting WaitingFiles: 500 Internal Server Error: Taildrop disabled; no storage directory", TaildropProblem.NoStorage)]
    [InlineData("can't send to 100.64.0.1: unknown target; not in your Tailnet", TaildropProblem.UnknownTarget)]
    [InlineData("Access denied: file access denied", TaildropProblem.AccessDenied)]
    [InlineData("coś innego", TaildropProblem.Other)]
    public void Classifies_cli_errors(string stderr, TaildropProblem expected) => Assert.Equal(expected, Taildrop.Classify(stderr));
}
