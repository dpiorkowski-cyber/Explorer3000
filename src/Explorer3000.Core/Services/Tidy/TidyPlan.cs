using System.Text;

namespace Explorer3000.Services;

/// <summary>Jedna operacja planu: wszystko do jednego folderu docelowego albo do kwarantanny.</summary>
/// <param name="Target">Folder docelowy; przy usuwaniu nowy folder w kwarantannie.</param>
public sealed record TidyJob(TidyAction Action, string Target, TransferPlan Plan, int Files, long Size);

/// <summary>Plik usuwany mimo tego, że innej kopii program nie zna (jeden na treść).</summary>
public sealed record TidyLast(string Path, long Size);

/// <summary>
/// Decyzje zamienione na operacje. Powstaje tuż przed wykonaniem i jeszcze raz patrzy na dysk: plik zmieniony od przeglądu
/// zostaje na miejscu, a kopia, dzięki której inny miał zostać usunięty, musi wciąż istnieć.
/// </summary>
public sealed class TidyPlan
{
    readonly TidyIndex _index;
    readonly TidyDecisions _decisions;
    readonly CancellationToken _ct;
    readonly Dictionary<TidyDecision, List<(string Source, string Relative, bool IsDirectory)>> _parts = new();
    readonly Dictionary<TidyDecision, (int Files, long Size)> _sums = new();
    readonly HashSet<TidyFile> _deleted = new();
    readonly List<string> _changed = new();

    TidyPlan(TidyIndex index, TidyDecisions decisions, CancellationToken ct) => (_index, _decisions, _ct) = (index, decisions, ct);

    /// <summary>Najpierw przeniesienia, na końcu kwarantanna.</summary>
    public IReadOnlyList<TidyJob> Jobs { get; private set; } = [];
    /// <summary>Usuwane pliki, po których nie zostanie żadna znana kopia. Bez rozpoznanych śmieci.</summary>
    public IReadOnlyList<TidyLast> LastCopies { get; private set; } = [];
    /// <summary>Pominięte, bo zmieniły się od przeglądu albo już ich nie ma.</summary>
    public IReadOnlyList<string> Changed => _changed;
    /// <summary>Folderu nie wolno zmieniać (obraz dysku): „przenieś” kopiuje, a usuwanie jest niemożliwe.</summary>
    public bool ReadOnlySource { get; private init; }

    /// <summary>Czy z tego folderu da się coś zabrać.</summary>
    public static bool IsReadOnly(string source) => !TreeDelete.CanWriteTo(source);

    public static TidyPlan Prepare(TidyIndex index, TidyDecisions decisions, DateTime now, CancellationToken ct)
    {
        var plan = new TidyPlan(index, decisions, ct) { ReadOnlySource = IsReadOnly(index.Request.Source) };
        foreach (var group in Enum.GetValues<TidyGroup>())
            if (index.Root.Count(group) > 0) plan.Walk(index.Root, group, decisions.Divided(group), Path.DirectorySeparatorChar.ToString(), "");

        var root = index.Root.Node.FullPath;
        var jobs = new List<TidyJob>();
        foreach (var (decision, parts) in plan._parts.OrderBy(p => p.Key.Action))
        {
            if (decision.Action == TidyAction.Delete && plan.ReadOnlySource) continue;
            var target = decision.Action == TidyAction.Delete ? TidyQuarantine.NewBatch(root, now) : PathUtil.Normalize(decision.Target!);
            var (files, size) = plan._sums[decision];
            jobs.Add(new TidyJob(decision.Action, target, plan.Arrange(root, target, parts, isMove: !plan.ReadOnlySource), files, size));
        }
        plan.Jobs = jobs;
        plan.LastCopies = plan.ReadOnlySource ? [] : plan.FindLast();
        return plan;
    }

    // ------------------------------------------------------------------ które pliki

