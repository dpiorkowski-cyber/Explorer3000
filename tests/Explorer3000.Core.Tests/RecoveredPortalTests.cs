using System.Text;
using Explorer3000.Models;
using Explorer3000.Services.Portal;

namespace Explorer3000.Core.Tests;

/// <summary>Odzyskane testy okna wyboru pliku (portaltest): bez D-Bus, sama logika.</summary>
public sealed class RecoveredPortalTests
{
    static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    /// <summary>FileChooserRequest: opcje, złe wartości, zapis, wiele plików</summary>
    [Fact]
    public void FileChooserRequest_parsing()
    {
        {
            var opts = new Dictionary<string, object?>
            {
                ["handle_token"] = "t1",
                ["accept_label"] = "_Prześlij",
                ["multiple"] = true,
                ["modal"] = false,
                ["filters"] = new object?[]
                {
                    new object?[] { "Obrazy", new object?[] { new object?[] { 0u, "*.png" }, new object?[] { 1u, "image/jpeg" } } },
                    new object?[] { "Wszystko", new object?[] { new object?[] { 0u, "*" } } },
                },
                ["current_filter"] = new object?[] { "Obrazy", new object?[] { new object?[] { 0u, "*.png" }, new object?[] { 1u, "image/jpeg" } } },
                ["choices"] = new object?[]
                {
                    new object?[] { "enc", "_Kodowanie", new object?[] { new object?[] { "utf8", "UTF-8" }, new object?[] { "lat", "Latin" } }, "lat" },
                    new object?[] { "ro", "Tylko do odczytu", new object?[0], "true" },
                    new object?[] { "bad", "X", new object?[] { new object?[] { "a", "A" } }, "zzz" },
                },
                ["current_folder"] = Z("/home/u/./Pobrane//"),
                ["unknown_future"] = 42u,
            };
            var r = FileChooserRequest.Parse(ChooserMode.Open, "org.mozilla.firefox", "x11:3a00007", "Prześlij\u0007plik", opts);
            Assert.True(r.AcceptLabel == "Prześlij", "accept label mnemonic");
            Assert.True(r.Multiple && !r.Modal && !r.Directory, "bools");
            Assert.True(r.Filters.Count == 2 && r.Filters[0].Rules.Count == 2 && r.Filters[0].Rules[1].Kind == FilterRule.Mime, "filters");
            Assert.True(r.CurrentFilter != null && r.Filters[0].SameAs(r.CurrentFilter), "current filter matches list");
            Assert.True(r.Choices.Count == 3 && r.Choices[0].Initial == "lat" && r.Choices[0].Label == "Kodowanie", "choice combo");
            Assert.True(r.Choices[1].IsCheckBox && r.Choices[1].Initial == "true", "choice checkbox");
            Assert.True(r.Choices[2].Initial == "a", "choice invalid initial -> first");
            Assert.True(r.CurrentFolder == "/home/u/Pobrane", "current_folder normalized: " + r.CurrentFolder);
            Assert.True(r.Title == "Prześlij plik", "title control char removed: " + r.Title);
            Assert.True(r.ParentXid == 0x3a00007, "parent xid");
            Assert.True(r.Warnings.Count == 0, "no warnings: " + string.Join(";", r.Warnings));
        }
        {
            // Złe typy i wartości są pomijane z ostrzeżeniem.
            var opts = new Dictionary<string, object?>
            {
                ["multiple"] = "yes",
                ["current_folder"] = Z("relative/path"),
                ["current_name"] = "a/b.txt",
                ["filters"] = new object?[] { new object?[] { "x" } },
                ["current_file"] = new byte[] { 0x2f, 0xff, 0xfe, 0 },
                ["choices"] = Enumerable.Range(0, 40).Select(i => (object?)new object?[] { "c" + i, "C", new object?[0], "" }).ToArray(),
            };
            var r = FileChooserRequest.Parse(ChooserMode.Save, "", "wayland:abc", "", opts);
            Assert.True(!r.Multiple && r.CurrentFolder == null && r.CurrentName == null && r.Filters.Count == 0 && r.CurrentFile == null && r.Choices.Count == 0, "bad options ignored");
            Assert.True(r.Warnings.Count == 6, "6 warnings: " + r.Warnings.Count + " " + string.Join(" | ", r.Warnings));
            Assert.True(r.ParentXid == null, "wayland parent -> no xid");
        }
        {
            var r = FileChooserRequest.Parse(ChooserMode.Save, "", "", "", new Dictionary<string, object?>
            {
                ["current_file"] = Z("/home/u/Dokumenty/raport.pdf"),
                ["current_filter"] = new object?[] { "PDF", new object?[] { new object?[] { 1u, "application/pdf" } } },
            });
            Assert.True(r.CurrentFolder == "/home/u/Dokumenty" && r.CurrentName == "raport.pdf", "save current_file -> folder + name");
            Assert.True(r.Filters.Count == 1 && r.CurrentFilter != null, "current_filter alone becomes the filter");
            Assert.True(!r.Directory && !r.Multiple, "save not dir");
        }
        {
            var r = FileChooserRequest.Parse(ChooserMode.SaveFiles, "", "", "", new Dictionary<string, object?>
            {
                ["files"] = new object?[] { Z("a.txt"), Z("zdjęcie 1.jpg") },
                ["current_folder"] = Z("/tmp"),
            });
            Assert.True(r.Files.SequenceEqual(new[] { "a.txt", "zdjęcie 1.jpg" }) && r.Directory, "savefiles names");
            var bad = FileChooserRequest.Parse(ChooserMode.SaveFiles, "", "", "", new Dictionary<string, object?> { ["files"] = new object?[] { Z("../etc/passwd") } });
            Assert.True(bad.Files.Count == 0 && bad.Warnings.Count == 1, "savefiles rejects path traversal");
            var dot = FileChooserRequest.Parse(ChooserMode.SaveFiles, "", "", "", new Dictionary<string, object?> { ["files"] = new object?[] { Z("..") } });
            Assert.True(dot.Files.Count == 0, "savefiles rejects ..");
        }
        Assert.True(FileChooserRequest.ParseParentXid("x11:0x1a") == 0x1a && FileChooserRequest.ParseParentXid("x11:") == null && FileChooserRequest.ParseParentXid("x11:zz") == null && FileChooserRequest.ParseParentXid("x11:0") == null, "parent xid parsing");
        Assert.True(FileChooserRequest.CleanLabel("Save __As") == "Save _As", "double underscore");
        Assert.True(PosixPath.Normalize("/a/../../b/./c//") == "/b/c" && PosixPath.Parent("/a") == "/" && PosixPath.FileName("/a/b.txt") == "b.txt", "posix path");
    }

