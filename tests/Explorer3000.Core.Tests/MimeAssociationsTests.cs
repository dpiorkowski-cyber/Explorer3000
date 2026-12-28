using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class MimeAssociationsTests
{
    static readonly List<MimeGlob> Globs = MimeAssociations.ParseGlobs2("""
        # komentarz
        50:text/markdown:*.md
        50:text/markdown:*.markdown
        50:text/plain:*.txt
        50:text/x-makefile:Makefile:cs
        50:application/gzip:*.gz
        50:application/x-compressed-tar:*.tar.gz
        10:text/x-readme:README*
        """.Split('\n'));

    static readonly Dictionary<string, List<string>> Sub = MimeAssociations.ParsePairs("text/markdown text/plain\ntext/x-makefile text/plain".Split('\n'));

    static DesktopApp App(string id, string name, params string[] mimes) => new(id, name, name.ToLowerInvariant() + " %U", mimes, false, "");

    static readonly DesktopApp Kate = App("org.kde.kate.desktop", "Kate", "text/plain", "text/markdown");
    static readonly DesktopApp Obsidian = App("md.obsidian.Obsidian.desktop", "Obsidian", "text/markdown");
    static readonly DesktopApp Gedit = App("org.gnome.gedit.desktop", "Gedit", "text/plain");

    [Theory]
    [InlineData("notatka.md", "text/markdown")]
    [InlineData("NOTATKA.MD", "text/markdown")]
    [InlineData("a.tar.gz", "application/x-compressed-tar")] // dłuższy wzorzec przy tej samej wadze
    [InlineData("a.gz", "application/gzip")]
    [InlineData("Makefile", "text/x-makefile")]
    [InlineData("makefile", null)] // „cs” - wielkość liter ma znaczenie
    [InlineData("README.md", "text/markdown")] // waga 50 wygrywa z 10
    [InlineData("README", "text/x-readme")]
    [InlineData("plik.nieznane", null)]
    public void TypeFromName(string name, string? expected) =>
        Assert.Equal(expected, MimeAssociations.TypeFromName(name, Globs));

    [Fact]
    public void Parents_include_text_plain()
    {
        Assert.Equal(["text/markdown", "text/plain"], MimeAssociations.WithParents("text/markdown", Sub));
        Assert.Equal(["text/x-unknown", "text/plain"], MimeAssociations.WithParents("text/x-unknown", Sub));
        Assert.Equal(["image/png"], MimeAssociations.WithParents("image/png", Sub));
    }

    [Fact]
    public void Script_opens_in_the_text_editor_also_when_the_system_lists_only_the_executable_parent()
    {
        // Nowsze shared-mime-info: skrypt powłoki ma w bazie jednego rodzica, application/x-executable.
        var sub = new Dictionary<string, List<string>> { ["text/x-shellscript"] = ["application/x-executable"] };
        var list = MimeAssociations.ParseMimeApps(["[Default Applications]", "text/plain=org.kde.kate.desktop"]);

        Assert.Equal(["text/x-shellscript", "application/x-executable", "text/plain"], MimeAssociations.WithParents("text/x-shellscript", sub));
        Assert.Equal(Kate, MimeAssociations.AppsFor("text/x-shellscript", [Gedit, Kate], [list], sub).Default);
    }

    [Fact]
    public void Default_for_markdown_beats_text_editor_default_for_plain_text()
    {
        // Zgłoszenie użytkownika: Kate domyślna dla tekstu, Obsidian dla Markdown - .md ma iść do Obsidiana.
        var list = MimeAssociations.ParseMimeApps("""
            [Default Applications]
            text/plain=org.kde.kate.desktop;
            text/markdown=md.obsidian.Obsidian.desktop
            """.Split('\n'));
        var (apps, def) = MimeAssociations.AppsFor("text/markdown", [Kate, Obsidian, Gedit], [list], Sub);
        Assert.Equal(Obsidian, def);
        Assert.Equal([Obsidian, Kate, Gedit], apps);
    }

    [Fact]
    public void Parent_default_used_when_type_has_none()
    {
        var list = MimeAssociations.ParseMimeApps("[Default Applications]\ntext/plain=org.gnome.gedit.desktop\n".Split('\n'));
        var (apps, def) = MimeAssociations.AppsFor("text/markdown", [Kate, Obsidian, Gedit], [list], Sub);
        Assert.Equal(Gedit, def);
        Assert.Equal(Gedit, apps[0]);
        Assert.Contains(Obsidian, apps);
    }

    [Fact]
    public void Higher_priority_file_wins_and_missing_apps_are_skipped()
    {
        var kde = MimeAssociations.ParseMimeApps("[Default Applications]\ntext/markdown=nie-ma.desktop;org.kde.kate.desktop;\n".Split('\n'));
        var general = MimeAssociations.ParseMimeApps("[Default Applications]\ntext/markdown=md.obsidian.Obsidian.desktop\n".Split('\n'));
        var (_, def) = MimeAssociations.AppsFor("text/markdown", [Kate, Obsidian], [kde, general], Sub);
        Assert.Equal(Kate, def);
    }

    [Fact]
    public void Removed_association_hides_app_and_added_comes_first()
    {
        var list = MimeAssociations.ParseMimeApps("""
            [Added Associations]
            text/markdown=org.gnome.gedit.desktop;
            [Removed Associations]
            text/markdown=org.kde.kate.desktop;
            """.Split('\n'));
        var (apps, def) = MimeAssociations.AppsFor("text/markdown", [Kate, Obsidian, Gedit], [list], Sub);
        Assert.Null(def);
        Assert.Equal(Gedit, apps[0]);
        Assert.Equal(Obsidian, apps[1]);
        // Kate wraca dopiero jako program dla text/plain (typ nadrzędny), nie dla Markdown.
        Assert.Equal(Kate, apps[2]);
    }

    [Fact]
    public void Alias_resolves_to_canonical_type()
    {
        var aliases = MimeAssociations.ParsePairs(["text/x-markdown text/markdown"]);
        var (apps, _) = MimeAssociations.AppsFor("text/x-markdown", [Obsidian], [], Sub, aliases);
        Assert.Equal([Obsidian], apps);
    }

    [Fact]
    public void WithDefault_into_empty_file()
    {
        var text = MimeAssociations.WithDefault(null, "text/markdown", "md.obsidian.Obsidian.desktop");
        var parsed = MimeAssociations.ParseMimeApps(text.Split('\n'));
        Assert.Equal(["md.obsidian.Obsidian.desktop"], parsed.Default["text/markdown"]);
        Assert.Equal(["md.obsidian.Obsidian.desktop"], parsed.Added["text/markdown"]);
        Assert.EndsWith("\n", text);
    }

    [Fact]
    public void WithDefault_keeps_other_entries_and_moves_app_to_front()
    {
        var before = """
            [Default Applications]
            text/plain=org.kde.kate.desktop;
            text/markdown=org.kde.kate.desktop;
            x-scheme-handler/claude-cli=claude-code-url-handler.desktop

            [Added Associations]
            text/markdown=org.kde.kate.desktop;md.obsidian.Obsidian.desktop;

            [Removed Associations]
            text/markdown=md.obsidian.Obsidian.desktop;
            """;
        var text = MimeAssociations.WithDefault(before, "text/markdown", "md.obsidian.Obsidian.desktop");
        var parsed = MimeAssociations.ParseMimeApps(text.Split('\n'));
        Assert.Equal(["md.obsidian.Obsidian.desktop"], parsed.Default["text/markdown"]);
        Assert.Equal(["org.kde.kate.desktop"], parsed.Default["text/plain"]);
        Assert.Equal(["claude-code-url-handler.desktop"], parsed.Default["x-scheme-handler/claude-cli"]);
        Assert.Equal(["md.obsidian.Obsidian.desktop", "org.kde.kate.desktop"], parsed.Added["text/markdown"]);
        Assert.False(parsed.Removed.ContainsKey("text/markdown"));
    }

    [Fact]
    public void SetDefault_also_fixes_desktop_specific_file_with_own_entry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "e3k-mime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "kde-mimeapps.list"), "[Default Applications]\ntext/markdown=org.kde.kate.desktop;\n");
            File.WriteAllText(Path.Combine(dir, "gnome-mimeapps.list"), "[Default Applications]\nimage/png=eog.desktop\n");
            MimeAssociations.SetDefault("text/markdown", "md.obsidian.Obsidian.desktop", dir, ["kde", "gnome"]);
            foreach (var f in new[] { "mimeapps.list", "kde-mimeapps.list" })
                Assert.Equal(["md.obsidian.Obsidian.desktop"], MimeAssociations.ParseMimeApps(File.ReadLines(Path.Combine(dir, f))).Default["text/markdown"]);
            Assert.False(MimeAssociations.ParseMimeApps(File.ReadLines(Path.Combine(dir, "gnome-mimeapps.list"))).Default.ContainsKey("text/markdown"));
            Assert.Empty(Directory.GetFiles(dir, "*.e3k-tmp"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MimeAppsFiles_order_follows_spec()
    {
        var files = MimeAssociations.MimeAppsFiles("/h/.config", ["/etc/xdg"], "/h/.local/share", ["/usr/share"], ["kde"]);
        Assert.Equal([
            "/h/.config/kde-mimeapps.list", "/h/.config/mimeapps.list",
            "/etc/xdg/kde-mimeapps.list", "/etc/xdg/mimeapps.list",
            "/h/.local/share/applications/kde-mimeapps.list", "/h/.local/share/applications/mimeapps.list",
            "/usr/share/applications/kde-mimeapps.list", "/usr/share/applications/mimeapps.list",
        ], files);
    }

    [Fact]
    public void Real_system_database_knows_markdown()
    {
        if (!File.Exists("/usr/share/mime/globs2")) return;
        var dir = Path.Combine(Path.GetTempPath(), "e3k-mime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var md = Path.Combine(dir, "notatka.md");
            File.WriteAllText(md, "# x");
            Assert.Equal("text/markdown", MimeAssociations.TypeOf(md));
            var unknown = Path.Combine(dir, "bez-rozszerzenia-e3k");
            File.WriteAllText(unknown, "tekst");
            Assert.Equal("text/plain", MimeAssociations.TypeOf(unknown));
            Assert.Equal("inode/directory", MimeAssociations.TypeOf(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("obsidian %U", 1)] // wiele plików jednym wywołaniem
    [InlineData("gedit %F", 1)]
    [InlineData("feh %f", 2)] // jeden plik na wywołanie
    [InlineData("prog", 2)]
    public void BuildArgvs_for_several_files(string exec, int calls)
    {
        var argvs = DesktopApps.BuildArgvs(exec, ["/a/1.md", "/a/2.md"]);
        Assert.Equal(calls, argvs.Count);
        Assert.Equal(["/a/1.md", "/a/2.md"], argvs.SelectMany(a => a.Skip(1)).ToList());
    }
}
