using System.Buffers.Binary;

namespace Explorer3000.Services;

public enum DiskImageKind
{
    /// <summary>Nie jest obrazem dysku (albo jest spakowany): plik otwiera się jak dotąd.</summary>
    None,
    /// <summary>Kopia całego dysku albo partycji, bajt w bajt: da się podłączyć jak dysk.</summary>
    Raw,
    /// <summary>Własny format <c>ntfsclone --save-image</c>: najpierw trzeba go odtworzyć.</summary>
    NtfsClone,
}

/// <summary>
/// Obrazy dysków (<c>.img</c>, <c>.dd</c>, <c>.raw</c>): rozpoznanie po zawartości, bo te rozszerzenia mają też
/// oprogramowanie routerów i zdjęcia RAW, oraz to, co jest w podłączonym obrazie.
/// </summary>
public static class DiskImages
{
    static readonly string[] Extensions = [".img", ".dd", ".raw"];

    public static bool HasImageName(string name) => Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static DiskImageKind Detect(string file)
    {
        if (!HasImageName(file)) return DiskImageKind.None;
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[0x10048];
            return Detect(head.AsSpan(0, f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DiskImageKind.None; }
    }

    /// <summary>Początek pliku (do superbloku btrfs, 64 KB). Tabela partycji albo system plików od pierwszego bajtu.</summary>
    internal static DiskImageKind Detect(ReadOnlySpan<byte> head)
    {
        if (Has(head, 0, "\0ntfsclone-image")) return DiskImageKind.NtfsClone;
        bool raw = Has(head, 512, "EFI PART") || Has(head, 4096, "EFI PART")
                   || Has(head, 3, "NTFS    ") || Has(head, 3, "EXFAT   ") || Has(head, 0x36, "FAT") || Has(head, 0x52, "FAT32")
                   || Has(head, 0, "XFSB") || Has(head, 0, "LUKS") && head.Length > 5 && head[4] == 0xBA && head[5] == 0xBE
                   || head.Length > 0x439 && head[0x438] == 0x53 && head[0x439] == 0xEF
                   || Has(head, 0x10040, "_BHRfS_M") || Has(head, 0x8001, "CD001") || HasPartitionTable(head);
        return raw ? DiskImageKind.Raw : DiskImageKind.None;
    }

    static bool Has(ReadOnlySpan<byte> head, int at, string magic)
    {
        if (head.Length < at + magic.Length) return false;
        for (int i = 0; i < magic.Length; i++)
            if (head[at + i] != magic[i]) return false;
        return true;
    }

    /// <summary>
    /// Tabela MBR. Sam znacznik 55 AA ma też wiele innych plików, więc każdy wpis musi być pusty albo wyglądać jak
    /// partycja: znacznik startu 0 albo 80, początek i długość różne od zera.
    /// </summary>
    static bool HasPartitionTable(ReadOnlySpan<byte> head)
    {
        if (head.Length < 512 || head[510] != 0x55 || head[511] != 0xAA) return false;
        int used = 0;
        for (int i = 0; i < 4; i++)
        {
            var e = head.Slice(446 + i * 16, 16);
            if (!e.ContainsAnyExcept((byte)0)) continue;
            if (e[0] is not (0 or 0x80) || e[4] == 0 || BinaryPrimitives.ReadUInt32LittleEndian(e[8..]) == 0
                || BinaryPrimitives.ReadUInt32LittleEndian(e[12..]) == 0) return false;
            used++;
        }
        return used > 0;
    }

    /// <summary>
    /// Urządzenia loop, do których ten plik jest już podłączony, np. <c>/dev/loop0</c>. Usunięty plik ma w <c>/sys</c>
    /// dopisek „ (deleted)”, więc nowy o tej samej nazwie nie zostanie z nim pomylony.
    /// </summary>
    public static List<string> LoopsOf(string file, string sys = "/sys/block")
    {
        var real = FsEntry.RealPath(file);
        var loops = new List<string>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(sys, "loop*"))
            {
                var backing = Path.Combine(dir, "loop", "backing_file");
                try
                {
                    if (File.Exists(backing) && File.ReadAllText(backing).TrimEnd('\n') == real) loops.Add("/dev/" + Path.GetFileName(dir));
                }
                catch (IOException) { } // odłączony w tej chwili
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return loops;
    }

    /// <summary>
    /// Plik obrazu, z którego pochodzi urządzenie: <c>/dev/loop0</c>, jego partycja <c>/dev/loop0p2</c> albo wnętrze
    /// zaszyfrowanej partycji (<c>/dev/mapper/…</c>). Null, gdy to prawdziwy dysk albo obraz już odłączono.
    /// </summary>
    public static string? FileOf(string device, string sys = "/sys/block")
    {
        if (!device.StartsWith("/dev/", StringComparison.Ordinal)) return null;
        return Find(Path.GetFileName(FsEntry.RealPath(device)), 0);

        string? Find(string name, int depth)
        {
            try
            {
                if (name.StartsWith("loop", StringComparison.Ordinal))
                {
                    int p = name.IndexOf('p', 4); // loop0p2 to partycja loop0 („p” z samego „loop” się nie liczy)
                    var file = File.ReadAllText(Path.Combine(sys, p < 0 ? name : name[..p], "loop", "backing_file")).TrimEnd('\n');
                    const string deleted = " (deleted)";
                    return file.EndsWith(deleted, StringComparison.Ordinal) ? file[..^deleted.Length] : file;
                }
                // Wnętrze LUKS albo LVM: pod spodem może leżeć obraz.
                return depth > 4 || !name.StartsWith("dm-", StringComparison.Ordinal) ? null
                    : Directory.EnumerateFileSystemEntries(Path.Combine(sys, name, "slaves")).Select(s => Find(Path.GetFileName(s), depth + 1)).FirstOrDefault(f => f != null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // odłączony w tej chwili
        }
    }

    /// <summary>Nazwa zamontowanego obrazu na liście dysków: ma nie wyglądać jak prawdziwy dysk o tej samej etykiecie.</summary>
    public static string MountedName(string folder, bool readOnly) =>
        readOnly ? L.T($"{folder} (obraz dysku, tylko do odczytu)") : L.T($"{folder} (obraz dysku)");

    /// <summary>
    /// Co można otworzyć w podłączonym obrazie: partycje z danymi, a gdy obraz jest jedną partycją, on sam.
    /// Wnętrze otwartego już LUKS zastępuje jego zamknięty kontener.
    /// </summary>
    public static List<BlockDevice> Volumes(IReadOnlyList<BlockDevice> all, string loop)
    {
        var inside = all.Where(d => d.Disk == loop && d.Path != loop && BlockDevices.HasUserData(d)
                                    && !(d.IsLocked && BlockDevices.Unlocked(all, d.Path) != null)).ToList();
        if (inside.Count > 0) return inside;
        // HasUserData pomija urządzenia loop (paczki snap), ale ten podłączył użytkownik.
        return all.Where(d => d.Path == loop && d.Size > 0 && BlockDevices.HasUserData(d with { Type = "part" })).ToList();
    }

    /// <summary>
    /// Opcje do drugiej próby, gdy obrazu tylko do odczytu nie da się zamontować, bo dysk nie był zamknięty przed
    /// kopiowaniem: ext4 bez odtwarzania dziennika. Null: ten system plików ich nie ma albo udisks ich nie przyjmuje.
    /// </summary>
    public static string? RetryOptions(string? fsType) => fsType is "ext3" or "ext4" ? "ro,noload" : null;
}
