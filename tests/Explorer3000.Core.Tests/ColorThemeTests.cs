using System.Text;
using System.Text.Json.Nodes;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Motywy kolorów: gotowe, własne, plik motywu i style.css.</summary>
[Collection("SyncState")]
public sealed class ColorThemeTests : OwnConfigFolder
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
            bool standard = id.Length == 0;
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
            Check(ThemeSlot.TextMuted, card, 4.5);
            Check(ThemeSlot.OnAccent, p[ThemeSlot.Accent], 4.5);
            Check(ThemeSlot.AccentText, card, 4.5);
            Check(ThemeSlot.AccentText, window, 4.5);
            if (standard)
            {
                // Tymi kolorami program pisze: wynik synchronizacji, błąd pod polem, rodzaj zmiany w podglądzie.
                foreach (var slot in new[]
                         {
                             ThemeSlot.Ok, ThemeSlot.Connected, ThemeSlot.Warning, ThemeSlot.Alert, ThemeSlot.Held, ThemeSlot.Error, ThemeSlot.SyncCopy, ThemeSlot.SyncUpdate,
                             ThemeSlot.SyncDelete, ThemeSlot.CompareLeft, ThemeSlot.CompareRight, ThemeSlot.CompareDifferent, ThemeSlot.GroupRun,
                         })
                {
                    Check(slot, card, 4.5);
                    Check(slot, window, 4.5);
                }
                continue;
            }
            foreach (var slot in new[]
                     {
                         ThemeSlot.Folder, ThemeSlot.File, ThemeSlot.Document, ThemeSlot.Image, ThemeSlot.Media, ThemeSlot.CodeFile, ThemeSlot.Program,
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
        var own = Assert.Single(ThemeStore.All());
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
        Assert.Equal(new[] { "Las", "Las 2" }, ThemeStore.All().Select(t => t.Name));
        Assert.Equal(new[] { "#102030", "#405060" }, ThemeStore.All().Select(t => t.Dark["Window"]));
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
        Assert.Equal(theme.Name + " 2", ThemeColors.Find(cfg, cfg.ColorTheme)!.Name);
        Assert.Equal(2, ThemeStore.All().Count);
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
                var picture = ThemeColors.Palette(theme, dark, background: new WindowBackground("/zdjęcia/góry.jpg", null, WindowPattern.None, false, 70));
                Assert.True(picture[ThemeSlot.Card].A <= BackgroundPicture.CardAlpha, $"{theme.Id}, {(dark ? "ciemny" : "jasny")}");
                Assert.Equal(plain[ThemeSlot.Card].WithAlpha(255), picture[ThemeSlot.Card].WithAlpha(255));
                foreach (var slot in Enum.GetValues<ThemeSlot>().Where(s => s != ThemeSlot.Card)) Assert.Equal(plain[slot], picture[slot]);
            }
    }

    [Fact]
    public void Background_stays_with_themes_made_from_one_that_has_it()
    {
        Assert.False(WindowBackground.HasOwn(null));
        var with = BuiltInThemes.All.Where(WindowBackground.HasOwn).ToList();
        Assert.Equal([BuiltInThemes.Christmas, "koci"], with.Select(t => t.Id));
        foreach (var theme in with)
        {
            var draft = new ThemeDraft(new AppConfig { ColorTheme = theme.Id });
            draft.Set(ThemeSlot.Accent, dark: true, Argb.Parse("#123456"));
            Assert.True(draft.IsOwn);
            Assert.Equal(WindowBackground.Of(theme), draft.Background());
            Assert.True(draft.Palette(dark: true)[ThemeSlot.Card].A <= (draft.Background().HasPicture ? BackgroundPicture.CardAlpha : WindowPatterns.CardAlpha));
            Assert.Equal(WindowBackground.Of(theme), WindowBackground.Of(ThemeFile.Import(ThemeFile.Export(draft.Current))));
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

    [Fact]
    public void Christmas_theme_has_a_picture_in_the_background()
    {
        var picture = BuiltInThemes.PictureOf(BuiltInThemes.All.First(t => t.Id == BuiltInThemes.Christmas))!;
        Assert.True(BackgroundPicture.IsPicture(picture.Data) && !picture.Tiled);
        int Side(int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(picture.Data.AsSpan(at)); // nagłówek PNG
        Assert.Null(BackgroundPicture.Shrink(Side(16), Side(20)));
        Assert.InRange(picture.Data.Length, 1, BackgroundPicture.MaxFileInTheme);
    }

    // Najmniejszy początek pliku PNG: do testów wystarczy, że wygląda jak obrazek.
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 35)]
    public void Theme_file_carries_the_picture_with_its_layout_and_dimming(bool tiled, int dim)
    {
        var theme = Own("Las", "#102030");
        theme.Picture = new ThemePicture(Png, tiled, dim);
        var back = ThemeFile.Import(ThemeFile.Export(theme));
        Assert.True(back.SameAs(theme));
        Assert.Equal((tiled, dim), (WindowBackground.Of(back).Tiled, WindowBackground.Of(back).Dim));
        // 2.0.0 nie zna obrazka, ale kolory z tego pliku wczyta.
        Assert.Equal(1, JsonNode.Parse(ThemeFile.Export(theme))!["Version"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("\"to nie base64\"")]
    [InlineData("\"PHN2Zz48L3N2Zz4=\"")] // <svg></svg>
    public void Damaged_picture_in_a_theme_file_is_rejected(string picture) =>
        Assert.Throws<InvalidDataException>(() => ThemeFile.Import(Encoding.UTF8.GetBytes(
            $"{{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Dark\":{{\"Window\":\"#102030\"}},\"Background\":{{\"Picture\":{picture}}}}}")));

    [Theory]
    [InlineData("null", 0, false)]
    [InlineData("{\"Dim\":10}", 0, false)]
    [InlineData("{\"Picture\":\"iVBORw0KGgo=\"}", BackgroundPicture.DefaultDim, false)]
    [InlineData("{\"Picture\":\"iVBORw0KGgo=\",\"Dim\":500,\"Layout\":\"Tiles\"}", BackgroundPicture.MaxDim, true)]
    [InlineData("{\"Picture\":\"iVBORw0KGgo=\",\"Dim\":-1,\"Layout\":7}", 0, false)]
    public void Odd_values_next_to_the_picture_are_corrected(string background, int dim, bool tiled)
    {
        var theme = ThemeFile.Import(Encoding.UTF8.GetBytes($"{{\"Format\":\"explorer3000-theme\",\"Version\":1,\"Dark\":{{\"Window\":\"#102030\"}},\"Background\":{background}}}"));
        Assert.Equal((dim, tiled), (WindowBackground.Of(theme).Dim, WindowBackground.Of(theme).Tiled));
    }

    [Fact]
    public void Theme_with_a_background_shows_it_and_own_picture_comes_back()
    {
        var own = "/zdjęcia/góry.jpg";
        var cfg = new AppConfig { BackgroundPicture = own, BackgroundDim = 20, BackgroundTiled = true, ThemeBackgroundDim = 5 };
        WindowBackground Now() => WindowBackground.Of(cfg, ThemeColors.Find(cfg, cfg.ColorTheme));
        void Choose(string id)
        {
            var draft = new ThemeDraft(cfg);
            draft.Select(id);
            draft.SaveTo(cfg);
        }
        Assert.Equal(new WindowBackground(own, null, WindowPattern.None, true, 20), Now());
        Choose(BuiltInThemes.Christmas);
        Assert.Equal((false, true, 65), (Now().IsOwn, Now().HasPicture, Now().Dim));
        Choose("koci");
        Assert.Equal((WindowPattern.Paws, false), (Now().Pattern, Now().HasPicture));
        Choose("kawa");
        Assert.True(Now().IsOwn);
        cfg.BackgroundSource = WindowBackground.Off;
        Assert.Equal(WindowBackground.Empty, Now());
        Choose("zimowa-noc");
        Assert.Equal(WindowBackground.Empty, Now()); // motyw bez tła nie włącza go z powrotem
        Choose("koci");
        Assert.Equal(WindowPattern.Paws, Now().Pattern);
        // Pliku nie da się wczytać: tło takie, jakby go nie wybrano.
        cfg.BackgroundSource = "";
        Assert.Equal(WindowPattern.Paws, WindowBackground.Of(cfg, ThemeColors.Find(cfg, cfg.ColorTheme), unreadable: own).Pattern);
    }

    [Fact]
    public void Export_takes_the_background_from_the_window()
    {
        var file = Path.Combine(Root, "mój.png");
        File.WriteAllBytes(file, Png);
        var theme = Own("Las", "#102030");
        var picture = ThemeFile.WithBackground(theme, new WindowBackground(file, null, WindowPattern.None, true, 20)).Picture!;
        Assert.True(picture.SameAs(new ThemePicture(Png, true, 20)));
        Assert.Null(theme.Picture);

        var christmas = BuiltInThemes.All.First(t => t.Id == BuiltInThemes.Christmas);
        Assert.Null(ThemeFile.WithBackground(christmas, WindowBackground.Of(christmas)).Picture); // wystarczy BasedOn
        var dimmed = ThemeFile.Import(ThemeFile.Export(ThemeFile.WithBackground(christmas, WindowBackground.Of(christmas, dim: 10))));
        Assert.Equal((10, true), (WindowBackground.Of(dimmed).Dim, WindowBackground.Of(dimmed).HasPicture));

        File.WriteAllText(file, "to nie jest obrazek");
        Assert.Throws<InvalidDataException>(() => ThemeFile.WithBackground(theme, new WindowBackground(file, null, WindowPattern.None, true, 20)));
        using (var f = File.OpenWrite(file)) f.SetLength(BackgroundPicture.MaxFileInTheme + 1);
        Assert.Throws<InvalidDataException>(() => ThemeFile.WithBackground(theme, new WindowBackground(file, null, WindowPattern.None, true, 20)));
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

/// <summary>Osobny folder konfiguracji na każdy test: motywy leżą w jego podkatalogu.</summary>
public abstract class OwnConfigFolder : IDisposable
{
    protected readonly string Root = Directory.CreateTempSubdirectory("e3k-motyw-").FullName;
    readonly string? _old = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);

    protected OwnConfigFolder() => Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, Root);

    public void Dispose()
    {
        ConfigService.Frozen = false; // przywrócenie z kopii wstrzymuje zapis ustawień do końca procesu
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _old);
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
    }
}

/// <summary>Motywy i style.css w ustawieniach, w katalogu motywów oraz w pełnej kopii.</summary>
[Collection("SyncState")]
public sealed class ColorThemeConfigTests : OwnConfigFolder
{
    string Style => Path.Combine(Root, "style.css");

    [Fact]
    public void Config_without_themes_loads_with_the_default_look()
    {
        var old = JsonNode.Parse(ConfigService.Serialize(AppConfig.CreateDefault()))!.AsObject();
        Assert.True(old.Remove("ColorTheme") && old.Remove("ColorThemes"));
        File.WriteAllText(Path.Combine(Root, "config.json"), old.ToJsonString());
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
        File.WriteAllText(Path.Combine(Root, "config.json"), json);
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
        File.WriteAllText(Path.Combine(Root, "config.json"), $"{{\"ColorTheme\":{id},\"ColorThemes\":{themes}}}");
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

        // Tak jest w kopii z wersji 2.0.0: motywy są w ustawieniach i przechodzą do katalogu przy starcie.
        var back = ConfigService.Load();
        Assert.Equal(("a", "Las", "#102030"), (back.ColorTheme, back.ColorThemes[0].Name, back.ColorThemes[0].Dark["Window"]));
        Assert.Contains("#010203", File.ReadAllText(Style));
        // Dotychczasowy style.css zostaje obok, jak config.json.
        Assert.Contains(Directory.GetFiles(Root, "style*"), f => File.ReadAllText(f).Contains("#FFFFFF"));
    }

    string Themes => Path.Combine(Root, "themes");

    static ColorTheme Forest() => new() { Id = "a", Name = "Las", BasedOn = "kawa", Dark = { ["Window"] = "#102030" }, Picture = new ThemePicture([0xFF, 0xD8, 0xFF, 7], true, 15) };

    [Fact]
    public void Themes_from_2_0_0_settings_move_to_the_themes_folder_once()
    {
        var cfg = new AppConfig { ColorTheme = "a", ColorThemes = { new ColorTheme { Id = "a", Name = "Las", Dark = { ["Window"] = "#102030" } }, new ColorTheme { Id = "b", Name = "Domyślny mój" } } };
        ConfigService.Save(cfg);
        for (int i = 0; i < 2; i++) // drugi raz: program przerwany po zapisaniu plików, a przed zapisaniem ustawień
        {
            cfg = ConfigService.Load();
            Assert.True(ThemeStore.TakeOver(cfg));
            Assert.Empty(cfg.ColorThemes);
            Assert.Equal("plik:Las", cfg.ColorTheme);
            Assert.Equal(Argb.Parse("#102030"), ThemeColors.Palette(cfg, dark: true)[ThemeSlot.Window]);
            Assert.Equal(["Domyślny mój.e3ktheme", "Las.e3ktheme"], Directory.GetFiles(Themes).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        Assert.False(ThemeStore.TakeOver(cfg));
    }

    [Fact]
    public void Themes_stay_in_settings_when_they_cannot_be_moved()
    {
        File.WriteAllText(Themes, "plik zamiast folderu");
        var cfg = new AppConfig { ColorTheme = "a", ColorThemes = { new ColorTheme { Id = "a", Name = "Las", Dark = { ["Window"] = "#102030" } } } };
        Assert.False(ThemeStore.TakeOver(cfg));
        Assert.Equal(("a", "Las"), (cfg.ColorTheme, Assert.Single(cfg.ColorThemes).Name));
        Assert.Equal(Argb.Parse("#102030"), ThemeColors.Palette(cfg, dark: true)[ThemeSlot.Window]);
    }

    [Fact]
    public void Themes_folder_is_read_anew_and_a_damaged_file_is_skipped()
    {
        Directory.CreateDirectory(Themes);
        // Plik wgrany ręcznie albo skryptem, nazwany jak gotowy motyw.
        File.WriteAllBytes(Path.Combine(Themes, "swiateczny.e3ktheme"), ThemeFile.Export(Forest()));
        File.WriteAllText(Path.Combine(Themes, "zly.e3ktheme"), "{");
        File.WriteAllText(Path.Combine(Themes, "CZYTAJ.md"), "to nie motyw");
        var cfg = new AppConfig { ColorTheme = "plik:swiateczny" };
        Assert.Equal(["Las"], ThemeColors.All(cfg).Skip(BuiltInThemes.All.Count).Select(ThemeColors.NameOf));
        Assert.True(WindowBackground.Of(cfg, ThemeColors.Find(cfg, cfg.ColorTheme)).Tiled);

        var changed = Forest();
        changed.Name = "Las po zmianie";
        File.WriteAllBytes(Path.Combine(Themes, "swiateczny.e3ktheme"), ThemeFile.Export(changed));
        Assert.Equal("Las po zmianie", ThemeColors.Find(cfg, cfg.ColorTheme)!.Name);
        File.WriteAllBytes(Path.Combine(Root, "obok.e3ktheme"), ThemeFile.Export(Forest()));
        Assert.Null(ThemeStore.Find("plik:../obok"));
        Assert.Null(ThemeStore.Find("plik:zly"));
    }

    [Fact]
    public void Only_changed_themes_are_written_and_removed_ones_deleted()
    {
        var cfg = new AppConfig();
        var draft = new ThemeDraft(cfg);
        draft.Import(Forest());
        draft.Import(Forest());
        draft.SaveTo(cfg);
        Assert.Equal(["Las 2.e3ktheme", "Las.e3ktheme"], Directory.GetFiles(Themes).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        var untouched = Path.Combine(Themes, "Las.e3ktheme");
        File.SetLastWriteTimeUtc(untouched, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        draft = new ThemeDraft(cfg);
        draft.Rename("Bór: nowy");
        draft.Set(ThemeSlot.Window, dark: true, Argb.Parse("#405060"));
        draft.SaveTo(cfg);
        var bor = ThemeColors.Find(cfg, cfg.ColorTheme)!;
        Assert.Equal(("plik:Las 2", "Bór: nowy", "#405060"), (bor.Id, bor.Name, bor.Dark["Window"]));
        Assert.Equal(2026, File.GetLastWriteTimeUtc(untouched).Year);
        Assert.Equal(1, File.GetLastWriteTimeUtc(untouched).Month);

        draft = new ThemeDraft(cfg);
        draft.Remove();
        Assert.True(File.Exists(Path.Combine(Themes, "Las 2.e3ktheme"))); // dopiero „Zapisz” usuwa plik
        draft.SaveTo(cfg);
        Assert.Equal(("kawa", "Las"), (cfg.ColorTheme, Assert.Single(ThemeStore.All()).Name));
    }

    [Fact]
    public void Administrator_window_gets_only_the_colors()
    {
        var user = Path.Combine(Root, "użytkownik");
        Directory.CreateDirectory(Path.Combine(user, "themes"));
        File.WriteAllBytes(Path.Combine(user, "themes", "Las.e3ktheme"), ThemeFile.Export(Forest()));
        File.WriteAllText(Path.Combine(user, "themes", "zly.e3ktheme"), "{");
        ThemeStore.Save(new ColorTheme { Id = "b", Name = "Z poprzedniego razu", Dark = { ["Window"] = "#FFFFFF" } });
        ThemeStore.TakeColorsFrom(user);
        var theme = Assert.Single(ThemeStore.All());
        Assert.Equal(("plik:Las", "#102030", (ThemePicture?)null), (theme.Id, theme.Dark["Window"], theme.Picture));
        ThemeStore.TakeColorsFrom(Path.Combine(Root, "brak"));
        Assert.Empty(ThemeStore.All());
    }

    [Fact]
    public void Full_backup_restores_themes_with_their_pictures()
    {
        var cfg = AppConfig.CreateDefault();
        var draft = new ThemeDraft(cfg);
        draft.Import(Forest());
        draft.SaveTo(cfg);
        File.WriteAllText(Path.Combine(Themes, "zly.e3ktheme"), "{");
        var content = new HostsBundleContent();
        HostsVault.AddProgram(content, cfg, new MemSecretStore());
        Assert.Empty(content.Unreadable); // uszkodzony plik nie robi z każdej kopii niepełnej
        content.Themes!["../obok.e3ktheme"] = content.Themes["Las.e3ktheme"];
        content.Themes["uszkodzony.e3ktheme"] = "{";
        content.Themes["program.sh"] = content.Themes["Las.e3ktheme"];

        var other = Forest();
        other.Dark["Window"] = "#FFFFFF";
        File.WriteAllBytes(Path.Combine(Themes, "Las.e3ktheme"), ThemeFile.Export(other));
        File.WriteAllBytes(Path.Combine(Themes, "Nowszy.e3ktheme"), ThemeFile.Export(new ColorTheme { Id = "b", Name = "Nowszy", Dark = { ["Window"] = "#102030" } }));
        HostsVault.RestoreProgram(content, new MemSecretStore());

        cfg = ConfigService.Load();
        Assert.True(ThemeColors.Find(cfg, cfg.ColorTheme)!.SameAs(Forest()));
        Assert.Equal(["Las", "Nowszy"], ThemeStore.All().Select(t => t.Name));
        Assert.Contains(Directory.GetFiles(Themes, "Las.e3ktheme.*"), f => File.ReadAllText(f).Contains("#FFFFFF"));
        Assert.False(File.Exists(Path.Combine(Root, "obok.e3ktheme")) || File.Exists(Path.Combine(Themes, "program.sh")) || File.Exists(Path.Combine(Themes, "uszkodzony.e3ktheme")));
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
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "inny")).FullName, "kolory.css");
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
