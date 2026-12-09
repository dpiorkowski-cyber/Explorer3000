using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;

namespace Explorer3000.Services;

/// <summary>
/// Usuwanie z możliwością cofnięcia.
///
/// Delete nie wysyła plików od razu do Kosza (z Kosza nie da się ich wiarygodnie przywrócić programowo).
/// Zamiast tego przenosi je do ukrytego folderu ".e3000-kosz" obok (to tylko zmiana nazwy, więc działa
/// natychmiast). Przez UndoWindow można je cofnąć. Potem, przy następnym usuwaniu albo przy zamykaniu
/// aplikacji wracają na miejsce i trafiają do prawdziwego Kosza Windows, z poprawną "oryginalną lokalizacją".
/// </summary>
public sealed class DeleteService
{
    public static DeleteService Instance { get; } = new();

    public const string StagingName = ".e3000-kosz";
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(60);

    sealed record Staged(string OriginalPath, string StagedPath);

    List<Staged>? _batch;
    readonly DispatcherTimer _timer;

    static string PendingFile => Path.Combine(ConfigService.Dir, "pending-delete.json");

    DeleteService()
    {
        _timer = new DispatcherTimer { Interval = UndoWindow };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _ = CommitAsync();
        };
    }

    public bool CanUndo => _batch != null;

    /// <summary>Dyski lokalne mają Kosz; sieciowe i wymienne zwykle nie.</summary>
    public static bool HasRecycleBin(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch
        {
            return false;
        }
    }

    public (int Ok, List<string> Errors) Stage(IReadOnlyList<string> paths)
    {
        _ = CommitAsync(); // poprzednia partia idzie do Kosza, cofnąć można tylko ostatnie usunięcie

        var batch = new List<Staged>();
        var errors = new List<string>();
        foreach (var raw in paths)
        {
            try
            {
                var p = PathUtil.Normalize(raw);
                var dir = Path.GetDirectoryName(p)
                          ?? throw new IOException("Nie można usunąć katalogu głównego dysku.");
                var staging = Directory.CreateDirectory(Path.Combine(dir, StagingName));
                staging.Attributes |= FileAttributes.Hidden;
                var target = Path.Combine(staging.FullName, Guid.NewGuid().ToString("N")[..8] + "_" + Path.GetFileName(p));
                PathUtil.Move(p, target);
                batch.Add(new Staged(p, target));
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(raw)}: {ex.Message}");
            }
        }

        if (batch.Count > 0)
        {
            _batch = batch;
            SavePending(batch);
            _timer.Stop();
            _timer.Start();
        }
        return (batch.Count, errors);
    }

    public (int Ok, List<string> Errors) Undo()
    {
        var batch = _batch;
        var errors = new List<string>();
        if (batch == null) return (0, errors);
        _batch = null;
        _timer.Stop();
        ClearPending();

        int ok = 0;
        foreach (var s in batch)
        {
            try
            {
                var dest = PathUtil.Exists(s.OriginalPath)
                    ? PathUtil.UniqueName(s.OriginalPath, Directory.Exists(s.StagedPath))
                    : s.OriginalPath;
                PathUtil.Move(s.StagedPath, dest);
                ok++;
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(s.OriginalPath)}: {ex.Message}");
            }
        }
        CleanupStagingDirs(batch);
        return (ok, errors);
    }

    public Task CommitAsync()
    {
        var batch = _batch;
        if (batch == null) return Task.CompletedTask;
        _batch = null;
        _timer.Stop();
        ClearPending();
        return RunSta(() => CommitBatch(batch));
    }

    /// <summary>Wywoływane przy zamykaniu aplikacji.</summary>
    public void CommitNow()
    {
        try { CommitAsync().Wait(); } catch { }
    }

    public void CommitLeftoversFromPreviousRun()
    {
        try
        {
            if (!File.Exists(PendingFile)) return;
            var leftovers = JsonSerializer.Deserialize<List<Staged>>(File.ReadAllText(PendingFile));
            ClearPending();
            if (leftovers is { Count: > 0 })
                RunSta(() => CommitBatch(leftovers)).Wait();
        }
        catch { }
    }

    /// <summary>Trwałe usunięcie (Shift+Delete albo dysk bez Kosza). Zwraca listę błędów.</summary>
    public static List<string> DeletePermanently(IReadOnlyList<string> paths)
    {
        var errors = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                {
                    // Zdejmij "tylko do odczytu", nie wchodząc w junctiony/symlinki.
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                    foreach (var f in Directory.EnumerateFiles(p, "*", opts))
                        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                    Directory.Delete(p, recursive: true);
                }
                else if (File.Exists(p))
                {
                    File.SetAttributes(p, FileAttributes.Normal);
                    File.Delete(p);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(p)}: {ex.Message}");
            }
        }
        return errors;
    }

    // ------------------------------------------------------------------

    static void CommitBatch(List<Staged> batch)
    {
        var toRecycle = new List<string>();
        foreach (var s in batch)
        {
            if (!PathUtil.Exists(s.StagedPath)) continue;
            var path = s.StagedPath;
            // Wróć na oryginalne miejsce, żeby "Przywróć" w Koszu Windows działało jak należy.
            if (!PathUtil.Exists(s.OriginalPath) && Directory.Exists(Path.GetDirectoryName(s.OriginalPath)))
            {
                try
                {
                    PathUtil.Move(s.StagedPath, s.OriginalPath);
                    path = s.OriginalPath;
                }
                catch { }
            }
            toRecycle.Add(path);
        }

        if (toRecycle.Count > 0)
        {
            var op = new NativeMethods.SHFILEOPSTRUCT
            {
                wFunc = NativeMethods.FO_DELETE,
                pFrom = string.Join("\0", toRecycle) + "\0\0",
                fFlags = (ushort)(NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION |
                                  NativeMethods.FOF_SILENT | NativeMethods.FOF_WANTNUKEWARNING),
            };
            NativeMethods.SHFileOperation(ref op);
        }
        CleanupStagingDirs(batch);
    }

    static void CleanupStagingDirs(IEnumerable<Staged> batch)
    {
        foreach (var dir in batch.Select(s => Path.GetDirectoryName(s.StagedPath)).Distinct())
        {
            try
            {
                if (dir != null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch { }
        }
    }

    static Task RunSta(Action action)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try { action(); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    static void SavePending(List<Staged> batch)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.Dir);
            File.WriteAllText(PendingFile, JsonSerializer.Serialize(batch));
        }
        catch { }
    }

    static void ClearPending()
    {
        try { if (File.Exists(PendingFile)) File.Delete(PendingFile); } catch { }
    }
}
