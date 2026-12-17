using Android.App;
using Android.Content;
using Android.OS;
using Android.OS.Storage;
using Android.Runtime;
using AEnv = Android.OS.Environment;

namespace Explorer3000.Android.Services;

/// <summary>Nośnik telefonu: pamięć wewnętrzna albo karta SD / pendrive (USB OTG).</summary>
public sealed record PhoneVolume(string Name, string Root, bool Removable, long Free, long Total);

/// <summary>Nośniki widoczne w „Ten telefon” (odpowiednik listy dysków na desktopie).</summary>
public static class PhoneVolumes
{
    public static List<PhoneVolume> List()
    {
        var ctx = Application.Context;
        var list = new List<PhoneVolume>();
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var sm = ctx.GetSystemService(Context.StorageService)?.JavaCast<StorageManager>();
            foreach (var v in sm?.StorageVolumes ?? (IList<StorageVolume>)Array.Empty<StorageVolume>())
            {
                if (v.State != AEnv.MediaMounted && v.State != AEnv.MediaMountedReadOnly) continue;
                if (v.Directory?.AbsolutePath is not { } dir) continue;
                Add(list, v.GetDescription(ctx) ?? dir, dir, v.IsRemovable);
            }
        }
        else
        {
            // Android 7-10: korzenie nośników z folderów aplikacji na każdym z nich (…/Android/data/<pakiet>/files).
            var dirs = ctx.GetExternalFilesDirs(null) ?? Array.Empty<Java.IO.File>();
            for (int i = 0; i < dirs.Length; i++)
            {
                if (dirs[i]?.AbsolutePath is not { } p) continue;
                int cut = p.IndexOf("/Android/data/", StringComparison.Ordinal);
                if (cut <= 0) continue;
                Add(list, i == 0 ? L.T("Pamięć wewnętrzna") : L.T("Karta SD"), p[..cut], i > 0);
            }
        }
        return list;
    }

    static void Add(List<PhoneVolume> list, string name, string root, bool removable)
    {
        try
        {
            var s = new StatFs(root);
            list.Add(new PhoneVolume(name, root, removable, s.AvailableBytes, s.TotalBytes));
        }
        catch
        {
            list.Add(new PhoneVolume(name, root, removable, 0, 0));
        }
    }
}
