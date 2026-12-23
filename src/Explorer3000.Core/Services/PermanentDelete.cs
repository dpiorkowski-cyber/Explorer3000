namespace Explorer3000.Services;

/// <summary>Trwałe usunięcie z pominięciem Kosza (Windows: Shift+Delete i dyski bez Kosza).</summary>
public static class PermanentDelete
{
    /// <returns>Komunikaty błędów, po jednym na nieusunięty element.</returns>
    public static List<string> Delete(IReadOnlyList<string> paths)
    {
        var errors = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                if (WinNames.Misread(p))
                {
                    errors.Add(WinNames.Refusal(p));
                    continue;
                }
                // Dowiązanie i junction: znika samo dowiązanie. Wejście w nie zdjęłoby atrybuty plikom u celu.
                if (new FileInfo(p).LinkTarget != null)
                {
                    if (OperatingSystem.IsWindows() && (File.GetAttributes(p) & FileAttributes.Directory) != 0) Directory.Delete(p);
                    else File.Delete(p);
                }
                else if (Directory.Exists(p))
                {
                    MountedDisks.RefuseDelete(p); // jak pozostałe trwałe usuwanie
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
}
