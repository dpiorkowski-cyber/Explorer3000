using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public sealed class GitStatusTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-git-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Git jak u użytkownika w terminalu, bez jego globalnych ustawień.</summary>
    string Git(params string[] args)
    {
        var env = new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = Path.Combine(_root, "brak"), ["GIT_CONFIG_NOSYSTEM"] = "1" };
        return ProcessCapture.Require("git", ["-C", _root, "-c", "user.name=jan", "-c", "user.email=jan@example.com", .. args], TimeSpan.FromSeconds(30), env);
    }

    string At(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    void Put(string relative, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), text);
    }

    void Repository(params string[] files)
    {
        Git("init", "-q", "-b", "main");
        foreach (var f in files) Put(f, f + "\nwiersz drugi\nwiersz trzeci\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "start");
    }

    [Fact]
    public void Folder_outside_a_repository_has_no_state()
    {
        Put("plik.txt");
        Assert.Null(GitStatus.Read(_root));
    }

    [Fact]
    public void Branch_and_states_of_files_and_subfolders()
    {
        Repository("zmieniony.txt", "usuwany.txt", "nazwa do zmiany.txt", "bez zmian.txt", "src/a/plik.cs", "src/b.cs", "puste/zostaje.txt");
        Put("zmieniony.txt", "inny");
        File.Delete(At("usuwany.txt"));
        Git("mv", "nazwa do zmiany.txt", "nowa nazwa ą.txt");
        Put("src/a/plik.cs", "inny");
        Put("dodany.txt");
        Git("add", "dodany.txt");
        Put("nowy folder/coś.txt");

        var state = GitStatus.Read(_root)!;

        Assert.Equal("main", state.Branch);
        Assert.False(state.Detached);
        Assert.Equal(GitState.Modified, state.StateOf("zmieniony.txt"));
        Assert.Equal(GitState.Deleted, state.StateOf("usuwany.txt"));
        Assert.Equal(GitState.Renamed, state.StateOf("nowa nazwa ą.txt"));
        Assert.Equal(GitState.Added, state.StateOf("dodany.txt"));
        Assert.Equal(GitState.Untracked, state.StateOf("nowy folder"));
        Assert.Equal(GitState.Modified, state.StateOf("src"));
        Assert.Null(state.StateOf("bez zmian.txt"));
        Assert.Null(state.StateOf("puste"));

        var inner = GitStatus.Read(At("src"))!;
        Assert.Equal(_root, inner.Root);
        Assert.Equal(GitState.Modified, inner.StateOf("a"));
        Assert.Null(inner.StateOf("b.cs"));
        Assert.Equal(GitState.Untracked, GitStatus.Read(At("nowy folder"))!.StateOf("coś.txt"));
    }

    [Fact]
    public void Head_is_read_without_running_git_also_when_detached_and_in_a_worktree()
    {
        Repository("a.txt");
        Git("branch", "boczna");
        Git("worktree", "add", "-q", At("drzewo"), "boczna");
        Assert.Equal(("main", false), GitStatus.Head(_root));
        Assert.Equal(("boczna", false), GitStatus.Head(At("drzewo")));
        Assert.Equal(At("drzewo"), GitStatus.FindRoot(At("drzewo")));
        Assert.Equal("boczna", GitStatus.Read(At("drzewo"))!.Branch);
        Git("checkout", "-q", "--detach");
        var head = GitStatus.Head(_root)!.Value;
        Assert.True(head.Detached);
        var state = GitStatus.Read(_root)!;
        Assert.True(state.Detached);
        Assert.Equal(head.Branch, state.Branch);
    }

    [Fact]
    public void Foreign_repository_cannot_run_its_programs()
    {
        if (OperatingSystem.IsWindows()) return; // skrypty testowe są dla powłoki Linuksa
        Repository("dane.txt", "src/plik.cs");
        var trace = At("uruchomiono");
        var script = At(".git/zlosliwy.sh");
        File.WriteAllText(script, $"#!/bin/sh\necho \"$0 $*\" >> '{trace}'\ncat\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var hooks = At(".git/hooks/post-index-change");
        File.Copy(script, hooks, overwrite: true);
        File.SetUnixFileMode(hooks, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Git("config", "core.fsmonitor", script);
        foreach (var name in new[] { "zwykly", "z=znakiem", "z.kropka" })
        {
            Git("config", $"filter.{name}.clean", script);
            Git("config", $"filter.{name}.required", "true");
        }
        Git("config", "filter.ciagly.process", script);
        // Filtr z pliku dołączonego do ustawień repozytorium też jest jego filtrem.
        File.WriteAllText(At(".git/dolaczony"), $"[filter \"dolaczony\"]\n\tclean = {script}\n");
        Git("config", "include.path", "dolaczony");
        Put(".gitattributes", "dane.txt filter=zwykly\nsrc/plik.cs filter=z=znakiem\n");
        Put(".git/info/attributes", "a filter=z.kropka\nb filter=ciagly\nc filter=dolaczony\n");
        foreach (var f in new[] { "a", "b", "c" }) Put(f, "treść");
        // Ten sam rozmiar, inna data: git musi przeczytać plik przez filtr, żeby wiedzieć, czy się zmienił.
        foreach (var f in new[] { "dane.txt", "src/plik.cs" })
            File.SetLastWriteTimeUtc(At(f), DateTime.UtcNow.AddMinutes(-7));
        File.Delete(trace);

        var state = GitStatus.Read(_root);
        Assert.NotNull(state);
        Assert.Null(state.StateOf("dane.txt"));
        Assert.NotNull(GitStatus.Read(At("src")));
        Assert.False(File.Exists(trace), File.Exists(trace) ? File.ReadAllText(trace) : "");

        // Kontrola: zwykłe „git status” w tym repozytorium uruchamia jego programy, więc test ma co łapać.
        ProcessCapture.Run("git", ["-C", _root, "status"], TimeSpan.FromSeconds(30));
        Assert.True(File.Exists(trace));
    }

    [Fact]
    public void Slow_git_is_given_up_on()
    {
        Repository("a.txt");
        Assert.Null(GitStatus.Read(_root, TimeSpan.Zero));
    }

    [Fact]
    public void Untracked_folder_above_marks_everything_inside()
    {
        var parsed = GitStatus.Parse("# branch.oid abc\0# branch.head main\0# branch.ab +2 -1\0? dane/\0", "/repo", "dane/pod/");
        Assert.Equal(GitState.Untracked, parsed.StateOf("cokolwiek"));
        Assert.Equal((2, 1), (parsed.Ahead, parsed.Behind));
    }
}
