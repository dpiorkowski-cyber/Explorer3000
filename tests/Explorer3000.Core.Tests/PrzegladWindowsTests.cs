using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Błędy znalezione przy przeglądzie okien Windows (audyt 2026-12, „przeglad-windows.md”).</summary>
public sealed class PrzegladWindowsTests
{
    static List<string> Pick(string[] folder, bool caseSensitive, params string[] wanted) =>
        NameMatch.Matching(folder, wanted, n => n, n => "/f/" + n, caseSensitive);

    /// <summary>
    /// SFTP / WSL: zaznaczony był „README”, po sortowaniu i odświeżeniu zaznaczony był też „readme” (Delete brał oba),
    /// a F2 otwierało pole nazwy nad „Readme”.
    /// </summary>
    [Fact]
    public void Zaznaczenie_rozroznia_wielkosc_liter()
    {
        string[] folder = ["Readme", "README", "readme", "inne"];
        foreach (var caseSensitive in new[] { true, false })
        {
            Assert.Equal(["README"], Pick(folder, caseSensitive, "README"));
            Assert.Equal(["readme"], Pick(folder, caseSensitive, "readme"));
            Assert.Equal(["Readme", "readme"], Pick(folder, caseSensitive, "readme", "Readme"));
            Assert.Equal(["README"], Pick(folder, caseSensitive, "/f/README"));
        }
    }

    /// <summary>
    /// Wyniki wyszukiwania: po kliknięciu nagłówka kolumny zaznaczone były wszystkie pliki o nazwie zaznaczonego,
    /// więc Delete zabierał też te z innych folderów.
    /// </summary>
    [Fact]
    public void Po_sciezce_zostaje_jeden_z_plikow_o_tej_samej_nazwie()
    {
        (string Name, string Path)[] results = [("raport.txt", "/a/raport.txt"), ("raport.txt", "/b/raport.txt")];
        foreach (var caseSensitive in new[] { true, false })
            Assert.Equal(["/b/raport.txt"], NameMatch.Matching(results, ["/b/raport.txt"], i => i.Name, i => i.Path, caseSensitive).Select(i => i.Path));
    }

    [Fact]
    public void Na_dysku_bez_rozrozniania_wielkosci_nazwa_z_paska_adresu_trafia()
    {
        Assert.Equal(["Dokumenty"], Pick(["Dokumenty", "inne"], caseSensitive: false, "dokumenty"));
        // Tam, gdzie wielkość liter się liczy, zniknięty plik nie oddaje zaznaczenia sąsiadowi.
        Assert.Empty(Pick(["readme"], caseSensitive: true, "README"));
    }
}

/// <summary>Zmiana wielu nazw: podgląd liczy się po każdym znaku na wątku okna.</summary>
public sealed class BatchRenameSlowPatternTests
{
    /// <summary>Limit 200 ms był na jedną nazwę, więc wyrażenie „(a+)+$” przy 100 plikach zatrzymywało okno na 20 s.</summary>
    [Fact]
    public void Wolne_wyrazenie_nie_zatrzymuje_okna()
    {
        var items = Enumerable.Range(0, 60).Select(i => ($"/nie-ma/{new string('a', 40)}!{i}.txt", false, DateTime.Now)).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var rows = BatchRename.Compute(items, new BatchRenameOptions { Find = "(a+)+$", Replace = "b", Regex = true });
        Assert.True(watch.Elapsed.TotalSeconds < 5, $"{watch.Elapsed}");
        Assert.Equal(60, rows.Count);
        Assert.All(rows, r => Assert.NotNull(r.Error));
    }
}
