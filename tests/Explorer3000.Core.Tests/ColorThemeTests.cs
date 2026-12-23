using System.Text;
using System.Text.Json.Nodes;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Motywy kolorów: gotowe, własne, plik motywu i style.css.</summary>
public sealed class ColorThemeTests
{
    static ColorTheme Own(string name, string window) => new() { Id = "a", Name = name, Dark = { ["Window"] = window } };

    public static TheoryData<string, bool> BuiltIn()
    {
        var data = new TheoryData<string, bool>();
        foreach (var theme in BuiltInThemes.All)
        {
            data.Add(theme.Id, true);
            data.Add(theme.Id, false);
        }
        return data;
    }

    // ================================================================ gotowe motywy

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Built_in_theme_is_readable(string id, bool dark)
    {
        foreach (var windows in new[] { false, true })
        {
            var p = ThemeColors.Palette(BuiltInThemes.All.First(t => t.Id == id), dark, windows);
            // Domyślny ma kolory sprzed motywów, więc próg jest dla niego niższy: nie zmieniamy go tutaj.
            bool old = id.Length == 0;
            void Check(ThemeSlot front, Argb back, double least)
            {
                double contrast = Argb.Contrast(p[front].Over(back), back);
                Assert.True(contrast >= least, $"{id} {(dark ? "ciemny" : "jasny")}: {front} ma kontrast {contrast:0.00}, ma być {least}");
            }
            var window = p[ThemeSlot.Window];
            var card = p.Solid(ThemeSlot.Card);
            Check(ThemeSlot.Text, window, 7);
            Check(ThemeSlot.Text, card, 7);
            Check(ThemeSlot.Text, p.Solid(ThemeSlot.Menu), 7);
            Check(ThemeSlot.Text, p[ThemeSlot.Selection].Over(card), 4.5);
            Check(ThemeSlot.TextMuted, card, old ? 4 : 4.5);
            Check(ThemeSlot.OnAccent, p[ThemeSlot.Accent], old ? 3.5 : 4);
            if (old) continue;
            foreach (var slot in new[]
                     {
                         ThemeSlot.Accent, ThemeSlot.Folder, ThemeSlot.File, ThemeSlot.Document, ThemeSlot.Image, ThemeSlot.Media, ThemeSlot.CodeFile, ThemeSlot.Program,
                         ThemeSlot.Ok, ThemeSlot.Connected, ThemeSlot.Warning, ThemeSlot.Alert, ThemeSlot.Held, ThemeSlot.Error,
                     })
                Check(slot, card, slot is ThemeSlot.Folder or ThemeSlot.File ? 2.5 : 3);
        }
    }

