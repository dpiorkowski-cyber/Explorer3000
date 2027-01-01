using Explorer3000.Models;
using Explorer3000.Services;
using static Explorer3000.Services.Archives;

namespace Explorer3000.Core.Tests;

/// <summary>Od czego zaczyna okno „Spakuj”: 7z, dopóki użytkownik nie ustawi innego wyboru jako domyślnego.</summary>
public sealed class PackDefaultsTests
{
    static AppConfig Parse(string json) => System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json)!;

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"LastPackFormat\":0,\"LastPackLevel\":1}")] // wersje do 3.0.1 pamiętały ostatni wybór, na początku zip
    [InlineData("{\"PackDefaultFormat\":9,\"PackDefaultLevel\":-1}")] // z nowszej wersji albo zepsute ręcznie
    public void Starts_with_7z_and_normal_compression(string json)
    {
        var cfg = Parse(json);
        Assert.Equal((PackFormat.SevenZip, PackLevel.Normal), (PackDefaults.Format(cfg), PackDefaults.Level(cfg)));
        Assert.True(PackDefaults.Are(cfg, PackFormat.SevenZip, PackLevel.Normal, keepLinks: false));
    }

    [Fact]
    public void Saved_choice_survives_the_config_file()
    {
        var cfg = new AppConfig();
        PackDefaults.Set(cfg, PackFormat.Zip, PackLevel.Small, keepLinks: true);
        cfg = Parse(ConfigService.Serialize(cfg));
        Assert.Equal((PackFormat.Zip, PackLevel.Small, true), (PackDefaults.Format(cfg), PackDefaults.Level(cfg), cfg.PackKeepLinks));
    }

    [Fact]
    public void Text_says_whether_the_choice_stays_for_the_next_time()
    {
        var cfg = new AppConfig();
        string Text(PackFormat format, bool links = false, bool withLinks = false) => PackDefaults.Text(cfg, format, PackLevel.Normal, links, withLinks);

        Assert.StartsWith("To ustawienia domyślne.", Text(PackFormat.SevenZip));
        Assert.Equal("Tylko tym razem. Domyślnie: 7z, „Zwykła”.", Text(PackFormat.Zip));
        Assert.Equal("Tylko tym razem. Domyślnie: 7z, „Zwykła”, bez skrótów.", Text(PackFormat.SevenZip, links: true, withLinks: true));
        PackDefaults.Set(cfg, PackFormat.TarGz, PackLevel.Normal, keepLinks: true);
        Assert.Equal("Tylko tym razem. Domyślnie: tar.gz, „Zwykła”, ze skrótami.", Text(PackFormat.TarGz, links: false, withLinks: true));
    }
}
