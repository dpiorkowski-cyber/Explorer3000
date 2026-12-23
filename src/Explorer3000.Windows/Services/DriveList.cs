using System.Diagnostics;
using System.IO;

namespace Explorer3000.Services;

/// <summary>
/// Lista dysków dla paska bocznego, „Ten komputer” i menu dysków. Dysk zablokowany BitLockerem nie jest „gotowy”
/// (<see cref="DriveInfo.IsReady"/>), ale ma się pokazać - z kłódką i odblokowaniem po kliknięciu. Puste czytniki
/// kart i napędy DVD bez płyty dalej są pomijane.
/// </summary>
public static class DriveList
{
    public sealed record Drive(string Root, string Letter, string Label, string TypeName, DriveType Type, bool Locked, long Total, long Free)
    {
        public string DisplayName => $"{Label} ({Letter})";
    }

    public static List<Drive> Get()
    {
        var list = new List<Drive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                string letter = d.Name.TrimEnd('\\');
                string type = d.DriveType switch
                {
                    DriveType.Fixed => L.T("Dysk lokalny"),
                    DriveType.Removable => L.T("Dysk wymienny"),
                    DriveType.Network => L.T("Dysk sieciowy"),
                    DriveType.CDRom => L.T("Napęd CD/DVD"),
                    _ => L.T("Dysk"),
                };
                if (!Ready(d))
                {
                    if (d.DriveType is DriveType.Fixed or DriveType.Removable && IsBitLockerLocked(d.Name))
                        list.Add(new Drive(d.Name, letter, L.T("Dysk zablokowany"), L.T("Zablokowany (BitLocker)"), d.DriveType, true, 0, 0));
                    continue; // np. pusty napęd DVD albo czytnik kart
                }
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? type : d.VolumeLabel;
                list.Add(new Drive(d.RootDirectory.FullName, letter, label, type, d.DriveType, false, d.TotalSize, d.AvailableFreeSpace));
            }
            catch
            {
                // dysk odłączony w trakcie
            }
        }
        return list;
    }

    static readonly HungRead<bool> NetworkReady = new();

    /// <summary>Jak <see cref="DriveInfo.IsReady"/>, ale dysk sieciowy, który nie odpowiada, po chwili liczy się jako niegotowy.</summary>
    public static bool Ready(DriveInfo d) => d.DriveType != DriveType.Network
        ? d.IsReady
        : NetworkReady.TryRead(d.Name, () => d.IsReady, out var ready) && ready;

    /// <summary>
    /// Stan lokalnych dysków (litera + gotowość) - zmienia się, gdy dysk zostanie odblokowany albo zablokowany,
    /// a Windows nie wysyła wtedy komunikatu o urządzeniu. Bez dysków sieciowych (potrafią odpowiadać wolno).
    /// </summary>
    public static string ReadinessSignature()
    {
        var parts = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType == DriveType.Network) continue;
                parts.Add(d.Name + (d.IsReady ? "1" : "0"));
            }
            catch { }
        }
        return string.Join(",", parts);
    }

    public static bool IsLocked(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
            var d = new DriveInfo(root);
            return !d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable && IsBitLockerLocked(d.Name);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Systemowe okno „Odblokuj dysk” (to samo co w Eksploratorze Windows).</summary>
    public static bool Unlock(string root)
    {
        try
        {
            Process.Start(new ProcessStartInfo(root) { UseShellExecute = true, Verb = "unlock-bde" });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Właściwość powłoki System.Volume.BitLockerProtection: 6 = włączony i zablokowany. Odczyt nie wymaga
    /// administratora (WMI Win32_EncryptableVolume wymaga).
    /// </summary>
    static bool IsBitLockerLocked(string root)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return false;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic? item = shell.NameSpace(17)?.ParseName(root); // 17 = Ten komputer
            if (item == null) return false;
            object? v = item.ExtendedProperty("System.Volume.BitLockerProtection");
            return v != null && Convert.ToInt32(v) == 6;
        }
        catch
        {
            return false;
        }
    }
}