    /// <summary>FileUri</summary>
    [Fact]
    public void FileUri_encoding_and_hosts()
    {
        {
            var p = "/home/u/Zdjęcia/50% #1 ?.jpg";
            var u = FileUri.FromPath(p);
            Assert.True(u == "file:///home/u/Zdj%C4%99cia/50%25%20%231%20%3F.jpg", "uri encode: " + u);
            Assert.True(FileUri.ToPath(u) == p, "uri roundtrip");
            Assert.True(FileUri.ToPath("file://localhost/tmp/a") == "/tmp/a" && FileUri.ToPath("file://evil/tmp/a") == null && FileUri.ToPath("http://x/") == null, "uri hosts");
            Assert.True(FileUri.ToPath("file:///a%00b") == null && FileUri.ToPath("file:///a%zz") == null, "uri bad escapes");
        }
    }

    /// <summary>Glob i filtry typów (bez prawdziwego globs2 z WSL)</summary>
    [Fact]
    public void Glob_and_mime_filters()
    {
        Assert.True(Glob.IsMatch("Foto.JPG", "*.jpg") && Glob.IsMatch("a.tar.gz", "*.tar.gz") && !Glob.IsMatch("a.png", "*.jpg"), "glob basic");
        Assert.True(Glob.IsMatch("x1.txt", "x[0-9].txt") && !Glob.IsMatch("xa.txt", "x[0-9].txt") && Glob.IsMatch("xa.txt", "x[!0-9].txt"), "glob class");
        Assert.True(Glob.IsMatch("a]b", "a[]]b") && Glob.IsMatch("abc", "a?c") && Glob.IsMatch("[x", "[x") && Glob.IsMatch("", "*"), "glob edge");
        Assert.True(Glob.IsMatch("Raport.PDF", "*.[pP][dD][fF]") && Glob.IsMatch("q.Z", "*.[a-z]"), "glob class ci");
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool m = Glob.IsMatch(new string('a', 255), "*a*a*a*a*a*a*a*a*a*a*a*a*b");
            Assert.True(!m && sw.ElapsedMilliseconds < 200, "glob no blowup " + sw.ElapsedMilliseconds + "ms");
        }
        {
            var db = MimeGlobs.Parse(
                "# comment\n50:image/png:*.png\n50:image/jpeg:*.jpg\n50:image/jpeg:*.jpeg\n50:text/x-csharp:*.cs\n50:application/x-compressed-tar:*.tar.gz\n50:application/gzip:*.gz\n10:text/x-readme:README*\n",
                "image/jpg image/jpeg\n", "text/x-csharp text/plain\n");
            Assert.True(db.TypesFor("a.tar.gz").SequenceEqual(new[] { "application/x-compressed-tar" }), "longest glob wins");
            Assert.True(db.TypesFor("README.md").Contains("text/x-readme"), "non-ext glob");
            var f = new FileFilterMatcher(new PortalFilter("Obrazy", new[] { new FilterRule(1, "image/*") }), db);
            Assert.True(f.Matches("a.PNG") && f.Matches("b.jpeg") && !f.Matches("c.cs"), "mime wildcard");
            var t = new FileFilterMatcher(new PortalFilter("Tekst", new[] { new FilterRule(1, "text/plain") }), db);
            Assert.True(t.Matches("Program.cs") && !t.Matches("a.png"), "mime subclass");
            var alias = new FileFilterMatcher(new PortalFilter("J", new[] { new FilterRule(1, "image/jpg") }), db);
            Assert.True(alias.Matches("x.jpg"), "mime alias");
            var all = new FileFilterMatcher(new PortalFilter("All", new[] { new FilterRule(0, "*") }), db);
            Assert.True(all.AllowsAll && all.Matches("anything"), "all");
            Assert.True(new FileFilterMatcher(null, db).Matches("x"), "null filter = all");
            var builtin = new FileFilterMatcher(new PortalFilter("P", new[] { new FilterRule(1, "application/pdf") }), MimeGlobs.CreateBuiltIn());
            Assert.True(builtin.Matches("a.pdf") && !builtin.Matches("a.txt"), "builtin db");
            var bt = new FileFilterMatcher(new PortalFilter("T", new[] { new FilterRule(1, "text/plain") }), MimeGlobs.CreateBuiltIn());
            Assert.True(bt.Matches("a.json") && bt.Matches("a.txt"), "builtin parents");
        }
    }

    /// <summary>portals.conf</summary>
    [Fact]
    public void PortalsConf_enable_disable_and_search()
    {
        {
            var mint = "[preferred]\ndefault=xapp;gtk;\norg.freedesktop.impl.portal.Secret=gnome-keyring;\n";
            var created = PortalsConf.CreateFrom(mint, "/usr/share/xdg-desktop-portal/x-cinnamon-portals.conf");
            Assert.True(PortalsConf.IsEnabled(created) && PortalsConf.IsCreatedByUs(created), "created enabled");
            Assert.True(PortalsConf.GetValue(created, "default") == "xapp;gtk;" && PortalsConf.GetValue(created, "org.freedesktop.impl.portal.Secret") == "gnome-keyring;", "created keeps system keys");
            Assert.True(PortalsConf.GetValue(created) == "explorer3000", "value is explorer3000 alone");
            Assert.True(PortalsConf.Disable(created) == null, "created -> delete on disable");
            Assert.True(PortalsConf.Enable(created) == created, "enable idempotent");

            var user = "# mój plik\n[preferred]\ndefault=gnome;gtk;\norg.freedesktop.impl.portal.FileChooser=kde\n\n[other]\nx=1\n";
            var en = PortalsConf.Enable(user);
            Assert.True(PortalsConf.IsEnabled(en) && !PortalsConf.IsCreatedByUs(en), "edit enabled");
            Assert.True(PortalsConf.Disable(en) == user, "edit restore exact:\n" + PortalsConf.Disable(en));
            Assert.True(PortalsConf.Enable(en) == en, "edit enable idempotent");

            var nokey = "[preferred]\ndefault=gtk\n";
            var en2 = PortalsConf.Enable(nokey);
            Assert.True(PortalsConf.IsEnabled(en2) && PortalsConf.Disable(en2) == nokey, "no key restore: " + PortalsConf.Disable(en2));

            var nosection = "# tylko komentarz\n";
            var en3 = PortalsConf.Enable(nosection);
            Assert.True(PortalsConf.IsEnabled(en3) && PortalsConf.HasPreferredKeys(en3), "adds [preferred]");
            Assert.True(!PortalsConf.HasPreferredKeys(nosection) && !PortalsConf.HasPreferredKeys("[preferred]\n# x\n") && PortalsConf.HasPreferredKeys(" [preferred] \n default = gtk \n"), "has keys");
            Assert.True(PortalsConf.GetValue("[other]\norg.freedesktop.impl.portal.FileChooser=x\n") == null, "key outside section ignored");

            var crlf = "[preferred]\r\ndefault=gtk\r\n";
            Assert.True(PortalsConf.IsEnabled(PortalsConf.Enable(crlf)), "crlf");

            // Ktoś ręcznie dopisał explorer3000 bez naszego znacznika
            var manual = "[preferred]\norg.freedesktop.impl.portal.FileChooser=explorer3000;gtk\n";
            Assert.True(!PortalsConf.IsEnabled(PortalsConf.Disable(manual)!), "manual entry removed on disable");

            var dirs = PortalsConf.SearchDirs("/home/u/.config", new[] { "/etc/xdg" }, "/home/u/.local/share", new[] { "/usr/local/share", "/usr/share" });
            Assert.True(dirs[0] == "/home/u/.config/xdg-desktop-portal" && dirs[^1] == "/usr/share/xdg-desktop-portal" && dirs.Count == 6, "search dirs: " + string.Join(",", dirs));
            var desktops = PortalsConf.Desktops("X-Cinnamon");
            Assert.True(desktops.SequenceEqual(new[] { "x-cinnamon" }) && PortalsConf.Desktops("ubuntu:GNOME").SequenceEqual(new[] { "ubuntu", "gnome" }), "desktops");
            var files = new Dictionary<string, string>
            {
                ["/home/u/.config/xdg-desktop-portal/portals.conf"] = "[preferred]\n# pusty\n",
                ["/usr/share/xdg-desktop-portal/x-cinnamon-portals.conf"] = mint,
                ["/usr/share/xdg-desktop-portal/portals.conf"] = "[preferred]\ndefault=gtk\n",
            };
            var eff = PortalsConf.FindEffective(dirs, desktops, p => files.TryGetValue(p, out var t) ? t : null);
            Assert.True(eff?.Path == "/usr/share/xdg-desktop-portal/x-cinnamon-portals.conf", "effective skips empty [preferred], desktop first: " + eff?.Path);
        }
    }

    /// <summary>wersja xdg-desktop-portal, pliki usługi</summary>
    [Fact]
    public void Xdp_version_and_portal_files()
    {
        Assert.True(XdpVersion.Parse("xdg-desktop-portal 1.18.4") == new XdpVersion(1, 18, 4), "ver parse");
        Assert.True(XdpVersion.Parse("1.20.0+ds-2ubuntu1")!.ReadsUserPortalFiles == false && XdpVersion.Parse("xdg-desktop-portal 1.20.3-1")!.ReadsUserPortalFiles, "ver user portals");
        Assert.True(!XdpVersion.Parse("1.14.4-1ubuntu2~22.04.2")!.SupportsPortalsConf && XdpVersion.Parse("1.17.0")!.SupportsPortalsConf, "ver conf");
        Assert.True(XdpVersion.Parse("") == null && XdpVersion.Parse("brak") == null, "ver null");
        {
            var svc = PortalFiles.Service("/home/u/Programy/explorer 3000/explorer3000");
            Assert.True(svc.Contains("Exec=\"/home/u/Programy/explorer 3000/explorer3000\" --portal") && PortalFiles.ExecProgram(svc) == "/home/u/Programy/explorer 3000/explorer3000", "service exec quoting: " + PortalFiles.ExecProgram(svc));
            var weird = PortalFiles.Service("/opt/a\"b$c/x");
            Assert.True(PortalFiles.ExecProgram(weird) == "/opt/a\"b$c/x", "service escapes: " + weird);
            Assert.True(PortalFiles.ExecProgram("[D-BUS Service]\nExec=/usr/bin/explorer3000 --portal\n") == "/usr/bin/explorer3000", "exec plain");
            bool threw = false;
            try { PortalFiles.Service("relative"); } catch (ArgumentException) { threw = true; }
            Assert.True(threw, "service rejects relative");
            var portal = PortalFiles.Portal();
            Assert.True(portal.Contains("DBusName=org.freedesktop.impl.portal.desktop.explorer3000") && !portal.Contains("UseIn") && PortalFiles.IsOurs(portal), "portal file");
            Assert.True(PortalFiles.Portal(new[] { "X-Cinnamon", "bad;x\n" }).Contains("UseIn=X-Cinnamon;badx;"), "portal useIn sanitized: " + PortalFiles.Portal(new[] { "X-Cinnamon", "bad;x\n" }));
        }
    }

    /// <summary>wykrywanie okien wyboru pliku</summary>
    [Fact]
    public void File_dialog_detector()
    {
        {
            X11WindowInfo W(string? role, string title, bool dialog = true, bool transient = true, int pid = 100, string cls = "Firefox") =>
                new(1, dialog ? new[] { "_NET_WM_WINDOW_TYPE_DIALOG" } : new[] { "_NET_WM_WINDOW_TYPE_NORMAL" }, role, cls.ToLowerInvariant(), cls, title, transient, pid);
            Assert.True(FileDialogDetector.Detect(W("GtkFileChooserDialog", "File Upload"), 1).Kind == DialogKind.GtkFileChooser, "gtk role");
            Assert.True(FileDialogDetector.Detect(W("GtkFileChooserDialog", "Zapisz jako"), 1).Save, "gtk save");
            Assert.True(FileDialogDetector.Detect(W(null, "Prześlij plik"), 1).Kind == DialogKind.ByTitle, "title pl");
            Assert.True(FileDialogDetector.Detect(W(null, "Save As…"), 1) is { Kind: DialogKind.ByTitle, Save: true }, "title save ellipsis");
            Assert.True(FileDialogDetector.Detect(W(null, "Zapisz jako - Dokument1"), 1).Kind == DialogKind.ByTitle, "title prefix with separator");
            Assert.True(FileDialogDetector.Detect(W(null, "Open Source News - Mozilla Firefox", dialog: false, transient: false), 1).Kind == DialogKind.None, "normal window not dialog");
            Assert.True(FileDialogDetector.Detect(W(null, "Opening report.pdf"), 1).Kind == DialogKind.None, "no prefix without separator");
            Assert.True(FileDialogDetector.Detect(W(null, "Preferences"), 1).Kind == DialogKind.None, "other dialog");
            Assert.True(FileDialogDetector.Detect(W("GtkFileChooserDialog", "Open", pid: 7), 7).Kind == DialogKind.None, "own pid");
            Assert.True(FileDialogDetector.Detect(W(null, "Otwórz", cls: "explorer3000"), 1).Kind == DialogKind.None, "own class");
            Assert.True(FileDialogDetector.Detect(new X11WindowInfo(1, Array.Empty<string>(), null, null, null, "Open File", true, 5), 1).Kind == DialogKind.ByTitle, "transient without type");
        }
    }

    /// <summary>keysyms</summary>
    [Fact]
    public void X11_keysyms()
    {
        Assert.True(X11Keys.Keysyms("/a ą\n").SequenceEqual(new uint[] { '/', 'a', ' ', 0x01000105, X11Keys.Return }), "keysyms");
        Assert.True(X11Keys.Keysyms("é\u0001").SequenceEqual(new uint[] { 0xe9 }), "latin1 + control dropped");
        Assert.True(X11Keys.Keysyms("😀").Single() == 0x0101F600, "astral rune");
    }

    /// <summary>otwarte foldery</summary>
    [Fact]
    public void Open_folders_from_config()
    {
        {
            var cfg = new AppConfig
            {
                ActiveWorkspace = 1,
                Workspaces = new()
                {
                    new Workspace { Panes = new() { PaneState.At("/a"), PaneState.At("::thispc"), PaneState.At("/b/") } },
                    new Workspace { Panes = new() { PaneState.At("/c"), PaneState.At("/a"), PaneState.At("/gone") } },
                },
                Pinned = new() { new PinnedFolder { Path = "/p", Name = "Projekty" }, new PinnedFolder { Path = "/gone" } },
            };
            var open = OpenFolders.FromConfig(cfg, p => p != "/gone");
            Assert.True(open.SequenceEqual(new[] { "/c", "/a", "/b" }), "open folders order: " + string.Join(",", open));
            var pinned = OpenFolders.Pinned(cfg, p => p != "/gone");
            Assert.True(pinned.Count == 1 && pinned[0].Name == "Projekty", "pinned");
        }
    }

    /// <summary>PortalState: awarie, tryb bezpieczny, folder startowy, zapis</summary>
    [Fact]
    public void Portal_state()
    {
        {
            var t0 = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
            var s = new PortalState();
            s.NoteStartup(t0);
            Assert.True(s.Crashes == 0 && !s.SafeMode(t0), "state: clean start");
            s.NoteWindowOpened();
            s.NoteStartup(t0.AddMinutes(1));
            Assert.True(s.Crashes == 1 && !s.WindowOpen && !s.SafeMode(t0.AddMinutes(1)), "state: one crash");
            s.NoteWindowOpened();
            s.NoteStartup(t0.AddMinutes(2));
            Assert.True(s.Crashes == 2 && s.SafeMode(t0.AddMinutes(3)), "state: two crashes -> safe mode");
            Assert.True(!s.SafeMode(t0.AddHours(25)), "state: safe mode expires after 24h");
            s.NoteWindowOpened();
            s.NoteStartup(t0.AddHours(30));
            Assert.True(s.Crashes == 1, "state: old crashes not counted");
            s.NoteWindowOpened();
            s.NoteWindowClosed();
            Assert.True(s.Crashes == 0 && !s.WindowOpen, "state: normal close resets");

            s.NoteWindowOpened();
            s.NoteWindowOpened();
            s.NoteWindowClosed();
            Assert.True(s.WindowOpen, "state: closing one of two windows keeps the flag (the other can still crash)");
            s.NoteWindowClosed();
            Assert.True(!s.WindowOpen, "state: all windows closed");
            s.NoteWindowOpened();
            s.NoteWindowOpened();
            s.NoteWindowFailed(t0.AddHours(31));
            Assert.True(s.WindowOpen && s.Crashes == 1, "state: a window that failed to open does not clear the other one");
            s.NoteWindowClosed();

            var exists = new HashSet<string> { "/a", "/b", "/c", "/home/u/Pobrane", "/srv" };
            bool Ex(string p) => exists.Contains(p);
            var req = FileChooserRequest.Parse(ChooserMode.Open, "app.one", "", "", new Dictionary<string, object?>());
            Assert.True(s.StartFolder(req, Ex, "/home/u/Pobrane") == "/home/u/Pobrane", "start: fallback");
            s.Remember("app.one", "/a");
            s.Remember("app.two", "/b");
            Assert.True(s.StartFolder(req, Ex, "/x") == "/a", "start: per app");
            var req2 = FileChooserRequest.Parse(ChooserMode.Open, "app.three", "", "", new Dictionary<string, object?>());
            Assert.True(s.StartFolder(req2, Ex, "/x") == "/b", "start: last global");
            var req3 = FileChooserRequest.Parse(ChooserMode.Open, "app.one", "", "", new Dictionary<string, object?> { ["current_folder"] = Z("/srv") });
            Assert.True(s.StartFolder(req3, Ex, "/x") == "/srv", "start: current_folder wins");
            var req4 = FileChooserRequest.Parse(ChooserMode.Save, "app.one", "", "", new Dictionary<string, object?> { ["current_file"] = Z("/c/plik.txt") });
            Assert.True(s.StartFolder(req4, Ex, "/x") == "/c", "start: current_file folder");
            exists.Remove("/a");
            Assert.True(s.StartFolder(req, Ex, "/x") == "/b", "start: missing app folder -> last");
            for (int i = 0; i < 100; i++) s.Remember("app" + i, "/c");
            Assert.True(s.AppFolders.Count == PortalState.MaxApps && s.AppOrder.Count == PortalState.MaxApps && !s.AppFolders.ContainsKey("app.one"), "state: app list trimmed");

            var file = Path.Combine(Path.GetTempPath(), $"e3-portal-state-{Guid.NewGuid():N}.json");
            s.Width = 1000;
            s.Save(file);
            var back = PortalState.Load(file);
            Assert.True(back.Width == 1000 && back.AppFolders.Count == PortalState.MaxApps && back.LastFolder == "/c", "state: save/load");
            File.WriteAllText(file, "{ zepsute");
            Assert.True(PortalState.Load(file).Crashes == 0, "state: broken file -> default");
            File.Delete(file);
        }
    }
}