    /// <param name="divided">Foldery z osobnymi decyzjami głębiej: tylko w nich trzeba patrzeć na każdy plik.</param>
    void Walk(TidyFolder folder, TidyGroup group, HashSet<string> divided, string key, string relative)
    {
        _ct.ThrowIfCancellationRequested();
        if (!divided.Contains(key))
        {
            if (_decisions.Of(group, key) is { Action: not TidyAction.Keep } whole) Take(folder, group, relative, whole);
            return;
        }
        for (int i = 0; i < folder.Groups.Length; i++)
            if (folder.Groups[i] == group && _decisions.Of(group, relative + folder.Node.FileList[i].Name) is { Action: not TidyAction.Keep } own)
                TakeFile(folder, i, relative, own);
        foreach (var child in folder.Children)
        {
            var below = relative + child.Node.Name + Path.DirectorySeparatorChar;
            if (child.Count(group) > 0) Walk(child, group, divided, below, below);
        }
    }

    /// <summary>Folder w całości jednym ruchem, jeśli na dysku jest w nim dokładnie to, co widział przegląd; inaczej plik po pliku.</summary>
    void Take(TidyFolder folder, TidyGroup group, string relative, TidyDecision decision)
    {
        _ct.ThrowIfCancellationRequested();
        if (folder != _index.Root && folder.IsWhole(group) && folder.Node.DeniedInside == 0 && Matches(folder))
        {
            Add(decision, folder.Node.FullPath, relative.TrimEnd(Path.DirectorySeparatorChar), true, folder.Count(group), folder.Size(group));
            if (decision.Action == TidyAction.Delete)
                foreach (var f in TidyIndex.Files(folder, group)) _deleted.Add(f);
            return;
        }
        for (int i = 0; i < folder.Groups.Length; i++)
            if (folder.Groups[i] == group) TakeFile(folder, i, relative, decision);
        foreach (var child in folder.Children)
            if (child.Count(group) > 0) Take(child, group, relative + child.Node.Name + Path.DirectorySeparatorChar, decision);
    }

    void TakeFile(TidyFolder folder, int index, string relative, TidyDecision decision)
    {
        var file = folder.Node.FileList[index];
        if (!AsReviewed(file))
        {
            _changed.Add(file.FullPath);
            return;
        }
        Add(decision, file.FullPath, relative + file.Name, false, 1, file.Size);
        if (decision.Action == TidyAction.Delete) _deleted.Add(new TidyFile(folder, index));
    }

    static bool AsReviewed(DiskFile file) => FileStamp.Of(file.FullPath) is { } now && now.Size == file.Size && now.Modified == FileDate.TicksOf(file);

    void Add(TidyDecision decision, string source, string relative, bool isDirectory, int files, long size)
    {
        if (!_parts.TryGetValue(decision, out var parts)) _parts[decision] = parts = new();
        parts.Add((source, relative, isDirectory));
        _sums.TryGetValue(decision, out var sum);
        _sums[decision] = (sum.Files + files, sum.Size + size);
    }

    /// <summary>Nic nie doszło, nie ubyło i nie zmieniło się od przeglądu (także to, czego przegląd nie pokazuje, np. dowiązania).</summary>
    bool Matches(TidyFolder folder)
    {
        try
        {
            var files = folder.Node.FileList.ToDictionary(f => f.Name, StringComparer.Ordinal);
            var folders = folder.Node.Children.ToDictionary(c => c.Name, StringComparer.Ordinal);
            int seen = 0;
            foreach (var e in new DirectoryInfo(folder.Node.FullPath).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                if (e is DirectoryInfo && folders.TryGetValue(e.Name, out var child))
                {
                    // Pusty podfolder nie ma wiersza, ale idzie razem z całością.
                    if (_index.FolderOf(child) is { } inside ? !Matches(inside) : Directory.EnumerateFileSystemEntries(e.FullName).Any()) return false;
                }
                else if (!files.TryGetValue(e.Name, out var file) || !AsReviewed(file)) return false;
                seen++;
            }
            return seen == files.Count + folders.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ------------------------------------------------------------------ operacje

    TransferPlan Arrange(string root, string target, List<(string Source, string Relative, bool IsDirectory)> parts, bool isMove)
    {
        var plan = new TransferPlan { IsMove = isMove, TargetDir = target, IsArranged = true, VerifyCopies = true };
        if (isMove) plan.MountsBefore = MountedDisks.Roots();
        var parents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, relative, isDirectory) in parts)
        {
            _ct.ThrowIfCancellationRequested();
            // Foldery nad plikiem powstają w celu z prawami i datami oryginałów.
            var parent = Path.GetDirectoryName(relative) ?? "";
            for (var p = parent; parents.Add(p); p = Path.GetDirectoryName(p) ?? "")
            {
                var made = p.Length == 0 ? target : Path.Combine(target, p);
                if (!Directory.Exists(made)) plan.NewDirs.Add((p.Length == 0 ? root : Path.Combine(root, p), made));
                if (p.Length == 0) break;
                if (isMove) plan.SourceDirsToRemove.Add(Path.Combine(root, p)); // tylko opróżnione
            }
            Transfer.Add(plan, source, Path.Combine(target, relative), isDirectory, _ct);
        }
        // Kwarantanna ma folder nad sobą, którego jeszcze może nie być.
        if (Path.GetDirectoryName(target) is { } above && PathUtil.IsSameOrInside(above, root) && !Directory.Exists(above)) plan.NewDirs.Add((root, above));
        // W celu leży już plik o tej nazwie: ten sam zostaje, inny dostaje obok nową nazwę. Nic nie jest zastępowane.
        foreach (var step in plan.Steps.Where(s => s.IsConflict))
            step.Choice = step.SourceSize == step.DestSize && Transfer.SameContent(step.Source, step.Dest, _ct) ? ConflictChoice.Skip : ConflictChoice.KeepBoth;
        return plan;
    }

