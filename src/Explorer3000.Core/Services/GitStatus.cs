namespace Explorer3000.Services;

/// <summary>Stan elementu w repozytorium. Kolejność = waga: folder dostaje najwyższy stan z tego, co w nim.</summary>
public enum GitState
{
    Untracked,
    Added,
    Renamed,
    Modified,
    Deleted,
    Conflicted,
}

/// <summary>Stan gita dla jednego folderu.</summary>
/// <param name="Root">Folder główny repozytorium (ten z „.git”).</param>
/// <param name="Branch">Nazwa gałęzi, a bez gałęzi („detached HEAD”) skrót commita.</param>
/// <param name="Entries">Zmienione elementy folderu po nazwie (podfolder ze zmianami ma <see cref="GitState.Modified"/> itp.).</param>
/// <param name="Whole">Cały folder ma ten stan (np. leży w nieśledzonym katalogu).</param>
public sealed record GitFolder(string Root, string Branch, bool Detached, int Ahead, int Behind,
    IReadOnlyDictionary<string, GitState> Entries, GitState? Whole)
{
    public GitState? StateOf(string name) => Entries.TryGetValue(name, out var s) ? s : Whole;
}

/// <summary>
/// Gałąź i stan plików z programu git. Folder może być cudzym repozytorium (pobranym, rozpakowanym), więc jego
/// ustawienia nie mogą uruchomić żadnego programu: bez fsmonitora, hooków, filtrów z jego configu, podmodułów
/// i połączeń z siecią. Wołać w tle - czyta dysk i czeka na proces.
/// </summary>
public static class GitStatus
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    static readonly StringComparer Names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Folder główny repozytorium, w którym leży <paramref name="folder"/>, albo null. Bez uruchamiania gita.</summary>
    public static string? FindRoot(string folder)
    {
        try
        {
            for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            {
                var git = Path.Combine(dir.FullName, ".git");
                if (File.Exists(Path.Combine(git, "HEAD")) || File.Exists(git)) return dir.FullName;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>Gałąź prosto z pliku HEAD (do paska ścieżki, zanim policzy się stan plików). Null, gdy to nie repozytorium.</summary>
    public static (string Branch, bool Detached)? Head(string root)
    {
        try
        {
            var git = Path.Combine(root, ".git");
            if (File.Exists(git))
            {
                // Drzewo robocze albo podmoduł: „gitdir: <ścieżka>”.
                var line = Start(git);
                if (!line.StartsWith("gitdir:", StringComparison.Ordinal)) return null;
                git = Path.GetFullPath(line["gitdir:".Length..].Trim(), root);
            }
            var head = Start(Path.Combine(git, "HEAD"));
            const string Ref = "ref: refs/heads/";
            if (head.StartsWith(Ref, StringComparison.Ordinal)) return (head[Ref.Length..], false);
            return head.Length >= 7 && head.All(char.IsAsciiHexDigit) ? (head[..7], true) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }

        // Tylko zwykły plik i tylko początek: podstawiony potok albo wielki plik nie zawiesi programu.
        static string Start(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > 4096) return "";
            return File.ReadAllText(path).Split('\n')[0].Trim();
        }
    }

    /// <summary>Program git z PATH (tylko pełne ścieżki: plik „git” w bieżącym folderze się nie liczy).</summary>
    public static string? Program { get; } = FindProgram(Environment.GetEnvironmentVariable("PATH"));

    static string? FindProgram(string? path)
    {
        var name = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var dir in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (Path.IsPathFullyQualified(dir) && File.Exists(Path.Combine(dir, name))) return Path.Combine(dir, name);
        return null;
    }

    /// <summary>Stan folderu albo null: to nie repozytorium, nie ma gita, błąd albo nie zdążył w czasie.</summary>
    public static GitFolder? Read(string folder, TimeSpan? timeout = null)
    {
        if (Program is not { } git || FindRoot(folder) is not { } root) return null;
        var limit = timeout ?? DefaultTimeout;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var env = Environment0();
        string[] safe =
        [
            "--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null",
            "-c", "safe.bareRepository=explicit", "-c", "status.submoduleSummary=false", "-C", folder,
        ];

        // Filtry z ustawień samego repozytorium to jego polecenia uruchamiane przez „git status”: wyłączone.
        var list = ProcessCapture.Run(git, [.. safe, "config", "--includes", "--show-scope", "--name-only", "-z", "--get-regexp", "^filter\\."], limit, env);
        if (list is not { Complete: true } || list.ExitCode is not (0 or 1)) return null;
        DisableFilters(env, list.Output);

        var left = limit - clock.Elapsed;
        if (left <= TimeSpan.Zero) return null;
        var status = ProcessCapture.Run(git,
            [.. safe, "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=normal", "--ignore-submodules=all", "--", "."], left, env);
        if (status is not { Succeeded: true }) return null;
        var prefix = Path.GetRelativePath(root, folder).Replace('\\', '/');
        return Parse(status.Output, root, prefix == "." ? "" : prefix + "/");
    }

    static Dictionary<string, string> Environment0()
    {
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "none", // częściowy klon dociągałby brakujące obiekty poleceniem z ustawień repozytorium
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_OPTIONAL_LOCKS"] = "0",
        };
        // Zmienne z otoczenia programu nie mogą skierować gita na inne repozytorium.
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE", "GIT_CONFIG_PARAMETERS" })
            if (System.Environment.GetEnvironmentVariable(name) != null) env[name] = null!; // null = usuń
        return env;
    }

    /// <summary>
    /// Przez GIT_CONFIG_KEY_n zamiast „-c”: nazwa filtra może mieć w sobie „=”, a „-c” uciąłby ją w tym miejscu.
    /// </summary>
    static void DisableFilters(Dictionary<string, string> env, string scoped)
    {
        var parts = scoped.Split('\0');
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            if (parts[i] is not ("local" or "worktree")) continue;
            var key = parts[i + 1];
            int last = key.LastIndexOf('.');
            if (last > "filter.".Length) names.Add(key["filter.".Length..last]);
        }
        int n = 0;
        foreach (var name in names)
            foreach (var (setting, value) in new[] { ("clean", ""), ("smudge", ""), ("process", ""), ("required", "false") })
            {
                env[$"GIT_CONFIG_KEY_{n}"] = $"filter.{name}.{setting}";
                env[$"GIT_CONFIG_VALUE_{n}"] = value;
                n++;
            }
        env["GIT_CONFIG_COUNT"] = n.ToString();
    }

    internal static GitFolder Parse(string output, string root, string prefix)
    {
        string branch = "", oid = "";
        bool detached = false;
        int ahead = 0, behind = 0;
        GitState? whole = null;
        var entries = new Dictionary<string, GitState>(Names);
        var records = output.Split('\0');
        for (int i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.Length < 2) continue;
            switch (r[0])
            {
                case '#':
                    var head = r.Split(' ');
                    if (head is [_, "branch.oid", var o]) oid = o;
                    else if (head is [_, "branch.head", ..]) branch = r["# branch.head ".Length..];
                    else if (head is [_, "branch.ab", var a, var b])
                    {
                        int.TryParse(a.TrimStart('+'), out ahead);
                        int.TryParse(b.TrimStart('-'), out behind);
                    }
                    break;
                case '1' when r.Split(' ', 9) is { Length: 9 } f:
                    Add(f[8], Change(f[1]));
                    break;
                case '2' when r.Split(' ', 10) is { Length: 10 } f:
                    Add(f[9], Change(f[1]));
                    i++; // następny rekord to poprzednia nazwa
                    break;
                case 'u' when r.Split(' ', 11) is { Length: 11 } f:
                    Add(f[10], GitState.Conflicted);
                    break;
                case '?':
                    Add(r[2..], GitState.Untracked);
                    break;
            }
        }
        if (branch == "(detached)")
        {
            detached = true;
            branch = oid.Length >= 7 ? oid[..7] : oid;
        }
        return new GitFolder(root, branch, detached, ahead, behind, entries, whole);

        void Add(string path, GitState state)
        {
            // Nieśledzony katalog nad folderem (albo sam folder) git podaje jako jeden wpis „katalog/”.
            if (path.EndsWith('/') && prefix.StartsWith(path, StringComparison.Ordinal))
            {
                whole = state;
                return;
            }
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return;
            var rest = path[prefix.Length..];
            int slash = rest.IndexOf('/');
            var name = slash < 0 ? rest : rest[..slash];
            if (name.Length == 0) return;
            // Zmiana w głębi podfolderu: sam podfolder jest „zmieniony”, nie „usunięty”.
            if (slash >= 0 && slash < rest.Length - 1 && state is GitState.Deleted or GitState.Renamed) state = GitState.Modified;
            if (!entries.TryGetValue(name, out var old) || state > old) entries[name] = state;
        }

        static GitState Change(string xy)
        {
            char index = xy[0], tree = xy.Length > 1 ? xy[1] : '.';
            return (tree != '.' ? tree : index) switch
            {
                'A' or 'C' => GitState.Added,
                'R' => GitState.Renamed,
                'D' => GitState.Deleted,
                _ => GitState.Modified,
            };
        }
    }
}
