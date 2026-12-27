using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Explorer3000.Services;

/// <summary>Czy dacie ostatniego dostępu do plików można wierzyć, z wyjaśnieniem dla człowieka (i LLM w raporcie).</summary>
public sealed record AccessTimeInfo(bool Reliable, string Text);

/// <summary>
/// Wiarygodność daty ostatniego dostępu (atime) dla folderu. System plików często jej nie zapisuje: Linux z opcją
/// montowania <c>noatime</c> (domyślna na btrfs w CachyOS), Windows z wyłączonym <c>NtfsDisableLastAccessUpdate</c>
/// (domyślnie przy dysku systemowym ponad 128 GB). Data w pliku wtedy jest, ale stara - gorsza niż żadna,
/// więc raport pisze jawnie „brak danych”.
/// </summary>
public static class AccessTimes
{
    /// <summary>Lokalne systemy plików Linuksa, w których o atime decydują opcje montowania widoczne w /proc/mounts.</summary>
    static readonly HashSet<string> LocalTypes = new(StringComparer.Ordinal)
    {
        "ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "bcachefs", "zfs", "jfs", "nilfs2", "reiserfs", "tmpfs",
        "ntfs3", "ntfs", "exfat", "vfat", "msdos",
    };

    public static AccessTimeInfo For(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                    return new(false, L.T("brak danych (udział sieciowy - o zapisie dostępu decyduje serwer)"));
                return FromNtfs(new DriveInfo(root).DriveFormat, NtfsSetting());
            }
            return FromMounts(Path.GetFullPath(path), MountTable.Read());
        }
        catch
        {
            return Unknown;
        }
    }

    static AccessTimeInfo Unknown => new(false, L.T("brak danych (nie udało się sprawdzić ustawień systemu)"));

    /// <summary>Montowanie, na którym leży ścieżka: najdłuższy pasujący punkt, późniejszy przesłania wcześniejszy.</summary>
    internal static MountLine? MountOf(string path, IReadOnlyList<MountLine> mounts)
    {
        MountLine? best = null;
        foreach (var m in mounts)
        {
            var dir = m.Root == "/" ? "/" : m.Root.TrimEnd('/') + "/";
            if (path != m.Root && !path.StartsWith(dir, StringComparison.Ordinal)) continue;
            if (best == null || m.Root.Length >= best.Root.Length) best = m;
        }
        return best;
    }

    /// <summary>Linux: opcje montowania, na którym leży ścieżka.</summary>
    internal static AccessTimeInfo FromMounts(string path, IReadOnlyList<MountLine> mounts)
    {
        var best = MountOf(path, mounts);
        if (best == null) return Unknown;
        if (!LocalTypes.Contains(best.FsType))
            return new(false, L.T($"brak danych (system plików {best.FsType} - program nie wie, czy zapisuje dostęp)"));
        var options = best.Options.Split(',');
        if (options.Contains("noatime"))
            return new(false, L.T("brak danych (dysk zamontowany z opcją noatime - system nie zapisuje dostępu do plików)"));
        if (options.Contains("ro"))
            return new(false, L.T("brak danych (dysk zamontowany tylko do odczytu - dostęp nie jest zapisywany)"));
        if (best.FsType is "vfat" or "msdos")
            return new(true, L.T("wiarygodny z dokładnością do dnia (FAT)"));
        return options.Contains("relatime")
            ? new(true, L.T("wiarygodny z dokładnością do doby (relatime)"))
            : new(true, L.T("wiarygodny (system zapisuje każdy dostęp)"));
    }

    /// <summary>
    /// Windows: wartość rejestru <c>NtfsDisableLastAccessUpdate</c>. Najmłodszy bit = zapis wyłączony (0 / 2 włączony,
    /// 1 / 3 wyłączony; najstarszy bit to tylko znacznik „ustawione przez system”). Brak wartości = nie wiadomo.
    /// </summary>
    internal static AccessTimeInfo FromNtfs(string format, int? disableLastAccessUpdate)
    {
        if (!format.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            return new(false, L.T($"brak danych (system plików {format} - program nie wie, czy zapisuje dostęp)"));
        if (disableLastAccessUpdate is not { } v) return Unknown;
        return (v & 1) != 0
            ? new(false, L.T("brak danych (Windows ma wyłączony zapis dostępu: NtfsDisableLastAccessUpdate)"))
            : new(true, L.T("wiarygodny z dokładnością do godziny (NTFS)"));
    }

    /// <summary>
    /// Otwiera plik do czytania tak, żeby czytanie nie zmieniło daty ostatniego dostępu: szukanie duplikatów czyta
    /// wiele starych plików i bez tego „nieotwierane od 2 lat” stawałoby się „otwarte dzisiaj”. Linux: O_NOATIME
    /// (tylko własne pliki), Windows: -1 w datach uchwytu. Gdy się nie da - zwykłe otwarcie.
    /// </summary>
    internal static FileStream OpenKeepingAccessTime(string path, int bufferSize, FileOptions options)
    {
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
        {
            // O_NOATIME | O_CLOEXEC | O_NONBLOCK: bez ostatniego otwarcie potoku nazwanego czekałoby na piszącego bez końca
            // (dla zwykłych plików nie ma znaczenia).
            const int flags = 0x40000 | 0x80000 | 0x800;
            int fd = open_(path, flags);
            if (fd >= 0) return new FileStream(new SafeFileHandle(fd, ownsHandle: true), FileAccess.Read, bufferSize);
        }
        else if (OperatingSystem.IsWindows() && OpenWindows(path) is { } handle)
            return new FileStream(handle, FileAccess.Read, bufferSize);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize, options);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int open_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [SupportedOSPlatform("windows")]
    static SafeFileHandle? OpenWindows(string path)
    {
        const uint genericRead = 0x80000000, writeAttributes = 0x100, shareAll = 0x7, openExisting = 3, sequentialScan = 0x08000000;
        var handle = CreateFileW(WinFileId.LongPath(path), genericRead | writeAttributes, shareAll, IntPtr.Zero, openExisting,
            sequentialScan, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        // -1 = nie aktualizuj przy operacjach na tym uchwycie. Także czas zmiany wpisu: po nim Cofnij poznaje zmieniony plik.
        var keep = new WinFileId.FILE_BASIC_INFO { LastAccessTime = -1, ChangeTime = -1 };
        SetFileInformationByHandle(handle, 0, ref keep, Marshal.SizeOf<WinFileId.FILE_BASIC_INFO>());
        return handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref WinFileId.FILE_BASIC_INFO info, int size);

    static int? NtfsSetting() => OperatingSystem.IsWindows() ? ReadNtfsSetting() : null;

    [SupportedOSPlatform("windows")]
    static int? ReadNtfsSetting()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
        return key?.GetValue("NtfsDisableLastAccessUpdate") is int v ? v : null;
    }
}