    List<TidyLast> FindLast()
    {
        var last = new List<TidyLast>();
        var known = new Dictionary<Sum256, bool>();
        foreach (var f in _deleted)
        {
            _ct.ThrowIfCancellationRequested();
            if (f.Group == TidyGroup.Junk || f.File.Size == 0) continue;
            if (_index.FindCopies(f) is { } copies)
            {
                if (known.ContainsKey(f.Sum!.Value)) continue; // ta sama treść jest już na liście albo ma kopię
                bool survives = copies.Places.Any(p => p.StillThere()) || copies.Here.Any(h => !_deleted.Contains(h) && AsReviewed(h.File));
                known[f.Sum.Value] = survives;
                if (survives) continue;
            }
            last.Add(new TidyLast(f.Path, f.File.Size));
        }
        return last.OrderByDescending(l => l.Size).ToList();
    }

    // ------------------------------------------------------------------ pytanie

    /// <summary>Pytanie przed wykonaniem; w szczegółach pliki, po których nie zostanie żadna kopia.</summary>
    public (string Text, string? Details) Question()
    {
        var s = new StringBuilder();
        foreach (var job in Jobs)
        {
            var what = $"{job.Files:N0} {L.Pl(job.Files, "plik", "pliki", "plików")} ({Fmt.Size(job.Size)})";
            s.AppendLine(job.Action == TidyAction.Delete ? L.T($"• do kwarantanny: {what}")
                : ReadOnlySource ? L.T($"• skopiuje do {PathUtil.Printable(job.Target)}: {what}") : L.T($"• przeniesie do {PathUtil.Printable(job.Target)}: {what}"));
        }
        if (Jobs.Any(j => j.Action == TidyAction.Delete))
            s.AppendLine().AppendLine(L.T($"Kwarantanna to folder „{TidyQuarantine.FolderName}” w porządkowanym miejscu. Pliki leżą w niej, dopóki jej nie opróżnisz, więc miejsca na dysku na razie nie przybędzie."));
        foreach (var (place, needed, free) in Shortages())
            s.AppendLine().AppendLine(L.T($"Uwaga: na dysku {PathUtil.Printable(place)} jest {Fmt.Size(free)} wolnego, a potrzeba {Fmt.Size(needed)}."));
        if (_changed.Count > 0)
            s.AppendLine().AppendLine(L.T($"Zmieniły się od przeglądu i zostaną na miejscu: {_changed.Count:N0}."));
        if (LastCopies.Count == 0) return (s.ToString().TrimEnd(), null);
        s.AppendLine().AppendLine(L.T($"Uwaga: usuwane są też pliki, których innej kopii program nie zna ({LastCopies.Count:N0}, {Fmt.Size(LastCopies.Sum(l => l.Size))}):"));
        var list = LastCopies.Take(500).Select(l => $"{Fmt.Size(l.Size)}  {PathUtil.Printable(Path.GetRelativePath(_index.Root.Node.FullPath, l.Path))}");
        if (LastCopies.Count > 500) list = list.Append(L.T($"… i {LastCopies.Count - 500:N0} kolejnych"));
        return (s.ToString().TrimEnd(), string.Join('\n', list));
    }

