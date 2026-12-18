using System.Text.Json;
using System.Text.Json.Serialization;
using Android.Content.PM;
using AApp = Android.App.Application;

namespace Explorer3000.Android.Services.Backup;

/// <summary>Aplikacja w <c>aplikacje.json</c>.</summary>
sealed class AppsEntry
{
    [JsonPropertyName("package")] public string Package { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("versionName")] public string? VersionName { get; set; }
    [JsonPropertyName("versionCode")] public long VersionCode { get; set; }
    [JsonPropertyName("system")] public bool System { get; set; }
    [JsonPropertyName("updatedSystem")] public bool UpdatedSystem { get; set; }
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("installer")] public string? Installer { get; set; }
    [JsonPropertyName("firstInstall")] public DateTime FirstInstall { get; set; }
    [JsonPropertyName("lastUpdate")] public DateTime LastUpdate { get; set; }
    [JsonPropertyName("apkBytes")] public long ApkBytes { get; set; }
    [JsonPropertyName("apk")] public List<string> Apk { get; set; } = new();

    /// <summary>Pliki APK w telefonie (nie zapisywane): nazwa na serwerze → ścieżka lokalna.</summary>
    [JsonIgnore] public List<(string Name, string Path, long Size)> LocalApks { get; } = new();
}

/// <summary>Lista zainstalowanych aplikacji (menedżer pakietów) i plik <c>aplikacje.json</c>.</summary>
static class AppsCatalog
{
    public const string FileName = "aplikacje.json";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    static PackageManager Pm => AApp.Context.PackageManager!;

    /// <summary>Wszystkie zainstalowane pakiety z plikami APK (base.apk i podziały), posortowane po nazwie.</summary>
    public static List<AppsEntry> Installed()
    {
        var pm = Pm;
        IList<PackageInfo> packages = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? pm.GetInstalledPackages(PackageManager.PackageInfoFlags.Of(0L))
            : InstalledOld(pm);
        var list = new List<AppsEntry>();
        foreach (var p in packages)
        {
            var ai = p.ApplicationInfo;
            if (ai == null || p.PackageName is not { } name) continue;
            var e = new AppsEntry
            {
                Package = name,
                Label = Label(pm, ai, name),
                VersionName = p.VersionName,
                VersionCode = VersionCode(p),
                System = (ai.Flags & ApplicationInfoFlags.System) != 0,
                UpdatedSystem = (ai.Flags & ApplicationInfoFlags.UpdatedSystemApp) != 0,
                Enabled = ai.Enabled,
                Installer = Installer(pm, name),
                FirstInstall = DateTime.UnixEpoch.AddMilliseconds(p.FirstInstallTime),
                LastUpdate = DateTime.UnixEpoch.AddMilliseconds(p.LastUpdateTime),
            };
            if (ai.SourceDir is { } baseApk) AddApk(e, "base.apk", baseApk);
            foreach (var split in ai.SplitSourceDirs ?? Array.Empty<string>())
                AddApk(e, Path.GetFileName(split), split);
            e.ApkBytes = e.LocalApks.Sum(a => a.Size);
            list.Add(e);
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Package, b.Package));
        return list;
    }

    static void AddApk(AppsEntry e, string name, string path)
    {
        try
        {
            var f = new FileInfo(path);
            if (f.Exists) e.LocalApks.Add((name, path, f.Length));
        }
        catch { } // plik niedostępny: aplikacja bez APK w kopii
    }

    [System.Runtime.Versioning.ObsoletedOSPlatform("android33.0")]
    static IList<PackageInfo> InstalledOld(PackageManager pm) => pm.GetInstalledPackages((PackageInfoFlags)0);

    static string Label(PackageManager pm, ApplicationInfo ai, string fallback)
    {
        try { return ai.LoadLabel(pm)?.ToString() is { Length: > 0 } s ? s : fallback; }
        catch { return fallback; }
    }

    /// <summary>Kod wersji (long od Androida 9).</summary>
    public static long VersionCode(PackageInfo p) =>
        OperatingSystem.IsAndroidVersionAtLeast(28) ? p.LongVersionCode : VersionCodeOld(p);

    [System.Runtime.Versioning.ObsoletedOSPlatform("android28.0")]
    static long VersionCodeOld(PackageInfo p) => p.VersionCode;

    static string? Installer(PackageManager pm, string package)
    {
        try
        {
            return OperatingSystem.IsAndroidVersionAtLeast(30)
                ? pm.GetInstallSourceInfo(package).InstallingPackageName
                : InstallerOld(pm, package);
        }
        catch
        {
            return null;
        }
    }

    [System.Runtime.Versioning.ObsoletedOSPlatform("android30.0")]
    static string? InstallerOld(PackageManager pm, string package) => pm.GetInstallerPackageName(package);

    /// <summary>Kod wersji zainstalowanej aplikacji albo null, gdy jej nie ma.</summary>
    public static long? InstalledVersion(string package)
    {
        try
        {
            var p = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? Pm.GetPackageInfo(package, PackageManager.PackageInfoFlags.Of(0L))
                : PackageInfoOld(package);
            return p == null ? null : VersionCode(p);
        }
        catch (PackageManager.NameNotFoundException)
        {
            return null;
        }
    }

    [System.Runtime.Versioning.ObsoletedOSPlatform("android33.0")]
    static PackageInfo? PackageInfoOld(string package) => Pm.GetPackageInfo(package, (PackageInfoFlags)0);

    public static void Save(string file, List<AppsEntry> apps) => File.WriteAllText(file, JsonSerializer.Serialize(apps, Json));

    public static List<AppsEntry> Load(string file) => JsonSerializer.Deserialize<List<AppsEntry>>(File.ReadAllText(file), Json) ?? new();
}
