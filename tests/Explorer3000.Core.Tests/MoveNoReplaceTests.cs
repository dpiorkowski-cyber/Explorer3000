using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// „Bez nadpisywania” musi być niepodzielne: File.Move w .NET na Linuksie najpierw sprawdza cel, a potem zmienia nazwę,
/// więc dwie operacje naraz (dwa okna, synchronizacja i kopiowanie) trafiały w tę samą nazwę i jeden plik ginął.
/// </summary>
public sealed class MoveNoReplaceTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-move-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string P(string name) => Path.Combine(_root, name);

    /// <summary>Ile rund, w których obie operacje uznały, że zapisały ten sam cel.</summary>
    int Lost(int rounds, Action<string, string> move)
    {
        int lost = 0;
        for (int r = 0; r < rounds; r++)
        {
            string a = P($"a{r}"), b = P($"b{r}"), dest = P($"cel{r}");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            int ok = 0;
            using var start = new Barrier(2);
            Thread Worker(string src)
            {
                var t = new Thread(() =>
                {
                    start.SignalAndWait();
                    try { move(src, dest); Interlocked.Increment(ref ok); }
                    catch (IOException) { }
                });
                t.Start();
                return t;
            }
            var first = Worker(a);
            var second = Worker(b);
            first.Join();
            second.Join();
            Assert.True(ok >= 1);
            if (ok > 1) lost++;
        }
        return lost;
    }

    [Fact]
    public void Two_renames_to_one_name_never_lose_a_file() => Assert.Equal(0, Lost(300, PathUtil.Move));

    [Fact]
    public void Two_moves_to_one_name_never_lose_a_file() =>
        Assert.Equal(0, Lost(300, (from, to) => Assert.True(TreeCopy.TryRename(from, to, overwrite: false))));

    [Fact]
    public void Two_copies_to_one_name_never_lose_a_file() =>
        Assert.Equal(0, Lost(300, (from, to) => FileCopy.CopySafe(from, to, overwrite: false, _ => { }, default)));

    [Fact]
    public void Folder_is_not_moved_over_an_existing_empty_folder()
    {
        Directory.CreateDirectory(P("f"));
        File.WriteAllText(Path.Combine(P("f"), "x"), "x");
        Directory.CreateDirectory(P("pusty"));
        Assert.Throws<IOException>(() => PathUtil.Move(P("f"), P("pusty")));
        Assert.Throws<IOException>(() => TreeCopy.TryRename(P("f"), P("pusty"), overwrite: false));
        Assert.True(File.Exists(Path.Combine(P("f"), "x")));
    }

    [Fact]
    public void Missing_source_and_dangling_link_at_the_target_are_errors()
    {
        Assert.ThrowsAny<IOException>(() => PathUtil.Move(P("nie-ma"), P("cel")));
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(P("a"), "a");
        File.CreateSymbolicLink(P("link"), P("donikąd"));
        Assert.Throws<IOException>(() => PathUtil.Move(P("a"), P("link")));
        Assert.Equal("a", File.ReadAllText(P("a")));
    }
}