    [Fact]
    public void Built_in_themes_have_only_known_colors_and_unique_names()
    {
        foreach (var theme in BuiltInThemes.All)
            foreach (var (name, value) in theme.Dark.Concat(theme.Light))
                Assert.True(Enum.TryParse<ThemeSlot>(name, out _) && Argb.TryParse(value, out _), $"{theme.Id}: {name} {value}");
        Assert.Equal(BuiltInThemes.All.Count, BuiltInThemes.All.Select(ThemeColors.NameOf).Distinct().Count());
        Assert.Contains(BuiltInThemes.All, t => t.Id == BuiltInThemes.Christmas);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Every_color_has_a_default_a_label_and_a_place_in_the_window(bool windows)
    {
        var shown = ThemeColors.Groups(windows).SelectMany(g => g.Slots).ToList();
        Assert.Equal(shown.Count, shown.Distinct().Count());
        foreach (var slot in Enum.GetValues<ThemeSlot>())
        {
            Assert.NotEqual("", ThemeColors.Label(slot));
            Assert.Equal(ThemeColors.Default(slot, true, windows), ThemeColors.Palette((ColorTheme?)null, true, windows)[slot]);
            // Kolor niewidoczny w tym systemie może nie mieć pola, ale Linux używa wszystkich.
            if (!windows) Assert.Contains(slot, shown);
        }
    }

    [Fact]
    public void Missing_colors_follow_the_ones_given()
    {
        var theme = new ColorTheme { Id = "a", Dark = { ["Window"] = "#102030", ["Accent"] = "#FFFF00" } };
        var p = ThemeColors.Palette(theme, dark: true, windows: false);
        Assert.False(p.IsDefault);
        Assert.Equal(new Argb(255, 0x1B, 0x1B, 0x1B), p[ThemeSlot.OnAccent]); // ciemny napis na żółtym
        Assert.Equal((0xFF, 0xFF, 0x00), (p[ThemeSlot.Selection].R, p[ThemeSlot.Selection].G, p[ThemeSlot.Selection].B));
        Assert.True(ThemeColors.Palette(theme, dark: false, windows: false).IsDefault);
    }

    [Fact]
    public void Wrong_color_in_the_config_is_skipped_and_the_window_is_never_transparent()
    {
        var theme = new ColorTheme { Id = "a", Dark = { ["Window"] = "#00102030", ["Text"] = "czerwony", ["Nieznany"] = "#FFFFFF" } };
        var p = ThemeColors.Palette(theme, dark: true, windows: false);
        Assert.Equal(Argb.Parse("#102030"), p[ThemeSlot.Window]);
        Assert.False(p.IsOwn(ThemeSlot.Text));
    }

    [Theory]
    [InlineData("#12907F", 255, 0x12, 0x90, 0x7F)]
    [InlineData("  #8012907f ", 0x80, 0x12, 0x90, 0x7F)]
    public void Argb_reads_and_writes_the_same_value(string text, int a, int r, int g, int b)
    {
        Assert.True(Argb.TryParse(text, out var color));
        Assert.Equal(new Argb((byte)a, (byte)r, (byte)g, (byte)b), color);
        Assert.Equal(text.Trim().ToUpperInvariant(), color.ToString());
        var (h, s, v) = color.ToHsv();
        Assert.Equal(color, Argb.FromHsv(h, s, v, color.A));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12907")]
    [InlineData("#GG907F")]
    [InlineData("12-07F")]
    [InlineData(null)]
    public void Argb_rejects_other_text(string? text) => Assert.False(Argb.TryParse(text, out _));

    // ================================================================ własne motywy

    [Fact]
    public void Changing_a_built_in_theme_makes_an_own_copy()
    {
        var cfg = new AppConfig { ColorTheme = BuiltInThemes.Christmas };
        var draft = new ThemeDraft(cfg);
        draft.Set(ThemeSlot.Window, dark: true, Argb.Parse("#301020"));

        Assert.True(draft.IsOwn && draft.IsChanged(ThemeSlot.Window, true) && !draft.IsChanged(ThemeSlot.Window, false));
        Assert.Empty(cfg.ColorThemes); // przed „Zapisz” ustawienia są nietknięte
        Assert.Equal(BuiltInThemes.Christmas, cfg.ColorTheme);

        draft.SaveTo(cfg);
        var own = Assert.Single(cfg.ColorThemes);
        Assert.Equal((own.Id, BuiltInThemes.Christmas), (cfg.ColorTheme, own.BasedOn));
        Assert.Equal(Argb.Parse("#301020"), ThemeColors.Palette(cfg, dark: true)[ThemeSlot.Window]);

        draft = new ThemeDraft(cfg);
        draft.Reset(ThemeSlot.Window, dark: true);
        Assert.Equal(ThemeColors.Palette(BuiltInThemes.All.First(t => t.Id == BuiltInThemes.Christmas), true)[ThemeSlot.Window], draft.Palette(true)[ThemeSlot.Window]);
        draft.Remove();
        Assert.Equal(BuiltInThemes.Christmas, draft.Current.Id);
    }

    [Fact]
    public void Save_as_new_keeps_the_old_theme_and_names_do_not_repeat()
    {
        var cfg = new AppConfig { ColorTheme = "a", ColorThemes = { Own("Las", "#102030") } };
        var draft = new ThemeDraft(cfg);
        draft.SaveAs("Las");
        draft.Set(ThemeSlot.Window, dark: true, Argb.Parse("#405060"));
        draft.SaveAs("  ");
        draft.SaveTo(cfg);
        Assert.Equal(new[] { "Las", "Las 2" }, cfg.ColorThemes.Select(t => t.Name));
        Assert.Equal(new[] { "#102030", "#405060" }, cfg.ColorThemes.Select(t => t.Dark["Window"]));
    }

    // ================================================================ plik motywu

    [Fact]
    public void Exported_theme_imports_the_same()
    {
        var theme = Own("Zażółć: gęślą/jaźń?", "#102030");
        theme.Light["Accent"] = "#80FF0000";
        theme.Dark["Nieznany"] = "#FFFFFF";
        var back = ThemeFile.Import(ThemeFile.Export(theme));
        Assert.Equal((theme.Name, "#102030", "#80FF0000"), (back.Name, back.Dark["Window"], back.Light["Accent"]));
        Assert.Single(back.Dark);
        Assert.Equal("Zażółć- gęślą-jaźń-.e3ktheme", ThemeFile.FileName(theme));

        var cfg = new AppConfig { ColorThemes = { theme } };
        var draft = new ThemeDraft(cfg);
        draft.Import(back);
        draft.SaveTo(cfg);
        Assert.Equal(theme.Name + " 2", cfg.ColorThemes[1].Name);
        Assert.Equal(cfg.ColorTheme, cfg.ColorThemes[1].Id);
    }

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Exported_built_in_theme_looks_the_same(string id, bool dark)
    {
        if (id.Length == 0) return; // domyślnego nie da się wyeksportować: nie ma własnych kolorów
        var theme = BuiltInThemes.All.First(t => t.Id == id);
        var back = ThemeFile.Import(ThemeFile.Export(theme));
        foreach (var slot in Enum.GetValues<ThemeSlot>())
            Assert.Equal(ThemeColors.Palette(theme, dark)[slot], ThemeColors.Palette(back, dark)[slot]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("{ to nie jest json")]
    [InlineData("{\"Version\":1,\"Dark\":{\"Window\":\"#102030\"}}")]
    [InlineData("{\"Format\":\"explorer3000-theme\",\"Version\":2,\"Dark\":{\"Window\":\"#102030\"}}")]
    [InlineData("{\"Format\":\"explorer3000-theme\",\"Version\":\"1\",\"Dark\":{\"Window\":\"#102030\"}}")]
    [InlineData("{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Dark\":{}}")]
    [InlineData("{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Dark\":{\"Nieznany\":\"#102030\"}}")]
    [InlineData("{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Dark\":{\"Window\":\"czerwony\"}}")]
    [InlineData("{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Dark\":{\"Window\":5}}")]
    public void Damaged_theme_file_is_rejected(string json) =>
        Assert.Throws<InvalidDataException>(() => ThemeFile.Import(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Theme_file_brings_only_a_name_and_colors()
    {
        var theme = ThemeFile.Import(Encoding.UTF8.GetBytes(
            "{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Id\":\"swiateczny\",\"Name\":\"A\\u0007\\nB" + new string('x', 200) + "\",\"BasedOn\":\"../../x\",\"Command\":\"rm\",\"Dark\":{\"Window\":\"#102030\",\"Inny\":7}}"));
        Assert.True(theme.Name.Length <= 80 && !theme.Name.Any(char.IsControl));
        Assert.Equal(("", "#102030"), (theme.BasedOn, theme.Dark["Window"]));
        Assert.True(theme.Extra is null or { Count: 0 });
        Assert.NotEqual("swiateczny", theme.Id);
    }

    [Fact]
    public void Too_big_theme_file_is_rejected_without_reading_it_all()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var f = File.OpenWrite(path)) f.SetLength(5_000_000_000);
            Assert.Throws<InvalidDataException>(() => ThemeFile.Read(path));
        }
        finally { File.Delete(path); }
    }

    // ================================================================ style.css

    static Argb? Css(string css, ThemeSlot slot = ThemeSlot.Window, bool dark = true) =>
        UserStyle.Parse(css).Colors(dark).TryGetValue(slot, out var c) ? c : null;

    [Theory]
    [InlineData("#abc", "#AABBCC")]
    [InlineData("#12345680", "#80123456")]
    [InlineData("rgb(18, 144, 127)", "#12907F")]
    [InlineData("rgb(18 144 127 / 50%)", "#8012907F")]
    [InlineData("rgba(18,144,127,0.5)", "#8012907F")]
    [InlineData("WHITE !important", "#FFFFFF")]
    [InlineData("var(--moj)", "#010203")]
    [InlineData("var(--brak, #040506)", "#040506")]
    public void Css_color_values(string value, string expected) =>
        Assert.Equal(Argb.Parse(expected), Css($":root {{ --moj: #010203; --window: {value}; }}"));

    [Theory]
    [InlineData("red")]
    [InlineData("#12")]
    [InlineData("rgb(1,2)")]
    [InlineData("rgb(a b c)")]
    [InlineData("var(--window)")]
    [InlineData("url(http://example.com/x)")]
    public void Css_value_that_is_not_a_color_is_skipped_and_reported(string value)
    {
        var style = UserStyle.Parse($":root {{ --window: {value}; --accent: #010203 }}");
        Assert.Equal((1, "--window"), (style.Count, Assert.Single(style.Skipped)));
    }

    [Fact]
    public void Css_looks_comments_and_foreign_rules()
    {
        const string css = """
            @import "inny.css";
            :root.dark { --window: #111111; }
            :root, body { --window: #222222; --text-muted: #333333; /* --accent: #444444; */ --obca: 5px; }
            @media (prefers-color-scheme: light) { :root { --window: #555555 } }
            .przycisk:hover { --window: #666666; color: red; }
            /* niedomknięty :root { --window: #777777; }
            """;
        Assert.Equal(Argb.Parse("#111111"), Css(css));
        Assert.Equal(Argb.Parse("#555555"), Css(css, dark: false));
        Assert.Equal(Argb.Parse("#333333"), Css(css, ThemeSlot.TextMuted));
        Assert.Null(Css(css, ThemeSlot.Accent));
        Assert.Empty(UserStyle.Parse(css).Skipped);
    }

    [Theory]
    [InlineData("")]
    [InlineData("}}}{{{")]
    [InlineData(":root { --window")]
    [InlineData("/*")]
    [InlineData(":root { --window: #102030")]
    public void Damaged_css_does_not_throw(string css) => UserStyle.Parse(css);

    [Fact]
    public void Css_goes_over_the_theme()
    {
        var theme = Own("Las", "#102030");
        theme.Dark["Text"] = "#EEEEEE";
        var p = ThemeColors.Palette(theme, true, UserStyle.Parse(":root { --window: #405060; }"));
        Assert.Equal((Argb.Parse("#405060"), Argb.Parse("#EEEEEE")), (p[ThemeSlot.Window], p[ThemeSlot.Text]));
    }

    [Fact]
    public void Example_changes_nothing_until_uncommented()
    {
        var example = UserStyle.Example(BuiltInThemes.All.First(t => t.Id == BuiltInThemes.Christmas));
        Assert.Equal(0, UserStyle.Parse(example).Count);
        foreach (var slot in Enum.GetValues<ThemeSlot>().Where(s => ThemeColors.Groups().Any(g => g.Slots.Contains(s))))
            Assert.Contains(UserStyle.Variable(slot) + ": #", example);
        var line = example.Split('\n').First(l => l.Contains("--window:"));
        Assert.Equal(1, UserStyle.Parse(example.Replace(line, line.Replace("/* --", "--").Replace("; ", "; /* ").Replace("/*  */", ""))).Count);
    }

    [Fact]
    public void Panels_let_the_background_picture_through()
    {
        foreach (var theme in ThemeColors.All(new AppConfig()))
            foreach (bool dark in new[] { true, false })
            {
                var plain = ThemeColors.Palette(theme, dark);
                var picture = ThemeColors.Palette(theme, dark, picture: true);
                Assert.True(picture[ThemeSlot.Card].A <= BackgroundPicture.CardAlpha, $"{theme.Id}, {(dark ? "ciemny" : "jasny")}");
                Assert.Equal(plain[ThemeSlot.Card].WithAlpha(255), picture[ThemeSlot.Card].WithAlpha(255));
                foreach (var slot in Enum.GetValues<ThemeSlot>().Where(s => s != ThemeSlot.Card)) Assert.Equal(plain[slot], picture[slot]);
            }
    }

    [Fact]
    public void Pattern_stays_with_themes_made_from_a_patterned_one()
    {
        Assert.Equal(WindowPattern.None, ThemeColors.Palette(null, dark: true, style: null).Pattern);
        var patterned = BuiltInThemes.All.Where(t => BuiltInThemes.PatternOf(t) != WindowPattern.None).ToList();
        Assert.Equal([WindowPattern.Paws], patterned.Select(BuiltInThemes.PatternOf));
        foreach (var theme in patterned)
        {
            var draft = new ThemeDraft(new AppConfig { ColorTheme = theme.Id });
            draft.Set(ThemeSlot.Accent, dark: true, Argb.Parse("#123456"));
            Assert.True(draft.IsOwn);
            Assert.Equal(BuiltInThemes.PatternOf(theme), draft.Palette(dark: true).Pattern);
            Assert.True(draft.Palette(dark: true)[ThemeSlot.Card].A <= WindowPatterns.CardAlpha);
            Assert.Equal(BuiltInThemes.PatternOf(theme), BuiltInThemes.PatternOf(ThemeFile.Import(ThemeFile.Export(draft.Current))));
        }
    }

    [Theory]
    [InlineData(WindowPattern.Paws, 1, 560, 560)]
    [InlineData(WindowPattern.Paws, 1.25, 700, 700)]
    [InlineData(WindowPattern.Paws, 2, 1120, 1120)]
    [InlineData(WindowPattern.Paws, double.NaN, 560, 560)]
    public void Pattern_is_a_faint_tile_in_the_theme_color(WindowPattern pattern, double scale, int width, int height)
    {
        var tile = WindowPatterns.Render(pattern, Argb.Parse("#FF8000"), scale);
        Assert.Equal((width, height, width * height * 4), (tile.Width, tile.Height, tile.Pixels.Length));
        long alpha = 0;
        for (int i = 0; i < tile.Pixels.Length; i += 4)
        {
            var (b, g, r, a) = (tile.Pixels[i], tile.Pixels[i + 1], tile.Pixels[i + 2], tile.Pixels[i + 3]);
            Assert.True(b == 0 && g <= r && r <= a, "kolor przemnożony przez krycie"); // inaczej na brzegach byłaby jasna obwódka
            alpha += a;
        }
        Assert.InRange(alpha / (width * height * 255.0), 0.001, 0.05); // widać, ale napisy na wzorze są czytelne
    }

    [Theory]
    [InlineData(WindowPattern.Paws)]
    public void Pattern_edges_fit_together(WindowPattern pattern)
    {
        // Przejście przez brzeg kafelka nie różni się od przejść w środku: nie widać na oknie linii co kafelek.
        var tile = WindowPatterns.Render(pattern, Argb.White, 1);
        int At(int x, int y) => tile.Pixels[y % tile.Height * tile.Stride + x % tile.Width * 4 + 3];
        double Column(int x) => Enumerable.Range(0, tile.Height).Average(y => Math.Abs(At(x, y) - At(x + 1, y)));
        double Row(int y) => Enumerable.Range(0, tile.Width).Average(x => Math.Abs(At(x, y) - At(x, y + 1)));
        Assert.True(Column(tile.Width - 1) <= Enumerable.Range(0, tile.Width - 1).Max(Column));
        Assert.True(Row(tile.Height - 1) <= Enumerable.Range(0, tile.Height - 1).Max(Row));
    }

    [Theory]
    [InlineData(1920, 1080, 0, 0)]
    [InlineData(3840, 2160, 0, 0)]
    [InlineData(7680, 4320, 3840, 2160)]
    [InlineData(4000, 6000, 2560, 3840)]
    [InlineData(100000, 3, 3840, 1)]
    [InlineData(0, 5000, 0, 0)]
    public void Big_background_pictures_are_shrunk(int width, int height, int newWidth, int newHeight) =>
        Assert.Equal(newWidth == 0 ? null : (newWidth, newHeight), BackgroundPicture.Shrink(width, height));

}

/// <summary>Motywy i style.css w ustawieniach oraz w pełnej kopii. Osobny folder konfiguracji na każdy test.</summary>
[Collection("SyncState")]
public sealed class ColorThemeConfigTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-motyw-").FullName;
    readonly string? _old = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);

