using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

public sealed class SyncFilterTests
{
    [Theory]
    [InlineData(@"*\node_modules\", "projekt/node_modules", true)]
    [InlineData("*/node_modules/", "projekt/node_modules", true)]
    [InlineData("*.gguf", "modele/duzy.gguf", false)]
    [InlineData("*.iso", "obrazy/cachyos.iso", false)]
    public void Backslash_and_slash_patterns_work_the_same(string pattern, string relative, bool isDir)
    {
        var f = new SyncFilter([pattern]);
        Assert.True(f.IsExcluded(relative, isDir));
    }

    [Fact]
    public void Include_list_limits_files()
    {
        var f = new SyncFilter(null, ["*.txt"]);
        Assert.True(f.MatchesInclude("a/b.txt", false));
        Assert.False(f.MatchesInclude("a/b.bin", false));
    }
}
