using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Tests;

public class ColumnFitTests
{
    static readonly string[] Default = ["Modified", "Type", "Size"];

    static double Width(string key) => key switch { "Size" => 96, "Modified" => 114, "Created" => 135, "Attributes" => 115, "Owner" => 130, _ => 110 };

    [Theory]
    [InlineData(240, "Size Modified Type")]
    [InlineData(260, "Modified Type")]
    [InlineData(400, "Modified Type")]
    [InlineData(424, "Type")]
    [InlineData(626, "")]
    public void Columns_leave_room_for_the_name(double width, string hidden) =>
        Assert.Equal(hidden.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(), ColumnFit.Hidden(width, Default, Width).Order());

    [Fact]
    public void A_column_the_user_added_goes_before_the_type()
    {
        Assert.Equal(["Type"], ColumnFit.Hidden(626, [.. Default, "Attributes"], Width));
        Assert.Equal(["Attributes", "Type"], ColumnFit.Hidden(424, [.. Default, "Attributes"], Width).Order());
    }

    [Fact]
    public void Analyst_columns_and_search_results()
    {
        Assert.Empty(ColumnFit.Hidden(100, ["Sha256", "Motw"], Width));
        Assert.Equal(["Modified", "Type"], ColumnFit.Hidden(520, Default, Width, taken: 220).Order());
    }
}