    public ColorThemeConfigTests() => Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _root);

    public void Dispose()
    {
        ConfigService.Frozen = false; // przywrócenie z kopii wstrzymuje zapis ustawień do końca procesu
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _old);
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    string Style => Path.Combine(_root, "style.css");

    [Fact]
    public void Config_without_themes_loads_with_the_default_look()
    {
        var old = JsonNode.Parse(ConfigService.Serialize(AppConfig.CreateDefault()))!.AsObject();
        Assert.True(old.Remove("ColorTheme") && old.Remove("ColorThemes"));
        File.WriteAllText(Path.Combine(_root, "config.json"), old.ToJsonString());
        var cfg = ConfigService.Load();
        Assert.Equal(("", 0), (cfg.ColorTheme, cfg.ColorThemes.Count));
        Assert.True(ThemeColors.Palette(cfg, dark: true).IsDefault);
    }

    [Theory]
    [InlineData("{}", "", BackgroundPicture.DefaultDim)] // plik ze starszej wersji
    [InlineData("{\"BackgroundPicture\":null,\"BackgroundDim\":-5}", "", 0)]
    [InlineData("{\"BackgroundPicture\":\"/zdjęcia/góry.jpg\",\"BackgroundDim\":100}", "/zdjęcia/góry.jpg", BackgroundPicture.MaxDim)]
    public void Background_picture_in_config(string json, string path, int dim)
    {
        File.WriteAllText(Path.Combine(_root, "config.json"), json);
        var cfg = ConfigService.Load();
        Assert.Equal((path, dim, false), (cfg.BackgroundPicture, cfg.BackgroundDim, cfg.BackgroundTiled));
        cfg.BackgroundTiled = true;
        ConfigService.Save(cfg);
        cfg = ConfigService.Load();
        Assert.Equal((path, dim, true), (cfg.BackgroundPicture, cfg.BackgroundDim, cfg.BackgroundTiled));
    }

    [Theory]
    [InlineData("null", "null")]
    [InlineData("\"usuniety\"", "[null,{\"Id\":\"a\",\"Name\":null,\"BasedOn\":null,\"Dark\":null,\"Light\":{\"Window\":null}},{\"Id\":\"a\"},{\"Id\":\"\"}]")]
    public void Damaged_themes_in_config_do_not_stop_the_program(string id, string themes)
    {
        File.WriteAllText(Path.Combine(_root, "config.json"), $"{{\"ColorTheme\":{id},\"ColorThemes\":{themes}}}");
        var cfg = ConfigService.Load();
        Assert.True(ThemeColors.Palette(cfg, dark: true).IsDefault);
        foreach (var theme in ThemeColors.All(cfg)) ThemeColors.Palette(theme, dark: false);
        Assert.True(cfg.ColorThemes.Count <= 1);
        new ThemeDraft(cfg).Set(ThemeSlot.Text, true, Argb.Black);
    }

    [Fact]
    public void Full_backup_keeps_own_themes_and_style_css()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.ColorTheme = "a";
        cfg.ColorThemes.Add(new ColorTheme { Id = "a", Name = "Las", BasedOn = BuiltInThemes.Christmas, Dark = { ["Window"] = "#102030" } });
        ConfigService.Save(cfg);
        File.WriteAllText(Style, ":root { --accent: #010203; }");
        var content = new HostsBundleContent();
        HostsVault.AddProgram(content, cfg, new MemSecretStore());

        ConfigService.Save(AppConfig.CreateDefault());
        File.WriteAllText(Style, ":root { --accent: #FFFFFF; }");
        HostsVault.RestoreProgram(content, new MemSecretStore());

        var back = ConfigService.Load();
        Assert.Equal(("a", "Las", "#102030"), (back.ColorTheme, back.ColorThemes[0].Name, back.ColorThemes[0].Dark["Window"]));
        Assert.Contains("#010203", File.ReadAllText(Style));
        // Dotychczasowy style.css zostaje obok, jak config.json.
        Assert.Contains(Directory.GetFiles(_root, "style*"), f => File.ReadAllText(f).Contains("#FFFFFF"));
    }

    [Fact]
    public void Backup_without_style_css_leaves_the_current_one()
    {
        var content = new HostsBundleContent();
        HostsVault.AddProgram(content, AppConfig.CreateDefault(), new MemSecretStore());
        Assert.Null(content.Style);
        File.WriteAllText(Style, ":root { --accent: #010203; }");
        HostsVault.RestoreProgram(content, new MemSecretStore());
        Assert.Contains("#010203", File.ReadAllText(Style));
    }

    [Fact]
    public void Style_css_is_read_again_after_every_kind_of_change()
    {
        using var changed = new AutoResetEvent(false);
        using var file = new UserStyleFile(Style, () => changed.Set());
        Assert.Equal((false, 0), (file.Exists, file.Style.Count));

        void Expect(string? color, Action change)
        {
            change();
            // Limit z zapasem: przy zajętym komputerze system podaje zmiany pliku z opóźnieniem.
            for (int i = 0; i < 60 && Now() != color; i++) changed.WaitOne(500);
            Assert.Equal(color, Now());
        }
        string? Now() => file.Style.Colors(true).TryGetValue(ThemeSlot.Window, out var c) ? c.ToString() : null;

        Expect("#010203", () => File.WriteAllText(Style, ":root { --window: #010203; }"));
        Expect("#040506", () =>
        {
            File.WriteAllText(Style + ".nowy", ":root { --window: #040506; }");
            File.Move(Style + ".nowy", Style, overwrite: true);
        });
        Expect(null, () => File.Delete(Style));
        if (OperatingSystem.IsWindows()) return; // dowiązania wymagają tam uprawnień administratora
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "inny")).FullName, "kolory.css");
        File.WriteAllText(other, ":root { --window: #070809; }");
        Expect("#070809", () => File.CreateSymbolicLink(Style, other));
        Expect("#0A0B0C", () => File.WriteAllText(other, ":root { --window: #0A0B0C; }"));
    }

    [Fact]
    public void Example_does_not_replace_an_existing_file()
    {
        using var file = new UserStyleFile(Style, () => { });
        file.CreateExample(null);
        Assert.Contains("--window", File.ReadAllText(Style));
        File.WriteAllText(Style, "moje");
        file.CreateExample(null);
        Assert.Equal("moje", File.ReadAllText(Style));
    }
}
