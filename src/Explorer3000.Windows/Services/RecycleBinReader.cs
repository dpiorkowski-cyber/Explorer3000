using System.IO;
using Explorer3000.Services.Sync;
using Microsoft.Win32;

namespace Explorer3000.Services;

/// <summary>Ustawienia Kosza Windows każdego dysku (rejestr) - do ostrzeżenia w podglądzie synchronizacji.</summary>
public static class RecycleBinReader
{
    const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\";
    const string Policies = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    /// <summary>Odczyt z pamięcią na czas jednego podglądu (jeden raz na folder).</summary>
    public static Func<string, RecycleBinSettings?> ForPreview()
    {
        var cache = new Dictionary<string, RecycleBinSettings?>(StringComparer.OrdinalIgnoreCase);
        return path =>
        {
            var folder = Path.GetDirectoryName(path) ?? path;
            if (!cache.TryGetValue(folder, out var settings)) cache[folder] = settings = Read(path);
            return settings;
        };
    }

    /// <summary>Kosz dysku, na którym leży folder: czy jest włączony i ile mieści. Null jak w <see cref="ForPreview"/>.</summary>
    public static RecycleBinSettings? For(string folder) => Read(Path.Combine(folder, "x"));

    /// <summary>Null: dysk bez Kosza albo nie da się sprawdzić (wtedy bez ostrzeżenia).</summary>
    static RecycleBinSettings? Read(string path)
    {
        try
        {
            if (!DeleteService.HasRecycleBin(path)) return null; // synchronizacja użyje swojego kosza
            if (SyncTargets.VolumeOf(path) is not { Uuid: { } volume, Mount: var mount }) return null;
            // \\?\Volume{GUID}\ - w rejestrze klucz nazywa się „{GUID}”.
            int open = volume.IndexOf('{'), close = volume.IndexOf('}');
            if (open < 0 || close < open) return null;

            using var key = Registry.CurrentUser.OpenSubKey(Explorer + volume[open..(close + 1)]);
            long total = 0;
            try { total = new DriveInfo(Path.GetPathRoot(mount)!).TotalSize; } catch { }

            return RecycleBinSettings.From(mount.TrimEnd('\\'), total,
                Number(key, "NukeOnDelete"), Number(key, "MaxCapacity"),
                Policy("NoRecycleFiles"), Policy("RecycleBinSize"));
        }
        catch
        {
            return null;
        }
    }

    static int? Number(RegistryKey? key, string name) => key?.GetValue(name) is int value ? value : null;

    /// <summary>Zasada grupy: dla komputera ważniejsza niż dla użytkownika.</summary>
    static int? Policy(string name)
    {
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var key = hive.OpenSubKey(Policies);
            if (Number(key, name) is { } value) return value;
        }
        return null;
    }
}
