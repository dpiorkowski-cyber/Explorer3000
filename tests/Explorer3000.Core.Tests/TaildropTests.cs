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
}
