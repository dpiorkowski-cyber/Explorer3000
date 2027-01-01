using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Kopie plików otwartych z serwera: zmiany, których nie wysłano, przeżywają ponowne uruchomienie programu i sprzątanie.</summary>
[Collection("SyncState")]
public sealed class RemoteCopiesTests : SyncTestBase, IDisposable
{
    const string Uri = "sftp://jan@nas/dane/umowa.txt";
    readonly string? _cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

    public RemoteCopiesTests() => Environment.SetEnvironmentVariable("XDG_CACHE_HOME", Dir("cache"));

    void IDisposable.Dispose()
    {
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _cache);
        base.Dispose();
    }

    static string Copy(string uri, string text)
    {
        var place = RemoteCopies.PlaceFor(uri, _ => false);
        Directory.CreateDirectory(Path.GetDirectoryName(place)!);
        File.WriteAllText(place, text);
        RemoteCopies.NoteSynced(place, File.GetLastWriteTimeUtc(place), new FileInfo(place).Length);
        return place;
    }

    [Fact]
    public void Copies_are_not_in_tmp_and_only_the_owner_sees_them()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.StartsWith(TempFiles.CacheHome, RemoteCopies.Root);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(RemoteCopies.Root));
    }

    [Fact]
    public void Changes_not_sent_are_not_overwritten()
    {
        if (!OperatingSystem.IsLinux()) return; // na Windows folder tymczasowy jest wspólny dla testów
        var first = Copy(Uri, "z serwera");
        Assert.Equal(first, RemoteCopies.PlaceFor(Uri, _ => false)); // bez zmian: to samo miejsce
        Assert.Null(RemoteCopies.Unsent(Uri, _ => false));

        File.WriteAllText(first, "moje zmiany");
        Assert.Equal(first, RemoteCopies.Unsent(Uri, _ => false));
        var second = Copy(Uri, "z serwera, nowsze");
        Assert.NotEqual(first, second);
        Assert.Equal("umowa.txt", Path.GetFileName(second)); // program otwiera plik pod tą samą nazwą
        Assert.Equal("moje zmiany", File.ReadAllText(first));

        // Otwarty teraz plik innego adresu pod tą samą ścieżką też nie jest nadpisywany.
        Assert.NotEqual(second, RemoteCopies.PlaceFor(Uri, p => p == second));
        Assert.NotEqual(Path.GetDirectoryName(first), Path.GetDirectoryName(RemoteCopies.PlaceFor("sftp://ola@nas/dane/umowa.txt", _ => false)));
    }

    [Fact]
    public void Cleaning_up_leaves_changes_not_sent()
    {
        if (!OperatingSystem.IsLinux()) return;
        string clean = Copy(Uri, "a"), changed = Copy("sftp://jan@nas/dane/b.txt", "b"), fresh = Copy("sftp://jan@nas/inne/c.txt", "c");
        var half = Path.Combine(Path.GetDirectoryName(clean)!, ".e3k-1234abcd.e3k-part");
        File.WriteAllText(half, "połowa");
        var old = DateTime.UtcNow.AddDays(-3);
        foreach (var f in new[] { clean, half }) File.SetLastWriteTimeUtc(f, old);
        RemoteCopies.NoteSynced(clean, old, 1);
        File.WriteAllText(changed, "moje");
        File.SetLastWriteTimeUtc(changed, old);

        RemoteCopies.CleanUp(RemoteCopies.Root, DateTime.UtcNow.AddDays(-2));
        Assert.False(File.Exists(clean) || File.Exists(half));
        Assert.True(File.Exists(changed) && File.Exists(fresh));
        Assert.Equal(changed, RemoteCopies.Unsent("sftp://jan@nas/dane/b.txt", _ => false));

        File.Delete(changed);
        RemoteCopies.CleanUp(RemoteCopies.Root, DateTime.UtcNow.AddDays(1));
        Assert.False(File.Exists(fresh) || Directory.Exists(Path.GetDirectoryName(fresh)));
    }
}
