using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Ustawienie domyślnego menedżera plików: błąd xdg-mime ma dotrzeć do użytkownika.</summary>
public sealed class XdgMimeTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-xdg-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    string Tool(string body)
    {
        var path = Path.Combine(_dir, "xdg-mime-" + Guid.NewGuid().ToString("N")[..6]);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [Fact]
    public void A_failing_tool_is_reported_with_its_message()
    {
        if (OperatingSystem.IsWindows()) return;
        var tool = Tool("echo 'xdg-mime: application argument missing' >&2; exit 3");
        var ex = Assert.Throws<InvalidOperationException>(() => MimeAssociations.SetSystemDefault("inode/directory", "explorer3000.desktop", tool));
        Assert.Contains("3", ex.Message);
        Assert.Contains("application argument missing", ex.Message);
    }

    [Fact]
    public void A_successful_tool_gets_the_program_and_the_type()
    {
        if (OperatingSystem.IsWindows()) return;
        var log = Path.Combine(_dir, "argumenty");
        MimeAssociations.SetSystemDefault("inode/directory", "explorer3000.desktop",
            Tool($"if [ \"$1\" = query ]; then echo explorer3000.desktop; else echo \"$@\" > '{log}'; fi"));
        Assert.Equal("default explorer3000.desktop inode/directory\n", File.ReadAllText(log));
    }

    [Fact]
    public void Success_without_an_effect_is_reported_too()
    {
        if (OperatingSystem.IsWindows()) return;
        // Tak zachowuje się prawdziwy xdg-mime przy mimeapps.list bez prawa zapisu: kod 0, stary wpis.
        var tool = Tool("if [ \"$1\" = query ]; then echo org.kde.dolphin.desktop; fi");
        var ex = Assert.Throws<InvalidOperationException>(() => MimeAssociations.SetSystemDefault("inode/directory", "explorer3000.desktop", tool));
        Assert.Contains("org.kde.dolphin.desktop", ex.Message);
        // Przywracanie: wystarczy, że domyślny to już nie my.
        MimeAssociations.SetSystemDefault("inode/directory", "nemo.desktop", tool, now => now != "explorer3000.desktop");
    }

    [Fact]
    public void An_unfinished_check_is_not_reported_as_a_failure()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Zmiana się udała, ale wyniku sprawdzenia nie da się doczytać (trzyma go proces w tle).
        MimeAssociations.SetSystemDefault("inode/directory", "explorer3000.desktop", Tool("if [ \"$1\" = query ]; then sleep 4 & fi"));
    }

    [Fact]
    public void A_missing_tool_is_reported() =>
        Assert.Throws<InvalidOperationException>(() => MimeAssociations.SetSystemDefault("inode/directory", "a.desktop", Path.Combine(_dir, "nie-ma")));
}
