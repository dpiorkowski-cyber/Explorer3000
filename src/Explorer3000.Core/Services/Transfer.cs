using System.IO;

namespace Explorer3000.Services;

public enum ConflictChoice { Replace, Skip, KeepBoth }

public sealed class TransferStep
{
    public required string Source { get; init; }
    public required string Dest { get; init; }

    /// <summary>Cały folder jednym ruchem (przeniesienie albo kopia drzewa).</summary>
    public bool IsDirectory { get; init; }

    /// <summary>W celu jest już plik o tej nazwie - pytamy użytkownika.</summary>
    public bool IsConflict { get; init; }

    /// <summary>Kolizja, o którą nie ma sensu pytać (np. kopia w tym samym folderze) - zawsze "Zachowaj oba".</summary>
    public bool AutoKeepBoth { get; init; }

    public ConflictChoice Choice { get; set; } = ConflictChoice.Replace;

    public DateTime SourceModified { get; init; }
    public long SourceSize { get; init; }
    public DateTime DestModified { get; init; }
    public long DestSize { get; init; }
}

public sealed class TransferPlan
{
    public bool IsMove { get; init; }
    public required string TargetDir { get; init; }
    public List<string> DirsToCreate { get; } = new();
    public List<TransferStep> Steps { get; } = new();
    public List<string> SourceDirsToRemove { get; } = new();
}

public sealed record TransferResult(int Done, int Skipped, List<string> Errors);

public static class Transfer
{
    public static TransferPlan Plan(IEnumerable<string> sources, string targetDir, bool isMove, CancellationToken ct)
    {
        targetDir = PathUtil.Normalize(targetDir);
        var plan = new TransferPlan { IsMove = isMove, TargetDir = targetDir };
        string verb = isMove ? "przenieść" : "skopiować";

        foreach (var raw in sources)
        {
            ct.ThrowIfCancellationRequested();
            var src = PathUtil.Normalize(raw);
            if (!PathUtil.Exists(src)) continue;

            var name = Path.GetFileName(src);
            if (string.IsNullOrEmpty(name))
                throw new InvalidOperationException($"Nie można {verb} całego dysku ({src}).");

            bool isDir = Directory.Exists(src);
            var dest = Path.Combine(targetDir, name);

            // Ten sam folder: przeniesienie nic nie robi, kopia dostaje nową nazwę.
            if (PathUtil.SamePath(Path.GetDirectoryName(src), targetDir))
            {
                if (!isMove)
                    plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = isDir, AutoKeepBoth = true });
                continue;
            }

