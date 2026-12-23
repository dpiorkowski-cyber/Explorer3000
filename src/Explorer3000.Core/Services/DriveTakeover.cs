using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// „Przejmij dysk” (Linux): dysk z systemem plików z prawami Uniksa (ext4, btrfs…) sformatowany jako root ma katalog
/// główny należący do roota - po zamontowaniu przez udisks użytkownik nie może na nim nic zapisać. Rozwiązanie:
/// właścicielem samego katalogu głównego zostaje użytkownik (<see cref="ChownScript"/> przez pkexec, bez podfolderów).
/// Czysta logika: które montowania się nadają i która ścieżka z komunikatu błędu na nie wskazuje.
/// </summary>
public static partial class DriveTakeover
{
    /// <summary>Systemy plików z właścicielem pliku na dysku (FAT / exFAT / NTFS mają właściciela z opcji montowania).</summary>
    static readonly HashSet<string> PosixFs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "jfs", "nilfs2", "bcachefs", "reiserfs",
    };

    /// <summary>
    /// Montowanie, które wolno przejąć: system plików z prawami Uniksa i punkt montowania dysku danych -
    /// <c>/run/media/&lt;użytkownik&gt;/…</c> (udisks), <c>/media/…</c> albo <c>/mnt/…</c> (np. „Zamontuj na stałe”),
    /// nigdy sam <c>/media</c>, <c>/mnt</c> ani foldery systemu.
    /// </summary>
    public static bool Applies(string fsType, string mountRoot, string userName)
    {
        if (!PosixFs.Contains(fsType)) return false;
        var root = mountRoot.TrimEnd('/');
        if (root.Contains("/../") || root.EndsWith("/..")) return false;
        string[] bases = [$"/run/media/{userName}/", "/media/", "/mnt/"];
        return bases.Any(b => root.StartsWith(b, StringComparison.Ordinal) && root.Length > b.Length);
    }

    /// <summary>Montowanie zawierające ścieżkę (najdłuższy pasujący punkt montowania).</summary>
    public static MountLine? MountOf(string path, IEnumerable<MountLine> mounts)
    {
        var p = path.TrimEnd('/');
        return mounts.Where(m => m.Root == "/" || p == m.Root || p.StartsWith(m.Root.TrimEnd('/') + "/", StringComparison.Ordinal))
            .OrderByDescending(m => m.Root.Length).FirstOrDefault();
    }

    /// <summary>Kod <see cref="ChownScript"/>: to już nie jest ten sam punkt montowania.</summary>
    public const int ChownPathExit = 5;

    /// <summary>
    /// <c>sh -c SKRYPT sh PUNKT uid:gid</c> jako root. Wchodzi do folderu i sprawdza, że to nadal ten punkt
    /// montowania, a właściciela zmienia „.” - folder podmieniony na dowiązanie, gdy czekało okno hasła, nie skieruje
    /// chown na np. /etc.
    /// </summary>
    public const string ChownScript = """
        set -e
        cd -P -- "$1" || exit 5
        [ "$(pwd -P)" = "$1" ] || exit 5
        mountpoint -q . || exit 5
        chown -- "$2" .
        """;

    public static string[] ChownCommand(string root, uint uid, uint gid) =>
        ["/bin/sh", "-c", ChownScript.Replace("\r", ""), "sh", root, $"{uid}:{gid}"];

    [GeneratedRegex(@"(?:path|ścieżki) ['‘“„](/[^'’”\n]+)['’”]")] // i18n: bez tłumaczenia
    private static partial Regex DeniedPath();

    /// <summary>
    /// Ścieżka z komunikatu o braku uprawnień (.NET: <c>Access to the path '/…' is denied.</c>, także w tłumaczeniu).
    /// Null, gdy komunikat nie mówi o braku uprawnień albo nie podaje ścieżki.
    /// </summary>
    public static string? DeniedPathIn(string message)
    {
        if (!(message.Contains("denied", StringComparison.OrdinalIgnoreCase) || message.Contains("odmow", StringComparison.OrdinalIgnoreCase)
              || message.Contains("uprawnie", StringComparison.OrdinalIgnoreCase)))
            return null;
        var m = DeniedPath().Match(message);
        return m.Success ? m.Groups[1].Value : null;
    }
}
