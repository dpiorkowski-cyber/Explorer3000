using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Foldery z serwera w „Przypiętych”: co trafia do konfiguracji i kiedy to ten sam folder.</summary>
public class PinnedPathTests
{
    [Theory]
    [InlineData("sftp://jan@nas:22/dane/zdjęcia z lata", "sftp://jan@nas:22/dane/zdjęcia z lata")]
    [InlineData("sftp://jan@nas/dane/", "sftp://jan@nas:22/dane")]
    [InlineData("sftp://jan@nas", "sftp://jan@nas:22/")]
    [InlineData("ftp://ola@10.0.0.5/a%2520b", "ftp://ola@10.0.0.5:21/a%2520b")]
    public void Server_folder_keeps_its_address(string typed, string saved) => Assert.Equal(saved, PinnedPath.ForSaving(typed));

    [Theory]
    [InlineData("sftp://jan:tajne@nas/dane")]
    [InlineData("sftp://jan%3Atajne@nas/dane")]
    [InlineData("sftp://jan:taj@ne@nas/dane")]
    public void Password_from_the_address_is_never_saved(string typed)
    {
        var saved = PinnedPath.ForSaving(typed);
        Assert.Equal("sftp://jan@nas:22/dane", saved);
    }

    [Theory]
    [InlineData("sftp://nas/dane")] // bez użytkownika
    [InlineData("sftp://:tajne@nas/dane")]
    [InlineData("sftp://jan@nas:99999/dane")]
    public void Unreadable_address_is_not_pinned(string typed) => Assert.Null(PinnedPath.ForSaving(typed));

    [Fact]
    public void Same_folder_on_the_server()
    {
        Assert.True(PinnedPath.Same("sftp://jan@nas/dane/", "sftp://jan@NAS:22/dane"));
        Assert.False(PinnedPath.Same("sftp://jan@nas/dane", "sftp://jan@nas/Dane")); // także w Windows
        Assert.False(PinnedPath.Same("sftp://jan@nas/dane", "sftp://ola@nas/dane"));
        Assert.False(PinnedPath.Same("sftp://jan@nas/dane", "sftp://jan@nas:2222/dane"));
        Assert.False(PinnedPath.Same("sftp://jan@nas/dane", "/dane"));
        Assert.False(PinnedPath.Same(null, "sftp://jan@nas/dane"));
    }

    [Fact]
    public void Local_folder_as_before()
    {
        var dir = Path.Combine(Path.GetTempPath(), "przypięty");
        Assert.Equal(dir, PinnedPath.ForSaving(dir + Path.DirectorySeparatorChar));
        Assert.True(PinnedPath.Same(dir, dir + Path.DirectorySeparatorChar));
    }
}
