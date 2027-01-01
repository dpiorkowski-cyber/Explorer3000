using System.Text;
using System.Text.Json;

namespace Explorer3000.Services;

/// <summary>Partycja (albo dysk bez tablicy partycji / odblokowany LUKS / wolumin LVM) z <c>lsblk</c>.</summary>
public sealed record BlockDevice(
    string Path, string Name, string? Label, string? FsType, long Size, string? Uuid, IReadOnlyList<string> MountPoints,
    bool Removable, string Type, string? Model, string? PartLabel, string? PartType)
{
    /// <summary>Cały dysk, na którym leży (sam dysk wskazuje na siebie).</summary>
    public string Disk { get; init; } = Path;

    /// <summary>Podłączenie dysku: „usb”, „sata”, „nvme”, „mmc”… Null, gdy system go nie podaje.</summary>
    public string? Transport { get; init; }

    public bool IsMounted => MountPoints.Count > 0;

    /// <summary>Zaszyfrowany kontener LUKS (odblokowanie zostaje po stronie systemu).</summary>
    public bool IsLocked => FsType == "crypto_LUKS";

    /// <summary>Podłączony plik z obrazem dysku (albo coś w nim), a nie prawdziwy dysk.</summary>
    public bool IsImage => Disk.StartsWith("/dev/loop", StringComparison.Ordinal);
}

/// <summary>
/// „Ten komputer” jak w Windows (Linux): wszystkie partycje z systemem plików - także niezamontowane - z
/// <c>lsblk -J</c>, bez partycji technicznych (EFI, swap, zarezerwowane, odzyskiwanie Windows, członkowie RAID / LVM).
/// Do tego wiersz <c>/etc/fstab</c> dla montowania na stałe (decyzja D25). Czysta logika - testowalna bez systemu.
/// </summary>
public static class BlockDevices
{
    /// <summary>Kolumny dla <c>lsblk -J -b -o …</c>.</summary>
    public const string LsblkColumns = "NAME,PATH,LABEL,FSTYPE,SIZE,MOUNTPOINTS,UUID,RM,HOTPLUG,TYPE,VENDOR,MODEL,PARTLABEL,PARTTYPE,TRAN";

    static readonly HashSet<string> TechnicalFs = new(StringComparer.OrdinalIgnoreCase)
    {
        "swap", "LVM2_member", "linux_raid_member", "zfs_member", "bcache", "ddf_raid_member", "isw_raid_member", "squashfs",
    };

