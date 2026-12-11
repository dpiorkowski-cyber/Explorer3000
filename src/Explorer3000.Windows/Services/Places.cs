using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Explorer3000.Services;

/// <summary>Miejsce na pasku bocznym spoza dysków: chmura albo system Linux w WSL.</summary>
public sealed record Place(string Name, string Path);

/// <summary>
/// Chmury i systemy WSL do paska bocznego. Chmury: te same wpisy, które Eksplorator Windows pokazuje w lewym
/// panelu (OneDrive, iCloud, Proton Drive, Dropbox… - dostawca rejestruje je w HKCU\Software\Classes\CLSID
/// z <c>System.IsPinnedToNameSpaceTree</c>) oraz dysk Google Drive (litera z etykietą „Google Drive”).
/// WSL: zarejestrowane dystrybucje jako <c>\\wsl.localhost\&lt;nazwa&gt;</c> (Ubuntu, docker-desktop…).
/// </summary>
public static class Places
{
    public static List<Place> Cloud()
    {
        var list = new List<Place>();
        try
        {
            using var clsid = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID");
            if (clsid != null)
            {
                foreach (var id in clsid.GetSubKeyNames())
                {
                    try
                    {
                        using var key = clsid.OpenSubKey(id);
                        if (key?.GetValue("System.IsPinnedToNameSpaceTree") is not int pinned || pinned != 1) continue;
                        if (key.GetValue(null) is not string name || string.IsNullOrWhiteSpace(name)) continue;
                        using var bag = key.OpenSubKey(@"Instance\InitPropertyBag");
                        var path = bag?.GetValue("TargetFolderPath") as string;
                        if (path == null && bag?.GetValue("TargetKnownFolder") is string kf && Guid.TryParse(kf, out var g))
                            path = KnownFolder(g);
                        if (path == null) continue;
                        path = Environment.ExpandEnvironmentVariables(path);
                        if (!Directory.Exists(path)) continue;
                        list.Add(new Place(name, path));
                    }
                    catch { }
                }
            }
        }
        catch { }

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady && IsGoogleDrive(d)) list.Add(new Place($"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})", d.RootDirectory.FullName));
            }
            catch { }
        }
        return list
            .GroupBy(p => p.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Dysk wirtualny Google Drive dla komputerów (tryb strumieniowania) - trafia do „Chmura”, nie do dysków.</summary>
    public static bool IsGoogleDrive(DriveInfo d) =>
        d.VolumeLabel.Equals("Google Drive", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Dystrybucje WSL z rejestru (bez uruchamiania WSL - samo sprawdzenie <c>\\wsl.localhost\…</c>
    /// potrafi wystartować maszynę wirtualną).
    /// </summary>
    public static List<Place> Wsl()
    {
        var list = new List<Place>();
        try
        {
            using var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if (lxss == null) return list;
            foreach (var id in lxss.GetSubKeyNames())
            {
                using var key = lxss.OpenSubKey(id);
                if (key?.GetValue("DistributionName") is string name && name.Length > 0)
                    list.Add(new Place(name, $@"\\wsl.localhost\{name}"));
            }
        }
        catch { }
        return list.OrderBy(p => p.Name.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string? KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}
