using Explorer3000.Models;
using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Zdania w oknach, wspólne dla Windows i Linuksa: co program przyjął przy połączeniu i jaki jest wynik porównania.</summary>
public class WindowTextsTests
{
    [Fact]
    public void Connection_says_what_it_assumed()
    {
        Assert.Equal("port 22 · logowanie automatyczne · folder domowy · klucze z ~/.ssh", MethodText.Files(RemoteProtocol.Sftp, "", 22, RemoteAuth.Auto, "", "", null));
        Assert.Equal("nazwa „nas” · port 2222 · logowanie kluczem · folder /dane · klucz id_nas", MethodText.Files(RemoteProtocol.Sftp, "nas", 2222, RemoteAuth.Key, "/dane", "", "/home/jan/.ssh/id_nas"));
        Assert.Equal("port 443 · logowanie hasłem · główny folder serwera", MethodText.Files(RemoteProtocol.WebDav, "", 443, RemoteAuth.Password, "", "id_nas", null));
        Assert.Equal("port 22 · logowanie hasłem", MethodText.Ssh("", 22, password: true, "/home/jan/.ssh/id_nas"));
        Assert.Equal("podaj program", MethodText.Other("", 0, ""));
        Assert.Equal("własna nazwa", MethodText.Other("", 0));
        Assert.Equal("jan (z hosta)", MethodText.UserHint(HostMethodKind.Files, "jan"));
    }

    [Theory]
    [InlineData("abc", "abcd", "Pliki się różnią: prawy jest większy o 1 B.")]
    [InlineData("abcd", "abc", "Pliki się różnią: lewy jest większy o 1 B.")]
    [InlineData("abc", "abd", "Pliki się różnią: inna zawartość (ten sam rozmiar).")]
    [InlineData("abc", "abc", "Pliki są takie same (ta sama zawartość).")]
    public void Two_files_get_one_sentence(string left, string right, string expected)
    {
        var dir = Directory.CreateTempSubdirectory("e3k-porownaj-");
        try
        {
            string a = Path.Combine(dir.FullName, "a"), b = Path.Combine(dir.FullName, "b");
            File.WriteAllText(a, left);
            File.WriteAllText(b, right);
            var result = FolderCompare.Compare(a, b);
            Assert.Equal(expected, FolderCompare.Verdict(result));
            File.Delete(b);
            Assert.Contains("Nie ma już pliku „b”", Assert.Throws<FileNotFoundException>(() => FolderCompare.Compare(a, b)).Message);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Only_one_side_says_how_much_it_takes()
    {
        CompareRow[] rows =
        [
            new() { Relative = "a", State = CompareState.OnlyLeft, LeftSize = 5 }, new() { Relative = "b", State = CompareState.OnlyRight, RightSize = 7 },
            new() { Relative = "c", State = CompareState.Different, LeftSize = 100, RightSize = 200 },
        ];
        Assert.Equal(5, FolderCompare.Bytes(rows, FolderCompare.Filter.OnlyLeft));
        Assert.Equal(7, FolderCompare.Bytes(rows, FolderCompare.Filter.OnlyRight));
        Assert.Null(FolderCompare.Bytes(rows, FolderCompare.Filter.Different));
    }
}