    // Typy partycji GPT bez danych użytkownika: EFI, zarezerwowana Microsoft, odzyskiwanie Windows, BIOS boot.
    static readonly HashSet<string> TechnicalPartTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "c12a7328-f81f-11d2-ba4b-00a0c93ec93b", "e3c9e316-0b5c-4db8-817d-f92df00215ae",
        "de94bba4-06d1-4d40-a16a-bfd50179d6ac", "21686148-6449-6e6f-744e-656564454649", "0xef",
    };

    /// <summary>Spłaszczone drzewo z <c>lsblk -J</c> (dyski, partycje, odblokowane LUKS, LVM).</summary>
    public static List<BlockDevice> Parse(string json)
    {
        var list = new List<BlockDevice>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("blockdevices", out var devices)) return list;
        void Walk(JsonElement e, string? model, bool parentRemovable, string? disk, string? transport)
        {
            var m = Model(Str(e, "vendor"), Str(e, "model")) ?? model;
            var path = Str(e, "path") ?? "/dev/" + Str(e, "name");
            disk ??= path;
            transport = Str(e, "tran") ?? transport;
            // „tran”: część wersji lsblk nie oznacza dysku USB jako wymiennego (Ubuntu 24.04: RM i HOTPLUG = 0).
            bool removable = parentRemovable || Bool(e, "rm") || Bool(e, "hotplug") || transport == "usb";
            var mounts = new List<string>();
            if (e.TryGetProperty("mountpoints", out var mp) && mp.ValueKind == JsonValueKind.Array)
                foreach (var x in mp.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } s) mounts.Add(s);
            list.Add(new BlockDevice(
                path, Str(e, "name") ?? "", Str(e, "label"), Str(e, "fstype"),
                e.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0,
                Str(e, "uuid"), mounts, removable, Str(e, "type") ?? "", m,
                Str(e, "partlabel"), Str(e, "parttype")) { Disk = disk, Transport = transport });
            if (e.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                foreach (var c in children.EnumerateArray()) Walk(c, m, removable, disk, transport);
        }
        foreach (var d in devices.EnumerateArray()) Walk(d, null, false, null, null);
        return list;

        // Obudowy USB podają producenta osobno (lsblk: „KINGSTON” i „DT100”), a sam model nic nie mówi. „ATA” i „USB”
        // to nazwa złącza, nie producent.
        static string? Model(string? vendor, string? model)
        {
            (vendor, model) = (vendor?.Trim(), model?.Trim());
            if (string.IsNullOrEmpty(model)) return null;
            return string.IsNullOrEmpty(vendor) || vendor is "ATA" or "USB" or "NVMe" || model.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)
                ? model : $"{vendor} {model}";
        }
        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool Bool(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.String && v.GetString() == "1");
    }

    /// <summary>
    /// Partycje do pokazania jako niezamontowane dyski: mają system plików (albo są zaszyfrowane LUKS bez
    /// odblokowanego potomka), nie są zamontowane, nie są techniczne, nie są zram / loop / napędem bez płyty.
    /// </summary>
    public static List<BlockDevice> Unmounted(IReadOnlyList<BlockDevice> all)
    {
        // LUKS już odblokowany ma potomka typu „crypt” - pokazujemy wtedy potomka, nie kontener.
        return all.Where(d => !d.IsMounted && HasUserData(d) && !(d.IsLocked && Unlocked(all, d.Path) != null)).ToList();
    }

    /// <summary>Ma system plików (albo LUKS) i nie jest partycją techniczną, zram, loop ani napędem bez płyty.</summary>
    public static bool HasUserData(BlockDevice d) =>
        d.FsType != null && d.Size > 0
        && !TechnicalFs.Contains(d.FsType)
        && !(d.PartType != null && TechnicalPartTypes.Contains(d.PartType))
        && !d.Name.StartsWith("zram", StringComparison.Ordinal) && d.Type != "loop";

    /// <summary>Wnętrze odblokowanego LUKS (w <see cref="Parse"/> stoi zaraz za kontenerem) albo null, gdy jest zamknięty.</summary>
    public static BlockDevice? Unlocked(IReadOnlyList<BlockDevice> all, string container)
    {
        for (int i = 0; i + 1 < all.Count; i++)
            if (all[i].Path == container) return all[i + 1].Type == "crypt" ? all[i + 1] : null;
        return null;
    }

    /// <summary>
    /// Dysk podłączony przed chwilą: <c>lsblk</c> już go pokazuje, a udisks jeszcze go nie zna. Montowanie trzeba
    /// wtedy powtórzyć, to nie jest błąd dysku.
    /// </summary>
    public static bool IsNotReadyYet(string udisksctlOutput) =>
        udisksctlOutput.Contains("Error looking up object for device", StringComparison.Ordinal);

    /// <summary>
    /// Program, który ma ten dysk (albo cały dysk z tą partycją) w swoim wywołaniu, np. <c>ntfsclone</c> albo
    /// <c>dd if=/dev/sdb</c>. Taki program często trzyma dysk na wyłączność i udisks podaje wtedy tylko „Unknown error”.
    /// Programy, które same montują (<c>udisksctl</c>, <c>mount.ntfs-3g</c>), się nie liczą, także uruchomione przez inny
    /// (<c>sudo mount</c>, terminal otwarty po podaniu hasła dysku).
    /// </summary>
    public static string? UsedBy(string device, IEnumerable<string[]> commandLines, Func<string, string>? realPath = null)
    {
        realPath ??= FsEntry.RealPath;
        foreach (var args in commandLines)
        {
            if (args.Length < 2) continue;
            foreach (var arg in args.TakeWhile(a => !Mounts(Path.GetFileName(a))).Skip(1))
            {
                int at = arg.IndexOf("/dev/", StringComparison.Ordinal);
                if (at != 0 && (at < 1 || arg[at - 1] != '=')) continue; // „/dev/…” albo „if=/dev/…”
                var used = realPath(arg[at..]);
                if (used == device || IsPartitionOf(device, used)) return Path.GetFileName(args[0]);
            }
        }
        return null;

        static bool Mounts(string program) => program is "udisksctl" or "mount" or "ntfs-3g" or "lowntfs-3g" || program.StartsWith("mount.", StringComparison.Ordinal);
    }

    /// <summary>sdb1 na sdb, nvme0n1p2 na nvme0n1 (ale nie sdb12 na sdb1).</summary>
    static bool IsPartitionOf(string partition, string disk)
    {
        if (disk.Length == 0 || !partition.StartsWith(disk, StringComparison.Ordinal)) return false;
        var rest = partition[disk.Length..];
        if (char.IsAsciiDigit(disk[^1]))
        {
            if (!rest.StartsWith('p')) return false;
            rest = rest[1..];
        }
        return rest.Length > 0 && rest.All(char.IsAsciiDigit);
    }

    /// <summary>Wywołania działających programów z <c>/proc</c> (czytelne także dla programów roota).</summary>
    public static IEnumerable<string[]> CommandLines()
    {
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!char.IsAsciiDigit(Path.GetFileName(dir)[0])) continue;
            string text;
            try { text = File.ReadAllText(Path.Combine(dir, "cmdline")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // skończył się w trakcie
            yield return text.TrimEnd('\0').Split('\0');
        }
    }

    /// <summary>
    /// Nazwa do pokazania: etykieta, etykieta partycji albo „Dysk 500 GB (sdb1)”. Zaszyfrowany prawie nigdy nie ma
    /// etykiety, więc dostaje nazwę modelu: „KINGSTON DT100 (zaszyfrowany)”.
    /// </summary>
    public static string DisplayName(BlockDevice d, Func<long, string> size) =>
        d.IsLocked ? L.T($"{LockedName(d, size)} (zaszyfrowany)")
        : d.IsImage ? L.T($"{LabelOf(d) ?? L.T($"Dysk {size(d.Size)}")} ({d.Name}, obraz dysku)")
        : LabelOf(d) is { } label ? $"{label} ({d.Name})"
        : L.T($"Dysk {size(d.Size)} ({d.Name})");

    /// <summary>
    /// Nazwy dysków pokazywanych obok siebie, według ścieżki urządzenia. Dwie zaszyfrowane partycje jednego dysku mają
    /// ten sam model, więc dopiero one dostają nazwę urządzenia.
    /// </summary>
    public static Dictionary<string, string> DisplayNames(IReadOnlyCollection<BlockDevice> shown, Func<long, string> size)
    {
        var names = shown.ToDictionary(d => d.Path, d => DisplayName(d, size), StringComparer.Ordinal);
        foreach (var d in shown.Where(d => d.IsLocked && names.Values.Count(n => n == DisplayName(d, size)) > 1).ToList())
            names[d.Path] = L.T($"{LockedName(d, size)} (zaszyfrowany, {d.Name})");
        return names;
    }

    /// <summary>Nazwa zaszyfrowanego dysku bez dopisku, do zdań: etykieta, model albo „Dysk 500 GB”.</summary>
    public static string LockedName(BlockDevice d, Func<long, string> size) =>
        LabelOf(d) ?? (string.IsNullOrWhiteSpace(d.Model) ? L.T($"Dysk {size(d.Size)}") : d.Model.Trim());

    static string? LabelOf(BlockDevice d) =>
        !string.IsNullOrWhiteSpace(d.Label) ? d.Label.Trim() : !string.IsNullOrWhiteSpace(d.PartLabel) ? d.PartLabel.Trim() : null;

    /// <summary>Punkt montowania na stałe: <c>/mnt/&lt;etykieta&gt;</c> (litery, cyfry, „.-_”), bez etykiety - początek UUID.</summary>
    public static string SuggestedMountPoint(BlockDevice d)
    {
        var src = !string.IsNullOrWhiteSpace(d.Label) ? d.Label! : !string.IsNullOrWhiteSpace(d.PartLabel) ? d.PartLabel! : "";
        var sb = new StringBuilder();
        foreach (var c0 in src.Trim())
        {
            int pl = "ąćęłńóśźżĄĆĘŁŃÓŚŹŻ".IndexOf(c0); // i18n: bez tłumaczenia
            var c = pl < 0 ? c0 : "acelnoszzACELNOSZZ"[pl];
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? char.ToLowerInvariant(c) : c == ' ' ? '-' : '\0');
        }
        var name = sb.ToString().Replace("\0", "").Trim('-', '.');
        if (name.Length == 0) name = "dysk-" + (d.Uuid ?? d.Name).Replace("-", "")[..Math.Min(8, (d.Uuid ?? d.Name).Replace("-", "").Length)].ToLowerInvariant();
        return "/mnt/" + name;
    }

    /// <summary>
    /// Wiersz fstab: po UUID, <c>nofail</c> (brak dysku nie zatrzymuje startu systemu), <c>x-systemd.automount</c>
    /// (montowanie przy pierwszym dostępie). NTFS przez sterownik jądra <c>ntfs3</c>; FAT / exFAT / NTFS z prawami
    /// użytkownika (te systemy plików nie mają właścicieli Uniksa). Null = brak UUID albo nieobsługiwany system plików.
    /// </summary>
    public static string? FstabLine(BlockDevice d, string mountPoint, uint uid, uint gid)
    {
        if (string.IsNullOrEmpty(d.Uuid) || string.IsNullOrEmpty(d.FsType) || d.IsLocked) return null;
        const string common = "nofail,x-systemd.automount,x-systemd.device-timeout=10s";
        string ownerOpts = $"uid={uid},gid={gid},umask=022";
        (string fs, string opts)? spec = d.FsType switch
        {
            "ext4" or "ext3" or "ext2" or "xfs" or "f2fs" => (d.FsType, "defaults," + common),
            "btrfs" => ("btrfs", "defaults,noatime," + common),
            "ntfs" => ("ntfs3", $"{ownerOpts},windows_names,{common}"),
            "vfat" => ("vfat", $"{ownerOpts},utf8,{common}"),
            "exfat" => ("exfat", $"{ownerOpts},{common}"),
            _ => null,
        };
        if (spec is not { } s) return null;
        return $"UUID={d.Uuid} {EscapeFstab(mountPoint)} {s.fs} {s.opts} 0 {(s.fs is "ext4" or "ext3" or "ext2" ? 2 : 0)}";
    }

    /// <summary>Spacje i tabulatory w ścieżce fstab zapisuje się ósemkowo.</summary>
    public static string EscapeFstab(string path) => path.Replace("\\", "\\134").Replace(" ", "\\040").Replace("\t", "\\011");

    /// <summary>
    /// Czy fstab już montuje ten dysk albo ten punkt (komentarze pominięte). Zwraca opis kolizji albo null.
    /// </summary>
    public static string? FstabConflict(string fstab, BlockDevice d, string mountPoint)
    {
        var escaped = EscapeFstab(mountPoint);
        foreach (var raw in fstab.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 2) continue;
            if (d.Uuid != null && (f[0] == "UUID=" + d.Uuid || f[0] == "/dev/disk/by-uuid/" + d.Uuid) || f[0] == d.Path)
                return L.T($"Ten dysk jest już podłączany przy starcie systemu, w folderze {f[1]} (wpis w /etc/fstab).");
            if (f[1] == escaped || f[1] == mountPoint) return L.T($"W folderze {mountPoint} system podłącza już inny dysk (wpis w /etc/fstab). Wybierz inny folder.");
        }
        return null;
    }

    /// <summary>Punkt montowania wolno wybrać tylko pod /mnt albo /media, bez „..” i znaków nowej linii.</summary>
    public static bool IsSafeMountPoint(string path) =>
        (path.StartsWith("/mnt/", StringComparison.Ordinal) || path.StartsWith("/media/", StringComparison.Ordinal))
        && path.Length > 5 && !path.Contains("/../") && !path.EndsWith("/..") && !path.Contains("/./")
        && !path.Contains("//") && !path.EndsWith("/.")
        && !path.Any(c => c is '\n' or '\r' or '\0') && !path.EndsWith('/');

    /// <summary>
    /// Punkt z prawdziwym folderem nadrzędnym: na Fedorze Silverblue / Bazzite /mnt i /media to dowiązania do /var/mnt
    /// i /run/media - systemd i skrypt chcą ścieżki bez dowiązań. Reszta ścieżki bez zmian (sprawdzi ją skrypt).
    /// </summary>
    public static string RealMountPoint(string safePath, Func<string, string>? realPath = null)
    {
        int end = safePath.IndexOf('/', 1);
        return (realPath ?? FsEntry.RealPath)(safePath[..end]).TrimEnd('/') + safePath[end..];
    }

    /// <summary>Kody <see cref="FstabScript"/>: wiersz nie przeszedł sprawdzenia; zapisany, ale dysk się nie zamontował;
    /// punkt montowania prowadzi przez dowiązanie.</summary>
    public const int FstabVerifyExit = 3, FstabMountExit = 4, FstabPathExit = 5;

    /// <summary>
    /// „Zamontuj na stałe” jako root: <c>sh -c SKRYPT sh PUNKT WIERSZ</c> (ścieżka i wiersz tylko jako argumenty).
    /// Sprawdzany jest sam nowy wiersz (starsze błędy w fstab nie blokują), kopia obecnego pliku, zamiana całego
    /// pliku naraz. Po zapisie błąd montowania to osobny kod - fstab jest już zmieniony.
    /// </summary>
    public const string FstabScript = """
        set -e
        umask 022
        mkdir -p -- "$1"
        [ "$(realpath -- "$1")" = "$1" ] || exit 5
        t=$(mktemp /etc/.fstab.explorer3000.XXXXXX)
        trap 'rm -f "$t"' EXIT
        printf '%s\n' "$2" > "$t"
        if ! findmnt --verify --tab-file "$t" >/dev/null 2>&1; then
          findmnt --verify --tab-file "$t" 2>&1 | tail -n 5
          exit 3
        fi
        : > "$t"
        if [ -e /etc/fstab ]; then
          cp -p /etc/fstab "/etc/fstab.explorer3000-$(date +%Y%m%d-%H%M%S)"
          cat /etc/fstab > "$t"
          if [ -n "$(tail -c 1 "$t")" ]; then echo >> "$t"; fi
        fi
        printf '%s\n' "$2" >> "$t"
        chmod 644 "$t"
        mv -- "$t" /etc/fstab
        systemctl daemon-reload || true
        systemctl start "$(systemd-escape -p --suffix=automount "$1")" 2>/dev/null || mount "$1" || exit 4
        ls "$1" >/dev/null 2>&1 || true
        """;
}
