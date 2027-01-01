using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public class PaletteSearchTests
{
    static readonly List<PaletteSearch.Entry> Items = new[]
    {
        new PaletteItem(PaletteKind.Command, Cmd.WorkspaceNew, "Nowy obszar roboczy", "Obszary robocze"),
        new PaletteItem(PaletteKind.Command, Cmd.NewFolder, "Nowy folder", "Pliki", "Ctrl+Shift+N", "utwórz katalog"),
        new PaletteItem(PaletteKind.Command, Cmd.Rename, "Zmień nazwę", "Pliki"),
        new PaletteItem(PaletteKind.Command, Cmd.Settings, "Ustawienia programu", "Program"),
        new PaletteItem(PaletteKind.Folder, "/home/jan/Zaległości", "Zaległości", "/home/jan/Zaległości"),
        new PaletteItem(PaletteKind.Folder, "/var/log", "log", "/var/log"),
        new PaletteItem(PaletteKind.Host, "h1", "serwer-nas", "jan@10.0.0.5"),
        new PaletteItem(PaletteKind.Favorite, "/home/jan/kopia.sh", "kopia.sh", "/home/jan"),
        new PaletteItem(PaletteKind.Job, "j1", "Kopia dokumentów", "Synchronizacja"),
    }.Select(i => new PaletteSearch.Entry(i)).ToList();

    static string? First(string query) => PaletteSearch.Find(Items, query).FirstOrDefault()?.Title;

    [Theory]
    [InlineData("zaleglosci", "Zaległości")]
    [InlineData("ZALEGŁOŚCI", "Zaległości")]
    [InlineData("zmien nazwe", "Zmień nazwę")]
    [InlineData("noo ro", null)]
    [InlineData("now rob", "Nowy obszar roboczy")]
    [InlineData("nor", "Nowy obszar roboczy")]
    [InlineData("folder nowy", "Nowy folder")]
    [InlineData("katalog", "Nowy folder")]
    [InlineData("ustawinia", "Ustawienia programu")] // brak litery
    [InlineData("ustwaienia", "Ustawienia programu")] // przestawione litery
    [InlineData("nazwa zmein", "Zmień nazwę")]
    [InlineData("/var/l", "log")]
    [InlineData("10.0.0", "serwer-nas")]
    [InlineData("nas", "serwer-nas")]
    [InlineData("dokument kopia", "Kopia dokumentów")]
    [InlineData("xyzw", null)]
    [InlineData("nowy xyzw", null)]
    public void Finds_without_accents_with_typos_and_by_parts(string query, string? expected) => Assert.Equal(expected, First(query));

    [Fact]
    public void Empty_query_shows_recent_first_and_short_words_do_not_match_by_typo()
    {
        var recent = new List<string>();
        PaletteSearch.Remember(recent, Items[3].Item);
        PaletteSearch.Remember(recent, Items[6].Item);
        PaletteSearch.Remember(recent, Items[3].Item);
        Assert.Equal(new[] { "Ustawienia programu", "serwer-nas", "Nowy obszar roboczy" }, PaletteSearch.Find(Items, " ", recent).Take(3).Select(i => i.Title));
        Assert.DoesNotContain(PaletteSearch.Find(Items, "lag"), i => i.Title == "log");
        for (int i = 0; i < 50; i++) PaletteSearch.Remember(recent, new PaletteItem(PaletteKind.Path, "/tmp/" + i, "x"));
        Assert.Equal(PaletteSearch.MaxRecent, recent.Count);
        Assert.Equal("Path:/tmp/49", recent[0]);
    }

    /// <summary>Szare pozycje są na końcu, także gdy pasują lepiej albo były ostatnio użyte, i nie wypada żadna.</summary>
    [Fact]
    public void Blocked_items_come_after_all_working_ones()
    {
        var items = Enumerable.Range(1, 80).Select(i => new PaletteItem(PaletteKind.Folder, "/dane/" + i, "Wklejone " + i))
            .Prepend(new PaletteItem(PaletteKind.Command, Cmd.Paste, "Wklej") { Blocked = "Schowek jest pusty" }).ToList();
        var entries = items.Select(i => new PaletteSearch.Entry(i)).ToList();
        foreach (var query in new[] { "", "wklej" })
        {
            var found = PaletteSearch.Find(entries, query, new[] { items[0].Key });
            Assert.Equal((61, "Wklej"), (found.Count, found[^1].Title));
            Assert.DoesNotContain(found.SkipLast(1), i => i.Blocked.Length > 0);
        }
    }

    [Fact]
    public void Every_command_is_found_by_its_own_name()
    {
        var all = AppCommands.All.Select(c => new PaletteSearch.Entry(new PaletteItem(PaletteKind.Command, c.Id, c.Name, "", "", c.Words))).ToList();
        foreach (var c in AppCommands.All) Assert.Equal(c.Name, PaletteSearch.Find(all, PaletteSearch.Fold(c.Name))[0].Title);
    }
}