    /// <summary>Dyski, na których nie zmieści się to, co plan na nie kopiuje.</summary>
    List<(string Place, long Needed, long Free)> Shortages()
    {
        var mounts = OperatingSystem.IsWindows() ? null : FileSystems.Mounts();
        var needed = new Dictionary<string, long>(PathUtil.Comparer);
        foreach (var job in Jobs.Where(j => j.Action == TidyAction.Move && !Transfer.IsInstant(j.Plan)))
        {
            var place = mounts == null ? Path.GetPathRoot(job.Target) : FileSystems.MountOf(FsEntry.RealPath(job.Target), mounts)?.MountPoint;
            if (place == null) continue;
            needed.TryGetValue(place, out var sum);
            needed[place] = sum + Transfer.Measure(job.Plan, _ct).Bytes;
        }
        var found = new List<(string, long, long)>();
        foreach (var (place, bytes) in needed)
        {
            try
            {
                var free = new DriveInfo(place).AvailableFreeSpace;
                if (free < bytes) found.Add((place, bytes, free));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return found;
    }

    // ------------------------------------------------------------------ raport

    /// <summary>
    /// Raport z wykonania: co, dokąd i co się nie udało, na końcu lista wszystkich plików i folderów. Zwraca ścieżkę.
    /// </summary>
    public string WriteReport(DateTime now, IReadOnlyList<(TidyJob Job, TransferResult Result)> done)
    {
        var s = new StringBuilder();
        s.AppendLine(L.T("# Raport z porządków")).AppendLine();
        s.AppendLine(L.T($"- Folder: {_index.Root.Node.FullPath}"));
        s.AppendLine(L.T($"- Data: {now:dd.MM.yyyy HH:mm}"));
        if (_index.Request.Places.Count > 0) s.AppendLine(L.T($"- Porównano z: {string.Join(", ", _index.Request.Places)}"));
        s.AppendLine();
        foreach (var (job, result) in done)
        {
            s.AppendLine(job.Action == TidyAction.Delete ? L.T($"## Do kwarantanny: {job.Target}")
                : job.Plan.IsMove ? L.T($"## Przeniesione do: {job.Target}") : L.T($"## Skopiowane do: {job.Target}")).AppendLine();
            s.AppendLine(L.T($"- Zaplanowano: {job.Files} {L.Pl(job.Files, "plik", "pliki", "plików")}, {Fmt.Size(job.Size)}"));
            if (result.Bytes > 0) s.AppendLine(L.T($"- Skopiowano na inny dysk i porównano z oryginałem: {Fmt.Size(result.Bytes)}"));
            if (result.Skipped > 0) s.AppendLine(L.T($"- Były już w celu, oryginał został: {result.Skipped}"));
            if (result.Cancelled) s.AppendLine(L.T("- Przerwano przed końcem."));
            foreach (var e in result.Errors) s.AppendLine(L.T($"- Błąd: {PathUtil.Printable(e)}"));
            s.AppendLine();
        }
        List(L.T("## Pominięte, bo zmieniły się od przeglądu"), _changed);
        List(L.T("## Usunięte bez innej znanej kopii"), LastCopies.Select(l => l.Path));
        foreach (var (job, result) in done)
            List(L.T($"## Lista: {job.Target}"), result.Completed.Where(c => c.RemovedFolders.Count + c.CreatedFolders.Count == 0).Select(c => c.Source));

        var folder = Path.Combine(ConfigService.Dir, "porzadki");
        SafeFile.CreateDirectory(folder);
        var path = Path.Combine(folder, $"raport-{now:yyyy-MM-dd-HHmmss}.md");
        SafeFile.Write(path, Encoding.UTF8.GetBytes(s.ToString()));
        return path;

        void List(string title, IEnumerable<string> paths)
        {
            bool any = false;
            foreach (var p in paths)
            {
                if (!any) s.AppendLine(title).AppendLine();
                any = true;
                s.Append("- ").AppendLine(PathUtil.Printable(p));
            }
            if (any) s.AppendLine();
        }
    }
}
