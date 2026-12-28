using Explorer3000.Models;
using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public class FavoritesTreeTests
{
    [Fact]
    public void Expand_opens_the_group_with_its_parents_and_nothing_else()
    {
        var cfg = new AppConfig
        {
            FavoriteGroups = ["stan", "stan/dyski", "stan/sieć", "inne"],
            FavoriteGroupsCollapsed = ["stan", "stan/dyski", "stan/sieć", "inne"]
        };

        FavoritesTree.Expand(cfg, "stan/dyski");

        Assert.False(FavoritesTree.IsCollapsed(cfg, "stan"));
        Assert.False(FavoritesTree.IsCollapsed(cfg, "stan/dyski"));
        Assert.True(FavoritesTree.IsCollapsed(cfg, "stan/sieć"));
        Assert.True(FavoritesTree.IsCollapsed(cfg, "inne"));
    }

    [Theory]
    [InlineData("", "„raport.sh” już jest w ulubionych")]
    [InlineData("stan/dyski", "„raport.sh” już jest w ulubionych, w grupie „stan › dyski”")]
    public void AlreadyThere_says_where_the_file_is(string group, string text) =>
        Assert.Equal(text, FavoritesStore.AlreadyThere(new FavoriteFile { Path = "/dane/raport.sh", Group = group }));
}