            if (isDir)
            {
                if (PathUtil.IsSameOrInside(targetDir, src))
                    throw new InvalidOperationException($"Nie można {verb} folderu „{name}” do jego własnego podfolderu.");

                if (File.Exists(dest))
                {
                    plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true, AutoKeepBoth = true });
                    continue;
                }
                if (!Directory.Exists(dest))
                {
                    // Brak kolizji: cały folder jednym ruchem (szybko, zwłaszcza na tym samym dysku).
                    plan.Steps.Add(new TransferStep { Source = src, Dest = dest, IsDirectory = true });
                    continue;
                }
                // Folder o tej nazwie już jest: scalamy zawartość, konflikty na poziomie plików.
                Expand(plan, src, dest, ct, 0);
            }
            else
            {
                AddFile(plan, src, dest);
            }
        }
        return plan;
    }

    static void Expand(TransferPlan plan, string srcDir, string destDir, CancellationToken ct, int depth)
    {
        if (depth > 64) throw new IOException("Zbyt głęboka struktura folderów.");
        plan.DirsToCreate.Add(destDir);
        if (plan.IsMove) plan.SourceDirsToRemove.Add(srcDir);

        var opts = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var f in Directory.EnumerateFiles(srcDir, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            AddFile(plan, f, Path.Combine(destDir, Path.GetFileName(f)));
        }
        foreach (var d in Directory.EnumerateDirectories(srcDir, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            var dd = Path.Combine(destDir, Path.GetFileName(d));
            if (File.Exists(dd))
                plan.Steps.Add(new TransferStep { Source = d, Dest = dd, IsDirectory = true, AutoKeepBoth = true });
            else if (!Directory.Exists(dd))
                plan.Steps.Add(new TransferStep { Source = d, Dest = dd, IsDirectory = true });
            else
                Expand(plan, d, dd, ct, depth + 1);
        }
    }

    static void AddFile(TransferPlan plan, string src, string dest)
    {
        if (Directory.Exists(dest))
        {
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest, AutoKeepBoth = true });
            return;
        }
        if (!File.Exists(dest))
        {
            plan.Steps.Add(new TransferStep { Source = src, Dest = dest });
            return;
        }

        var s = new FileInfo(src);
        var d = new FileInfo(dest);
        plan.Steps.Add(new TransferStep
        {
            Source = src,
            Dest = dest,
            IsConflict = true,
            SourceModified = s.LastWriteTime,
            SourceSize = s.Length,
            DestModified = d.LastWriteTime,
            DestSize = d.Length,
            // Domyślnie: zastąp tylko jeśli przenoszony plik jest nowszy.
            Choice = s.LastWriteTimeUtc > d.LastWriteTimeUtc ? ConflictChoice.Replace : ConflictChoice.Skip,
        });
    }

    public static TransferResult Execute(TransferPlan plan, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var errors = new List<string>();
        int done = 0, skipped = 0, total = plan.Steps.Count;

        foreach (var d in plan.DirsToCreate)
        {
            try { Directory.CreateDirectory(d); }
            catch (Exception ex) { errors.Add($"{Path.GetFileName(d)}: {ex.Message}"); }
        }

        foreach (var s in plan.Steps)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                if (s.IsConflict && s.Choice == ConflictChoice.Skip)
                {
                    skipped++;
                    continue;
                }

                var dest = s.Dest;
                bool overwrite = false;
                if (s.AutoKeepBoth || (s.IsConflict && s.Choice == ConflictChoice.KeepBoth))
                    dest = PathUtil.UniqueName(dest, s.IsDirectory);
                else if (s.IsConflict)
                    overwrite = true;

                if (s.IsDirectory)
                {
                    if (plan.IsMove) MoveDirectory(s.Source, dest, ct);
                    else CopyDirectory(s.Source, dest, ct, 0);
                }
                else if (plan.IsMove)
                {
                    File.Move(s.Source, dest, overwrite);
                }
                else
                {
                    File.Copy(s.Source, dest, overwrite);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(s.Source)}: {ex.Message}");
            }
            finally
            {
                done++;
                if (done % 10 == 0 || done == total) progress?.Report((done, total));
            }
        }

        // Po scaleniu folderów: usuń puste foldery źródłowe (od najgłębszych).
        if (plan.IsMove)
        {
            foreach (var d in plan.SourceDirsToRemove.OrderByDescending(x => x.Length))
            {
                try
                {
                    if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
                        Directory.Delete(d);
                }
                catch { }
            }
        }

        return new TransferResult(done - skipped - errors.Count, skipped, errors);
    }

    static void MoveDirectory(string src, string dest, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows() && !PathUtil.SameVolume(src, dest))
        {
            // Między dyskami: kopia + usunięcie źródła.
            CopyDirectory(src, dest, ct, 0);
            Directory.Delete(src, recursive: true);
            return;
        }
        try
        {
            Directory.Move(src, dest);
        }
        catch (IOException) when (!OperatingSystem.IsWindows() && Directory.Exists(src) && !Directory.Exists(dest))
        {
            // Linux: inny punkt montowania (rename zwraca EXDEV) - kopia + usunięcie źródła.
            CopyDirectory(src, dest, ct, 0);
            Directory.Delete(src, recursive: true);
        }
    }

    static void CopyDirectory(string src, string dest, CancellationToken ct, int depth)
    {
        if (depth > 64) throw new IOException("Zbyt głęboka struktura folderów.");
        Directory.CreateDirectory(dest);
        var opts = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var f in Directory.EnumerateFiles(src, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: false);
        }
        foreach (var d in Directory.EnumerateDirectories(src, "*", opts))
            CopyDirectory(d, Path.Combine(dest, Path.GetFileName(d)), ct, depth + 1);
    }
}
