namespace Explorer3000.Services;

/// <summary>Co zrobić, zanim dysk wolno wyjąć: wszystkie jego partycje, od środka na zewnątrz.</summary>
/// <param name="Disk">Cały dysk, np. <c>/dev/sdb</c>.</param>
/// <param name="Name">Nazwa dla użytkownika.</param>
/// <param name="Mounted">Zamontowane urządzenia do odmontowania.</param>
/// <param name="Unlocked">Otwarte kontenery LUKS do zamknięcia (ich wnętrza są już wtedy odmontowane).</param>
public sealed record DriveEject(string Disk, string Name, IReadOnlyList<BlockDevice> Mounted, IReadOnlyList<BlockDevice> Unlocked)
{
    /// <summary>To podłączony plik z obrazem dysku: po odmontowaniu odłącza się plik, a nie wyłącza zasilanie.</summary>
    public bool Image { get; init; }

    // Dysk, z którego działa system: „bezpieczne odłączenie” skończyłoby się zawieszeniem komputera.
    static readonly HashSet<string> SystemMounts = new(StringComparer.Ordinal)
    {
        "/", "/boot", "/boot/efi", "/efi", "/home", "/usr", "/var", "[SWAP]",
    };

    // Zwykłe dyski wewnętrzne. SATA potrafi się przedstawiać jako „hotplug”, choć nikt jej nie wyjmuje.
    static readonly HashSet<string> InternalTransports = new(StringComparer.OrdinalIgnoreCase) { "sata", "ata", "sas", "nvme", "virtio" };

    /// <summary>
    /// Dysk, na którym leży urządzenie <paramref name="device"/> (partycja, wnętrze LUKS albo cały dysk), także podłączony
    /// obraz dysku. Null, gdy go nie ma, nie jest wymienny albo działa z niego system.
    /// </summary>
    /// <param name="all">Wszystkie urządzenia z <see cref="BlockDevices.Parse"/>.</param>
    public static DriveEject? For(IReadOnlyList<BlockDevice> all, string device, Func<long, string> size)
    {
        var self = all.FirstOrDefault(d => d.Path == device || d.MountPoints.Contains(device));
        if (self == null || !self.IsImage && (!self.Removable || self.Transport != null && InternalTransports.Contains(self.Transport))) return null;
        var parts = all.Where(d => d.Disk == self.Disk).ToList();
        // squashfs: paczki snap i systemy z płyty, też podłączone jako obrazy.
        if (parts.Any(d => d.Type == "rom" || d.FsType == "squashfs" || d.MountPoints.Any(SystemMounts.Contains))) return null;
        // Lista idzie od dysku w głąb, więc od końca: najpierw wnętrze, potem to, w czym leży.
        parts.Reverse();
        var named = self.IsImage ? DiskImages.Volumes(all, self.Disk) : parts.Where(BlockDevices.HasUserData).ToList();
        var model = parts[^1].Model?.Trim();
        var name = named is [var only] && Label(only) is { } label ? label
            : named.Count(d => !d.IsLocked) == 1 && Label(named.First(d => !d.IsLocked)) is { } inside ? inside
            : !string.IsNullOrEmpty(model) ? model
            : L.T($"Dysk {size(parts[^1].Size)}");
        return new DriveEject(self.Disk, name, parts.Where(d => d.IsMounted).ToList(),
            parts.Where(d => d.IsLocked && BlockDevices.Unlocked(all, d.Path) != null).ToList()) { Image = self.IsImage };

        static string? Label(BlockDevice d) =>
            !string.IsNullOrWhiteSpace(d.Label) ? d.Label.Trim() : !string.IsNullOrWhiteSpace(d.PartLabel) ? d.PartLabel.Trim() : null;
    }

    /// <summary>
    /// Czy po odmontowaniu wyłączyć zasilanie dysku. Nie w czytniku kart i napędzie płyt: wyłączyłby się cały czytnik
    /// i następnej karty już by nie zobaczył.
    /// </summary>
    /// <param name="media">Rodzaje nośników z udisks (<c>MediaCompatibility</c>), np. <c>flash_sd</c>, <c>optical_cd</c>, <c>thumb</c>.</param>
    public static bool PowersOff(bool canPowerOff, IEnumerable<string> media) =>
        canPowerOff && !media.Any(m => m.StartsWith("flash", StringComparison.Ordinal) || m.StartsWith("optical", StringComparison.Ordinal));
}

/// <summary>Programy, które trzymają pliki albo foldery pod danym miejscem (Linux) - to one nie pozwalają odmontować dysku.</summary>
public static class MountUsers
{
    /// <summary>
    /// Co zrobić, żeby dysk dało się odłączyć: własna praca programu ma pierwszeństwo, bo rada „zamknij pliki w tym
    /// programie” nic wtedy nie mówi. Null, gdy nic go nie trzyma.
    /// </summary>
    /// <param name="working">Operacje tego programu na dysku, np. „Kopiowanie: „a.zip” → pendrive”.</param>
    /// <param name="users">Programy z <see cref="Find"/>.</param>
    /// <param name="self">Numer procesu tego programu.</param>
    public static string? Reason(string drive, IReadOnlyCollection<string> working, IReadOnlyCollection<(int Pid, string Name)> users, int self)
    {
        if (working.Count > 0)
            return L.F("Na dysku „{0}” trwa jeszcze praca:", drive) + "\n" + string.Join("\n", working) + "\n\n"
                   + L.T("Poczekaj, aż się skończy, albo ją przerwij, a potem odłącz dysk jeszcze raz. Postęp pokazuje Ctrl+J.");
        var others = users.Where(u => u.Pid != self).Select(u => u.Name).Distinct().ToList();
        if (others.Count > 0)
            return L.F("Dysku „{0}” używa teraz: {1}.", drive, string.Join(", ", others)) + "\n\n"
                   + L.T("Zamknij tam pliki i foldery z tego dysku i spróbuj ponownie.");
        return users.Count == 0 ? null
            : L.F("Explorer3000 jeszcze czyta z dysku „{0}”, np. do podglądu albo liczenia rozmiarów. Zamknij podgląd i spróbuj ponownie za chwilę.", drive);
    }

    /// <summary>
    /// Nazwy programów z otwartym plikiem albo folderem pod jednym z <paramref name="mountPoints"/>. Widać tylko programy tego
    /// samego użytkownika, bo cudzych system nie pokazuje.
    /// </summary>
    public static List<(int Pid, string Name)> Find(IReadOnlyCollection<string> mountPoints, string proc = "/proc")
    {
        var result = new List<(int, string)>();
        if (mountPoints.Count == 0) return result;
        foreach (var dir in Directory.EnumerateDirectories(proc))
        {
            if (!int.TryParse(Path.GetFileName(dir), out int pid) || !Uses(dir)) continue;
            string name;
            try { name = File.ReadAllText(Path.Combine(dir, "comm")).Trim(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // skończył się w trakcie
            result.Add((pid, name));
        }
        return result;

        bool Uses(string process)
        {
            if (Inside(Path.Combine(process, "cwd")) || Inside(Path.Combine(process, "exe"))) return true;
            try { return Directory.EnumerateFileSystemEntries(Path.Combine(process, "fd")).Any(Inside); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        bool Inside(string link)
        {
            try { return new FileInfo(link).LinkTarget is { } target && mountPoints.Any(m => PathUtil.IsSameOrInside(target, m)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}
