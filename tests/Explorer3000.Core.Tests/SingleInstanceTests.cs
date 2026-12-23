using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Nazwa pojedynczej instancji: osobna konfiguracja = osobny program, ta sama konfiguracja = to samo okno.</summary>
public sealed class SingleInstanceTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "e3k-si");

    [Fact]
    public void Normal_instance_name_does_not_change_between_versions() =>
        Assert.Equal("Explorer3000-jankowalski", SingleInstance.IdFor("jan.kowalski", null)); // aktualizacja: stare okno musi być widoczne

    [Fact]
    public void Two_isolated_configs_do_not_share_the_window()
    {
        var a = SingleInstance.IdFor("jan", Path.Combine(Root, "a"));
        var b = SingleInstance.IdFor("jan", Path.Combine(Root, "b"));
        Assert.NotEqual(a, b);
        Assert.NotEqual("Explorer3000-jan", a);
    }

    [Fact]
    public void Same_config_folder_written_differently_is_the_same_instance()
    {
        var id = SingleInstance.IdFor("jan", Path.Combine(Root, "a"));
        Assert.Equal(id, SingleInstance.IdFor("jan", Path.Combine(Root, "a") + Path.DirectorySeparatorChar));
        Assert.Equal(id, SingleInstance.IdFor("jan", Path.Combine(Root, "b", "..", "a")));
    }

    [Fact]
    public void Long_config_path_still_fits_in_a_unix_socket_name() =>
        Assert.True(SingleInstance.IdFor("jan", Path.Combine(Root, new string('x', 300))).Length < 60);
}
