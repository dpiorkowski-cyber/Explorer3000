using System.Collections.Concurrent;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Katalog motywów obok ustawień (<c>themes</c>): każdy własny albo zaimportowany motyw to osobny plik <see cref="ThemeFile"/>,
/// razem ze swoim obrazkiem w tle. Plik wrzucony tam ręcznie albo skryptem też jest na liście. Katalog programu się do tego
/// nie nadaje: należy do administratora, a aktualizacja podmienia go w całości.
/// Identyfikator motywu to przedrostek i nazwa pliku, więc nie zderzy się z gotowym motywem.
/// </summary>
public static class ThemeStore
{
    public const string FolderName = "themes";
    const string Prefix = "plik:";
    const int MaxName = 60;

    /// <summary>Odczytane pliki, żeby lista motywów nie czytała za każdym razem wszystkich obrazków. Null = tego pliku nie da się odczytać.</summary>
    static readonly ConcurrentDictionary<string, (DateTime Time, long Length, ColorTheme? Theme)> Read = new(StringComparer.Ordinal);

    public static string Dir => Path.Combine(ConfigService.Dir, FolderName);

    public static bool IsStored(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Motywy z katalogu według nazwy. Uszkodzony plik jest pomijany (z wpisem w dzienniku).</summary>
    public static List<ColorTheme> All() =>
        Files().Select(Load).OfType<ColorTheme>().DistinctBy(t => t.Id).OrderBy(ThemeColors.NameOf, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static ColorTheme? Find(string id) =>
        IsStored(id) && Files().FirstOrDefault(f => IdOf(f) == id) is { } file ? Load(file) : null;

    static string IdOf(string file) => Prefix + Path.GetFileNameWithoutExtension(file);

    /// <summary>Pliki motywów; bez katalogu albo dostępu do niego pusta lista.</summary>
    internal static List<string> Files(string? dir = null)
    {
        dir ??= Dir;
        try
        {
            return Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir).Where(f => Path.GetExtension(f).Equals(ThemeFile.Extension, StringComparison.OrdinalIgnoreCase)).ToList()
                : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    static ColorTheme? Load(string file)
    {
        var info = new FileInfo(file);
        try
        {
            // Dowiązanie: liczy się plik, na który wskazuje.
            if (info.ResolveLinkTarget(returnFinalTarget: true) is FileInfo target) info = target;
            var (time, length) = (info.LastWriteTimeUtc, info.Length);
            if (Read.TryGetValue(file, out var known) && (known.Time, known.Length) == (time, length)) return known.Theme;
            ColorTheme? theme = null;
            try
            {
                theme = ThemeFile.Read(file, stored: true);
                theme.Id = IdOf(file);
                if (theme.Name.Length == 0) theme.Name = Path.GetFileNameWithoutExtension(file);
            }
            catch (InvalidDataException ex) { ErrorLog.Write(ex, Path.GetFileName(file)); }
            Read[file] = (time, length, theme);
            return theme;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Zapisuje motyw i zwraca jego identyfikator. Nowy dostaje plik nazwany tak jak on, niczego nie nadpisuje.</summary>
    public static string Save(ColorTheme theme)
    {
        var files = Files();
        if (files.FirstOrDefault(f => IdOf(f) == theme.Id) is { } current)
        {
            Write(current, theme);
            return theme.Id;
        }
        var name = Path.GetFileNameWithoutExtension(ThemeFile.FileName(theme));
        if (name.Length > MaxName) name = name[..(char.IsHighSurrogate(name[MaxName - 1]) ? MaxName - 1 : MaxName)].TrimEnd(' ', '.');
        for (int i = 1; ; i++)
        {
            var file = Path.Combine(Dir, (i == 1 ? name : $"{name} {i}") + ThemeFile.Extension);
            // Wielkość liter nie odróżnia plików w Windows, a kopia ustawień bywa przenoszona między systemami.
            var taken = files.FirstOrDefault(f => Path.GetFileName(f).Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase));
            if (taken == null)
            {
                SafeFile.CreateDirectory(Dir);
                Write(file, theme);
                return IdOf(file);
            }
            // Ten sam motyw zapisany już wcześniej (przerwane przenoszenie z ustawień, przywrócona stara kopia).
            if (Load(taken) is { } same && same.SameAs(theme)) return same.Id;
        }
    }

    static void Write(string file, ColorTheme theme)
    {
        SafeFile.Write(file, ThemeFile.Export(theme));
        Read.TryRemove(file, out _);
    }

    public static void Delete(string id)
    {
        if (Files().FirstOrDefault(f => IdOf(f) == id) is not { } file) return;
        File.Delete(file);
        Read.TryRemove(file, out _);
    }

    /// <summary>
    /// Własne motywy z ustawień wersji 2.0.0 do katalogu motywów, raz przy starcie. Zwraca, czy ustawienia się zmieniły.
    /// Gdy się nie uda (pełny dysk), motywy zostają w ustawieniach i działają dalej.
    /// </summary>
    public static bool TakeOver(AppConfig config)
    {
        if (config.ColorThemes.Count == 0) return false;
        try
        {
            new ThemeDraft(config).SaveTo(config);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write(ex, FolderName);
            return false;
        }
    }

    /// <summary>
    /// Okno administratora ma własny folder ustawień z kopią ustawień użytkownika: przy starcie bierze z jego katalogu motywów
    /// same kolory. Obrazków nie, bo root nie powinien rozpakowywać cudzych plików graficznych.
    /// </summary>
    public static void TakeColorsFrom(string userConfigDir)
    {
        try
        {
            foreach (var old in Files()) File.Delete(old);
            foreach (var file in Files(Path.Combine(userConfigDir, FolderName)))
                try
                {
                    var theme = ThemeFile.Read(file, stored: true);
                    theme.Picture = null;
                    SafeFile.CreateDirectory(Dir);
                    Write(Path.Combine(Dir, Path.GetFileName(file)), theme);
                }
                catch (InvalidDataException) { } // uszkodzony plik zgłasza zwykłe okno
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex, FolderName); }
    }

    // ---------------------------------------------------------------- pełna kopia programu

    /// <summary>
    /// Pliki motywów do kopii: nazwa → treść. Plik, do którego nie ma dostępu, trafia do <paramref name="unreadable"/>. Uszkodzony
    /// jest pomijany: inaczej każda następna kopia byłaby niepełna.
    /// </summary>
    internal static Dictionary<string, string> ForBackup(ICollection<string> unreadable)
    {
        var themes = new Dictionary<string, string>();
        foreach (var file in Files())
            try
            {
                if (Load(file) is { } theme) themes[Path.GetFileName(file)] = System.Text.Encoding.UTF8.GetString(ThemeFile.Export(theme));
                else File.OpenRead(file).Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable.Add(Path.GetFileName(file)); }
        return themes;
    }

    /// <summary>Motywy z kopii. Obecny plik z inną treścią zostaje obok, a motywy, których w kopii nie ma, zostają na liście.</summary>
    internal static void Restore(Dictionary<string, string>? themes)
    {
        foreach (var (name, text) in themes ?? new())
            try
            {
                // Tylko sama nazwa pliku: kopia nie może pisać poza katalogiem motywów.
                if (text == null || name != Path.GetFileName(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 || !name.EndsWith(ThemeFile.Extension, StringComparison.OrdinalIgnoreCase)) continue;
                var theme = ThemeFile.Import(System.Text.Encoding.UTF8.GetBytes(text), stored: true);
                var file = Path.Combine(Dir, name);
                if (File.Exists(file))
                {
                    if (Load(file) is { } now && now.SameAs(theme)) continue;
                    SafeFile.CopyAside(file, "przed-przywroceniem");
                }
                SafeFile.CreateDirectory(Dir);
                Write(file, theme);
            }
            // Sam wygląd: nie warto przez niego przerywać przywracania, w którym config.json jest już podmieniony.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { ErrorLog.Write(ex, name); }
    }
}
