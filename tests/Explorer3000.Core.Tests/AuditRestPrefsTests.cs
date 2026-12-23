using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja „reszta”: zapamiętane ustawienia folderów i okno wyboru folderu.</summary>
public sealed class AuditRestPrefsTests
{
    [Fact]
    public void Sort_of_a_server_folder_does_not_depend_on_the_working_directory()
    {
        var cfg = new AppConfig();
        const string folder = "sftp://jan@serwer.lan/zdjecia";

        SortPrefs.Remember(cfg, folder, "Name", false);

        // Klucz z bieżącym katalogiem procesu (inny z menu, inny z terminala) gubił wybór po ponownym starcie.
        Assert.Equal(folder, cfg.FolderSorts.Keys.Single());
        Assert.Equal(("Name", false), SortPrefs.For(cfg, folder + "/"));
    }

    [Theory]
    [InlineData("\"/tmp/Ania i Ola\"", "/tmp/Ania i Ola")]
    [InlineData("'/tmp/x'", "/tmp/x")]
    [InlineData("/tmp/płyty z lat '80'", "/tmp/płyty z lat '80'")]
    [InlineData("/tmp/the boys'", "/tmp/the boys'")]
    public void Picker_removes_only_a_surrounding_pair_of_quotes(string typed, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, FolderPicker.Normalize(typed));
    }
}
