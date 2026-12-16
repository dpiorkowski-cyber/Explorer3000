using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;

namespace Explorer3000.Services;

/// <summary>
/// Usuwanie z możliwością cofnięcia.
///
/// Delete nie wysyła plików od razu do Kosza, tylko przenosi je do ukrytego folderu ".e3000-kosz" obok
/// (to tylko zmiana nazwy, więc działa natychmiast i cofa się bez śladu). Po UndoWindow, przy następnym
/// usuwaniu albo przy zamykaniu aplikacji wracają na miejsce i trafiają do prawdziwego Kosza Windows,
/// z poprawną "oryginalną lokalizacją". Cofnięcie po tym czasie przywraca je z Kosza (RecycleBin).
/// </summary>
public sealed class DeleteService
{
    public static DeleteService Instance { get; } = new();

    public const string StagingName = ".e3000-kosz";
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(60);

    public sealed record Staged(string OriginalPath, string StagedPath);

    List<Staged>? _batch;
    Task _lastCommit = Task.CompletedTask;

    /// <summary>Ostatnia odłożona partia i czas usunięcia - do cofnięcia także wtedy, gdy trafi już do Kosza.</summary>
    public IReadOnlyList<Staged>? LastBatch { get; private set; }
    public DateTime LastBatchUtc { get; private set; }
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
                          ?? throw new IOException(L.T("Nie można usunąć katalogu głównego dysku."));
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
            LastBatch = batch;
            LastBatchUtc = DateTime.UtcNow;
            SavePending(batch);
            _timer.Stop();
            _timer.Start();
        }
        return (batch.Count, errors);
    }

    /// <summary>
    /// Przywraca podaną partię usuniętych. Jeśli wciąż czeka w folderze tymczasowym - stamtąd, jeśli trafiła
    /// już do Kosza Windows - z Kosza. Restored: ścieżki, pod którymi elementy wróciły (do ponowienia Ctrl+Y).
    /// </summary>
    public async Task<(int Ok, List<string> Errors, List<string> Restored)> UndoAsync(IReadOnlyList<Staged> batch, DateTime deletedUtc)
    {
        if (!ReferenceEquals(_batch, batch))
        {
            try { await _lastCommit; } catch { } // przekazywanie do Kosza mogło jeszcze trwać
            var (back, errs) = await Task.Run(() => RecycleBin.Restore(batch.Select(s => (s.OriginalPath, s.StagedPath)).ToList(), deletedUtc));
            // Elementy, których Kosz nie przyjął (np. za duże), mogły zostać w folderze tymczasowym.
            foreach (var s in batch.Where(s => PathUtil.Exists(s.StagedPath) && !PathUtil.Exists(s.OriginalPath)))
            {
                try
                {
                    PathUtil.Move(s.StagedPath, s.OriginalPath);
                    back.Add(s.OriginalPath);
                    errs.RemoveAll(e => e.StartsWith(Path.GetFileName(s.OriginalPath) + ":"));
                }
                catch { }
            }
            return (back.Count, errs, back);
        }
        return Undo();
    }

    (int Ok, List<string> Errors, List<string> Restored) Undo()
    {
        var batch = _batch;
        var errors = new List<string>();
        var restored = new List<string>();
        if (batch == null) return (0, errors, restored);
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
                restored.Add(dest);
                ok++;
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(s.OriginalPath)}: {ex.Message}");
            }
        }
        CleanupStagingDirs(batch);
        return (ok, errors, restored);
    }

    public Task CommitAsync()
    {
        var batch = _batch;
        if (batch == null) return Task.CompletedTask;
        _batch = null;
        _timer.Stop();
        ClearPending();
        return _lastCommit = RunSta(() => CommitBatch(batch));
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
