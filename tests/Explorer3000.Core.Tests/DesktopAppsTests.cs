using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class DesktopAppsTests
{
    [Theory]
    [InlineData("kate -b %U", new[] { "kate", "-b", "/tmp/a b.sh" })]
    [InlineData("code --new-window %F", new[] { "code", "--new-window", "/tmp/a b.sh" })]
    [InlineData("gedit", new[] { "gedit", "/tmp/a b.sh" })]
    [InlineData("\"/opt/My Editor/bin/ed\" --file=%f %i %c", new[] { "/opt/My Editor/bin/ed", "--file=/tmp/a b.sh" })]
    [InlineData("flatpak run --command=x org.x.Y @@u %u @@", new[] { "flatpak", "run", "--command=x", "org.x.Y", "@@u", "/tmp/a b.sh", "@@" })]
    [InlineData("sh -c \"echo 100%%\" %f", new[] { "sh", "-c", "echo 100%", "/tmp/a b.sh" })]
    public void Builds_argv_without_shell(string exec, string[] expected) =>
        Assert.Equal(expected, DesktopApps.BuildArgv(exec, "/tmp/a b.sh"));

    [Fact]
    public void File_name_with_shell_characters_stays_one_argument()
    {
        var argv = DesktopApps.BuildArgv("kate %U", "/tmp/$(rm -rf ~); `x`.sh");
        Assert.Equal(["kate", "/tmp/$(rm -rf ~); `x`.sh"], argv);
    }

    [Fact]
    public void Parse_skips_hidden_and_reads_mime()
    {
        var kate = DesktopApps.Parse("""
            [Desktop Entry]
            Type=Application
            Name=Kate
            Exec=kate -b %U
            MimeType=text/plain;text/x-shellscript;
            [Desktop Action new]
            Exec=kate --new
            """.Split('\n'), "org.kde.kate.desktop");
        Assert.NotNull(kate);
        Assert.Equal("kate -b %U", kate!.Exec);
        Assert.Contains("text/plain", kate.MimeTypes);
        Assert.Null(DesktopApps.Parse("[Desktop Entry]\nName=X\nExec=x\nNoDisplay=true".Split('\n'), "x.desktop"));
        Assert.Null(DesktopApps.Parse("[Desktop Entry]\nName=X\nExec=x\nTryExec=nie-ma-takiego-programu-e3k".Split('\n'), "x.desktop"));
    }

    [Fact]
    public void Lists_text_editors_from_folder_user_first()
    {
        var root = Directory.CreateTempSubdirectory("e3k-apps-").FullName;
        try
        {
            var user = Directory.CreateDirectory(Path.Combine(root, "user")).FullName;
            var sys = Directory.CreateDirectory(Path.Combine(root, "sys")).FullName;
            File.WriteAllText(Path.Combine(sys, "kate.desktop"), "[Desktop Entry]\nType=Application\nName=Kate\nExec=kate %U\nMimeType=text/plain;\n");
            File.WriteAllText(Path.Combine(user, "kate.desktop"), "[Desktop Entry]\nType=Application\nName=Kate (moja)\nExec=kate -n %U\nMimeType=text/plain;\n");
            File.WriteAllText(Path.Combine(sys, "vlc.desktop"), "[Desktop Entry]\nType=Application\nName=VLC\nExec=vlc %U\nMimeType=video/mp4;\n");
            var editors = DesktopApps.TextEditors(DesktopApps.All([user, sys]));
            var only = Assert.Single(editors);
            Assert.Equal("Kate (moja)", only.Name);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("skrypt.SH", ".sh")]
    [InlineData("Makefile", "makefile")]
    public void Editor_key(string name, string key) => Assert.Equal(key, DesktopApps.EditorKey(name));

    [Fact]
    public void WindowKeys_IncludeStartupWMClass()
    {
        // Zgłoszenie użytkownika: Obsidian 1.16 nazwał okno „md.obsidian.Obsidian” i przestało wychodzić na wierzch.
        var obsidian = DesktopApps.Parse("[Desktop Entry]\nName=Obsidian\nExec=/usr/bin/obsidian %U\nStartupWMClass=md.obsidian.Obsidian".Split('\n'), "obsidian.desktop")!;
        Assert.Equal(["obsidian", "md.obsidian.obsidian"], DesktopApps.WindowKeys(obsidian));
        var kate = DesktopApps.Parse("[Desktop Entry]\nName=Kate\nExec=kate -b %U".Split('\n'), "org.kde.kate.desktop")!;
        Assert.Equal(["org.kde.kate", "kate"], DesktopApps.WindowKeys(kate));
    }
}
