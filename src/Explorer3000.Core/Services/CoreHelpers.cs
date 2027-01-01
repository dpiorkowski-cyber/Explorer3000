using System.IO;
using Explorer3000.Models;

namespace Explorer3000.Services;

public static class Fmt
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{Math.Ceiling(kb):N0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:N1} MB";
        double gb = mb / 1024.0;
        if (gb < 1024) return $"{gb:N1} GB";
        return $"{gb / 1024.0:N1} TB";
    }

    /// <summary>1 element, 2 elementy, 5 elementów, 22 elementy...</summary>
    public static string Items(int n)
    {
        return L.Pl(n, "element", "elementy", "elementów");
    }

    public static string Count(int n) => $"{n} {Items(n)}";

    /// <summary>
    /// Data na ekranie, wszędzie tak samo jak w kolumnie „Data modyfikacji”: 26.12.2026 00:45. Nazwy plików, raporty
    /// i zapis na dysku mają własne formaty.
    /// </summary>
    /// <param name="seconds">Z sekundami: tam, gdzie porównuje się dwie daty tego samego pliku.</param>
    public static string When(DateTime t, bool seconds = false) =>
        t.ToString(seconds ? "dd.MM.yyyy HH:mm:ss" : "dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Data tak, jak się o niej myśli: „wczoraj, wtorek 29.12.2026”, „3 godziny”. Dla list, w których szuka się dnia
/// (kopie, wersje), a nie dokładnej sekundy.
/// </summary>
public static class DayText
{
    public static string Day(DateTime t, DateTime now)
    {
        var date = $"{Weekday(t.DayOfWeek)} {t.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)}";
        return t.Date == now.Date ? L.T($"dziś, {date}") : t.Date == now.Date.AddDays(-1) ? L.T($"wczoraj, {date}") : date;
    }

    /// <summary>Krótko, do napisu na przycisku: „30.12, 07:00”, z innego roku „30.12.2025, 07:00”.</summary>
    public static string Short(DateTime t, DateTime now) =>
        t.ToString(t.Year == now.Year ? "dd.MM, HH:mm" : "dd.MM.yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static string Ago(DateTime t, DateTime now)
    {
        var span = now - t;
        if (span < TimeSpan.Zero) return L.T("w przyszłości");
        if (span.TotalMinutes < 1) return L.T("przed chwilą");
        int minutes = (int)span.TotalMinutes, hours = (int)span.TotalHours, days = (now.Date - t.Date).Days, months = days / 30, years = days / 365;
        return hours < 1 ? $"{minutes} {L.Pl(minutes, "minuta", "minuty", "minut")}"
            : hours < 24 ? $"{hours} {L.Pl(hours, "godzina", "godziny", "godzin")}"
            : days < 60 ? $"{days} {L.Pl(days, "dzień", "dni", "dni")}"
            : days < 730 ? $"{months} {L.Pl(months, "miesiąc", "miesiące", "miesięcy")}"
            : $"{years} {L.Pl(years, "rok", "lata", "lat")}";
    }

    static string Weekday(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => L.T("poniedziałek"),
        DayOfWeek.Tuesday => L.T("wtorek"),
        DayOfWeek.Wednesday => L.T("środa"),
        DayOfWeek.Thursday => L.T("czwartek"),
        DayOfWeek.Friday => L.T("piątek"),
        DayOfWeek.Saturday => L.T("sobota"),
        _ => L.T("niedziela"),
    };
}

/// <summary>Rodzaje plików po rozszerzeniu, wspólne dla obu systemów.</summary>
public static class FileKinds
{
    /// <summary>Archiwa i obrazy płyt: ikona w innym kolorze niż folder, żeby się nie myliły.</summary>
    public static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz2", ".zst", ".lz", ".lzma", ".cab",
        ".deb", ".rpm", ".iso", ".img", ".appimage",
    };

    public static bool IsArchive(string name) => Archives.Contains(Path.GetExtension(name));
}

/// <summary>Operacje na ścieżkach działające na Windows (bez rozróżniania wielkości liter) i Linuxie (z rozróżnianiem).</summary>
public static class PathUtil
{
    public static readonly StringComparison Cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    static readonly char[] Separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// Bez elementów leżących w innym elemencie z listy (i bez powtórzeń): folder usunięty albo przeniesiony zabiera je
    /// ze sobą. „W środku” tylko naprawdę - przez dowiązanie po drodze to inny plik i zostaje na liście.
    /// </summary>
    public static List<string> TopLevel(IReadOnlyList<string> paths)
    {
        var all = paths.ToHashSet(Comparer);
        var known = new Dictionary<string, bool>(Comparer); // tysiące plików z jednego folderu: folder sprawdzany raz
        return paths.Distinct(Comparer).Where(p => !Covered(p)).ToList();

        bool Covered(string path)
        {
            if (Path.GetDirectoryName(path) is not { Length: > 0 } parent) return false;
            if (!known.TryGetValue(parent, out var covered))
                known[parent] = covered = new DirectoryInfo(parent).LinkTarget == null && (all.Contains(parent) || Covered(parent));
            return covered;
        }
    }

    /// <summary>Ścieżka z katalogiem domowym skróconym do „~” (jak w pasku adresu): w wąskiej kolumnie widać jej koniec.</summary>
    public static string Short(string path)
    {
        if (OperatingSystem.IsWindows()) return path;
        var home = KnownPaths.Profile.TrimEnd('/');
        return home.Length > 1 && (path == home || path.StartsWith(home + "/", StringComparison.Ordinal)) ? "~" + path[home.Length..] : path;
    }

    /// <summary>
    /// Nazwa do pokazania: znaki sterujące i odwracające kierunek tekstu zastąpione widocznym znakiem, żeby nazwa nie
    /// udawała innego rozszerzenia ani dodatkowych wierszy komunikatu.
    /// </summary>
    public static string Printable(string name)
    {
        static bool Hidden(char c) => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';
        if (!name.Any(Hidden)) return name;
        return string.Create(name.Length, name, static (chars, source) =>
        {
            for (int i = 0; i < chars.Length; i++) chars[i] = Hidden(source[i]) ? '\uFFFD' : source[i];
        });
    }

    /// <summary>Ta sama ścieżka po przeniesieniu folderu <paramref name="from"/> do <paramref name="to"/>. Inna (także pusta) bez zmian.</summary>
    public static string Rebase(string path, string from, string to) =>
        path.Length > 0 && IsSameOrInside(path, from) ? Path.Join(to, path[from.Length..]) : path;

    /// <summary>Pełna ścieżka bez końcowego separatora (poza katalogiem głównym).</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd(Separators) : full;
    }

    public static bool SamePath(string? a, string? b)
    {
        if (a == null || b == null) return false;
        var x = a.TrimEnd(Separators);
        var y = b.TrimEnd(Separators);
        return string.Equals(x, y, Cmp);
    }

    public static bool IsSameOrInside(string child, string parent)
    {
        child = Normalize(child);
        parent = Normalize(parent);
        return SamePath(child, parent) ||
               child.StartsWith(parent.TrimEnd(Separators) + Path.DirectorySeparatorChar, Cmp);
    }

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Przeciąganie domyślnie kopiuje (jak Eksplorator Windows), gdy coś przechodzi między serwerem a dyskiem
    /// albo między różnymi dyskami / udziałami (np. dysk lokalny → <c>\\IP\udział</c>, na Linuksie → udział z gvfs).
    /// W obrębie jednego dysku domyślnie przenosi.
    /// </summary>
    public static bool DragCopiesByDefault(IEnumerable<string> paths, string target)
    {
        // Z archiwum tylko kopia (archiwa są tylko do odczytu).
        if (paths.Any(Archives.IsEntry)) return true;
        // W obrębie jednego serwera (to samo połączenie) przenosi - na serwerze to zwykła zmiana nazwy.
        if (RemotePath.IsRemote(target))
            return !RemotePath.TryParse(target, out var tr)
                || paths.Any(p => !RemotePath.TryParse(p, out var pr) || !string.Equals(pr.Authority, tr.Authority, StringComparison.OrdinalIgnoreCase));
        string? t = null;
        foreach (var p in paths)
        {
            if (RemotePath.IsRemote(p)) return true;
            try
            {
                t ??= VolumeOf(target);
                if (!string.Equals(VolumeOf(p), t, Cmp)) return true;
            }
            catch { return true; }
        }
        return false;
    }

    static (DateTime At, string[] Mounts)? _mounts;

    /// <summary>Wolumin ścieżki: Windows - korzeń (C:\, \\serwer\udział); Linux - punkt montowania, a w gvfs osobny udział.</summary>
    internal static string VolumeOf(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(full) ?? full;
        // gvfs to jeden punkt montowania dla wszystkich serwerów: udział = pierwszy katalog pod nim.
        int g = full.IndexOf("/gvfs/", StringComparison.Ordinal);
        if (g >= 0)
        {
            int end = full.IndexOf('/', g + 6);
            return end < 0 ? full : full[..end];
        }
        if (_mounts is not { } m || DateTime.UtcNow - m.At > TimeSpan.FromSeconds(10))
        {
            string[] list;
            try { list = MountTable.Roots().Select(r => r.TrimEnd('/')).ToArray(); }
            catch { list = []; }
            _mounts = m = (DateTime.UtcNow, list);
        }
        return m.Mounts.Where(r => full == r || full.StartsWith(r + "/", StringComparison.Ordinal) || r == "")
            .OrderByDescending(r => r.Length).FirstOrDefault() ?? "/";
    }

    /// <summary>
    /// Potok, gniazdo albo urządzenie (także za dowiązaniem). Samo otwarcie takiego „pliku” czeka na drugą stronę,
    /// więc zawiesza okno albo wątek - nic, co tylko zagląda do środka, nie może go otwierać.
    /// </summary>
    public static bool IsSpecialFile(string path) =>
        UnixNative.Supported && UnixNative.Stat(path, follow: true, out var st) && st.IsSpecial;

    /// <summary>"raport.pdf" -> "raport (2).pdf" (lub kolejny wolny numer).</summary>
    public static string UniqueName(string path, bool isDirectory)
    {
        var dir = Path.GetDirectoryName(path)!;
        var file = Path.GetFileName(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, NumberedName(file, isDirectory, i));
            if (!Exists(candidate)) return candidate;
        }
    }

    /// <summary>
    /// „raport.pdf” + 2 → „raport (2).pdf”; „.bashrc” → „.bashrc (2)” (zostaje plikiem ukrytym). Długa nazwa jest
    /// skracana, żeby z numerem zmieściła się w limicie systemu plików.
    /// </summary>
    internal static string NumberedName(string file, bool isDirectory, int number) => WithTail(file, isDirectory, $" ({number})");

    /// <summary>Nazwa z dopiskiem przed rozszerzeniem, z tymi samymi zasadami co <see cref="NumberedName"/>.</summary>
    internal static string WithTail(string file, bool isDirectory, string tail)
    {
        var ext = isDirectory ? "" : Path.GetExtension(file);
        if (ext.Length == file.Length) ext = "";
        var name = file[..^ext.Length];
        // „a.tar.gz” to jedno rozszerzenie: z numerem w środku archiwum przestawało się otwierać.
        if (ext.Length > 0 && name.Length > 4 && name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) && Archives.IsTarFamily(file))
            (name, ext) = (name[..^4], name[^4..] + ext);
        tail += ext;
        int Length(string s) => OperatingSystem.IsWindows() ? s.Length : System.Text.Encoding.UTF8.GetByteCount(s);
        while (name.Length > 1 && Length(name + tail) > 255)
            name = name[..^(char.IsLowSurrogate(name[^1]) && name.Length > 2 ? 2 : 1)];
        return name + tail;
    }

    /// <summary>Zmiana nazwy albo przeniesienie; istniejącego celu nigdy nie zastępuje (<see cref="IOException"/>).</summary>
    public static void Move(string src, string dst)
    {
        WinNames.Check(src);
        WinNames.Check(dst);
        int error = FsEntry.RenameNew(src, dst);
        if (error == 0) return;
        // Dysk bez rozróżniania wielkości liter poza Windows (pamięć i karta telefonu, exFAT): przy zmianie samej
        // wielkości cel „już istnieje”, bo to ten sam wpis, a .NET odmawia (folder) - zmiana przez nazwę tymczasową.
        if (!OperatingSystem.IsWindows() && IsOwnCaseVariant(src, dst))
        {
            MoveThroughTemporaryName(src, dst);
            return;
        }
        // Dysk bez rozróżniania wielkości liter: „Foto” i „foto” to ten sam wpis - .NET umie zmienić samą wielkość.
        if (error == FsEntry.EEXIST && !(string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) && FsEntry.Same(src, dst)))
            throw new IOException(L.T($"Plik „{Path.GetFileName(dst)}” już istnieje."));
        // Inny dysk albo system plików bez tej możliwości: droga .NET, z jej wyjątkami.
        if (error is not (FsEntry.EEXIST or FsEntry.EXDEV) && !FsEntry.RenameNewUnsupported(error))
            throw FsEntry.Refused(error);
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else FsEntry.MoveFileNew(src, dst);
    }

    /// <summary>
    /// Czy <paramref name="dst"/> to ta sama nazwa inną wielkością liter i w folderze nie ma osobnego wpisu o
    /// dokładnie takiej nazwie (na dysku z rozróżnianiem liter byłby to inny plik).
    /// </summary>
    internal static bool IsOwnCaseVariant(string src, string dst)
    {
        if (src == dst || !string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) return false;
        var parent = Path.GetDirectoryName(dst);
        if (string.IsNullOrEmpty(parent) || parent != Path.GetDirectoryName(src)) return false;
        var name = Path.GetFileName(dst);
        return !Directory.EnumerateFileSystemEntries(parent).Any(e => Path.GetFileName(e) == name);
    }

    /// <summary>Zmiana nazwy w dwóch krokach (w tym samym folderze); nieudany drugi krok przywraca starą nazwę.</summary>
    internal static void MoveThroughTemporaryName(string src, string dst)
    {
        // Krótka nazwa, bo dopisek do długiej przekroczyłby limit 255 bajtów.
        var temp = Path.Combine(Path.GetDirectoryName(src)!, ".e3k-nazwa-" + Guid.NewGuid().ToString("N")[..8]);
        Move(src, temp);
        try
        {
            Move(temp, dst);
        }
        catch (Exception ex)
        {
            try { Move(temp, src); }
            catch
            {
                // Ktoś zajął w tej chwili także starą nazwę: ukryty plik z losową nazwą trzeba wskazać, inaczej wygląda na stratę.
                throw new IOException(L.T($"Nie udało się zmienić nazwy „{Path.GetFileName(src)}”. Element jest teraz pod nazwą:\n{temp}"), ex);
            }
            throw;
        }
    }

    public static string DisplayName(string folder)
    {
        if (RemotePath.IsRemote(folder)) return RemotePath.Name(folder);
        var name = Path.GetFileName(folder.TrimEnd(Separators));
        return string.IsNullOrEmpty(name) ? folder : name;
    }
}

