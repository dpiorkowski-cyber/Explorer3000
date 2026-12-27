using Explorer3000.Models;
using Xunit;

namespace Explorer3000.Core.Tests;

public class SavedSearchTests
{
    [Fact]
    public void Normalize_drops_empty_and_repeated_entries_and_fixes_the_rest()
    {
        var list = SavedSearch.Normalize(
        [
            new SavedSearch { Query = "typ:pdf", Scope = 9 },
            new SavedSearch { Query = "  ", Name = "pusto" },
            new SavedSearch { Query = "inne", Name = "TYP:PDF" },
            new SavedSearch { Query = "raport", Name = "Raporty", Scope = 3, Folder = null! },
        ]);
        Assert.Equal(["typ:pdf", "Raporty"], list.Select(s => s.Name));
        Assert.Equal([0, 3], list.Select(s => s.Scope));
        Assert.Equal("", list[1].Folder);
        Assert.Empty(SavedSearch.Normalize(null));
    }
}
