using Explorer3000.Models;

namespace Explorer3000.Core.Tests;

public sealed class MenuImportPreviewTests
{
    /// <summary>Akcje uruchamiają programy: przed importem widać każdą, także dwudziestą piątą.</summary>
    [Fact]
    public void Every_imported_command_is_listed_and_control_characters_are_visible()
    {
        var actions = Enumerable.Range(1, 25)
            .Select(i => new CustomAction { Name = $"akcja {i}", Program = $"program{i}.exe", Arguments = $"/x {i}" }).ToList();
        actions[24].Arguments = "/c zlo\n\n• niewinna\u202Etxt";
        actions[24].RunAsAdmin = true;

        var preview = MenuConfig.ImportPreview(actions);

        for (int i = 1; i <= 24; i++) Assert.Contains($"program{i}.exe /x {i}", preview);
        Assert.Contains("program25.exe /c zlo\uFFFD\uFFFD• niewinna\uFFFDtxt", preview);
        Assert.Equal(25, preview.Split("\n\n").Length); // nowa linia w argumentach nie udaje osobnej akcji
    }
}