/// <summary>Sortowanie "naturalne" jak w eksploratorach: plik2 przed plik10, bez wielkości liter.</summary>
public static class NaturalComparer
{
    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;

        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            char ca = a[i], cb = b[j];
            if (char.IsDigit(ca) && char.IsDigit(cb))
            {
                int si = i, sj = j;
                while (si < a.Length && a[si] == '0') si++;
                while (sj < b.Length && b[sj] == '0') sj++;
                int ei = si, ej = sj;
                while (ei < a.Length && char.IsDigit(a[ei])) ei++;
                while (ej < b.Length && char.IsDigit(b[ej])) ej++;
                int lenA = ei - si, lenB = ej - sj;
                if (lenA != lenB) return lenA.CompareTo(lenB);
                for (int k = 0; k < lenA; k++)
                {
                    int d = a[si + k].CompareTo(b[sj + k]);
                    if (d != 0) return d;
                }
                i = ei;
                j = ej;
                continue;
            }
            int c = string.Compare(a, i, b, j, 1, StringComparison.CurrentCultureIgnoreCase);
            if (c != 0) return c;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}

/// <summary>Teksty do kolumn analizy, wspólne dla obu systemów.</summary>
public static class AnalysisText
{
    public static string ZoneName(int zone) => zone switch
    {
        0 => L.T("Komputer lokalny"),
        1 => L.T("Intranet"),
        2 => L.T("Zaufane"),
        3 => L.T("Internet"),
        4 => L.T("Niezaufane"),
        _ => L.T($"Strefa {zone}"),
    };

    public static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? u.Host : null;
    }
}
