using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class HostCommandFreeRdpTests
{
    // Bez /d: FreeRDP pyta o domenę na standardowym wejściu, dostaje tam hasło i przerywa połączenie.
    [Theory]
    [InlineData("jan", true)]
    [InlineData("jan@firma", true)]
    [InlineData(@"FIRMA\jan", false)]
    public void Domain_is_always_given_so_the_password_is_not_read_as_one(string user, bool emptyDomain)
    {
        var cmd = HostCommand.FreeRdp("/usr/bin/xfreerdp3", new HostTarget("nas", 3389, user, null), 3);

        Assert.True(cmd.PasswordOnStdin);
        Assert.Contains("/from-stdin", cmd.Arguments);
        Assert.Contains("/u:" + user, cmd.Arguments);
        Assert.Equal(emptyDomain, cmd.Arguments.Contains("/d:"));
    }
}
