using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Explorer3000;

/// <summary>
/// Tłumaczenia interfejsu. Tekstem źródłowym (kluczem) jest polski napis z kodu; słowniki angielskie leżą w
/// <c>Localization/en/*.json</c> (zasoby osadzone, jeden plik na obszar programu, wszystkie łączone).
/// <para>
/// Użycie: <c>L.T("Wstecz")</c>, także z interpolacją: <c>L.T($"Usunięto {n} plików")</c> - kluczem jest wtedy
/// <c>"Usunięto {0} plików"</c> (formaty i wyrównanie zostają: <c>{0:N0}</c>, <c>{1,8}</c>), a wartości wstawia się
/// do przetłumaczonego wzorca, więc w tłumaczeniu można zmienić ich kolejność. Liczebniki: <see cref="Pl"/>.
/// </para>
/// Język wybiera się raz przy starcie (<see cref="Init"/>); zmiana działa po ponownym uruchomieniu programu.
/// Brak tłumaczenia = polski tekst (nigdy pusty napis ani wyjątek).
/// </summary>
public static class L
{
    public const string Polish = "pl";
    public const string English = "en";

    /// <summary>Ustawienie „jak w systemie” (<see cref="Models.AppConfig.Language"/>).</summary>
    public const string SystemSetting = "System";

    static Dictionary<string, string>? _en;
    static readonly ConcurrentDictionary<string, byte> _missing = new();

    /// <summary>Bieżący język interfejsu: <see cref="Polish"/> albo <see cref="English"/>.</summary>
    public static string Language { get; private set; } = Polish;

    public static bool IsEnglish => Language == English;

    /// <summary>Teksty bez tłumaczenia, o które program pytał w tej sesji (do testów i diagnostyki).</summary>
    public static IReadOnlyCollection<string> Missing => _missing.Keys.ToList();

    /// <summary>Ustawia język z ustawienia (<c>System</c> / <c>pl</c> / <c>en</c>); wołać raz, przed pierwszym oknem.</summary>
    public static void Init(string? setting)
    {
        Language = Resolve(setting);
        _en = IsEnglish ? LoadEnglish() : null;
        if (FormatsFor(Language, CultureInfo.CurrentCulture) is { } formats) CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = formats;
    }

    /// <summary>
    /// Polskie okna na systemie w innym języku pokazywały „414,385 plików, 622.0 GB”: liczby, daty i kolejność
    /// alfabetyczna idą za językiem okien. Null: zostają z systemu, także przy angielskich oknach na polskim systemie.
    /// </summary>
    internal static CultureInfo? FormatsFor(string language, CultureInfo system)
    {
        if (language != Polish || system.TwoLetterISOLanguageName == Polish) return null;
        try { return CultureInfo.GetCultureInfo("pl-PL"); }
        catch (CultureNotFoundException) { return null; } // system bez danych o językach (libicu)
    }

    /// <summary>Język dla ustawienia: <c>pl</c> i <c>en</c> wprost, inaczej język systemu (polski tylko przy polskim systemie).</summary>
    public static string Resolve(string? setting) => setting switch
    {
        Polish => Polish,
        English => English,
        _ => SystemLanguage(),
    };

    /// <summary>Język systemu: polski, gdy system jest po polsku, w każdym innym przypadku angielski.</summary>
    public static string SystemLanguage()
    {
        var ui = CultureInfo.CurrentUICulture;
        if (!string.IsNullOrEmpty(ui.Name))
            return ui.TwoLetterISOLanguageName == Polish ? Polish : English;
        // Kultura niezmienna (Linux z InvariantGlobalization albo bez libicu): zmienne środowiskowe jak w gettext.
        foreach (var name in new[] { "LANGUAGE", "LC_ALL", "LC_MESSAGES", "LANG" })
        {
            var v = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(v) || v is "C" or "POSIX" or "C.UTF-8") continue;
            return v.Split(':')[0].StartsWith(Polish, StringComparison.OrdinalIgnoreCase) ? Polish : English;
        }
        return English;
    }

    /// <summary>Tłumaczy stały tekst.</summary>
    public static string T(string pl)
    {
        if (_en == null || string.IsNullOrEmpty(pl)) return pl;
        if (_en.TryGetValue(pl, out var en)) return en;
        _missing.TryAdd(pl, 0);
        return pl;
    }

    /// <summary>Tłumaczy tekst z interpolacją: kluczem jest wzorzec z <c>{0}</c>, <c>{1}</c>…</summary>
    public static string T(ref Handler text) => text.Format(_en);

    /// <summary>Tłumaczy wzorzec <see cref="string.Format(string, object[])"/> (gdy wzorzec przychodzi jako zmienna).</summary>
    public static string F(string plFormat, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(plFormat), args);

    /// <summary>
    /// Liczebnik: polskie formy (1 plik, 2 pliki, 5 plików); po angielsku kluczem jest <c>"plik|pliki|plików"</c>,
    /// a tłumaczeniem <c>"file|files"</c> (jedna i wiele).
    /// </summary>
    public static string Pl(long n, string one, string few, string many)
    {
        if (_en != null)
        {
            var key = one + "|" + few + "|" + many;
            if (_en.TryGetValue(key, out var en))
            {
                int bar = en.IndexOf('|');
                return bar < 0 ? en : (n == 1 ? en[..bar] : en[(bar + 1)..]);
            }
            _missing.TryAdd(key, 0);
        }
        if (n == 1) return one;
        long d = Math.Abs(n) % 10, h = Math.Abs(n) % 100;
        return d is >= 2 and <= 4 && h is < 12 or > 14 ? few : many;
    }

    /// <summary>Wczytany słownik (do testów: liczba wpisów, sprawdzanie kluczy).</summary>
    public static IReadOnlyDictionary<string, string> EnglishDictionary => _en ?? LoadEnglish(); // bez przypisania: nie przełącza języka

    static Dictionary<string, string> LoadEnglish()
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        var asm = typeof(L).Assembly;
        // Najpierw słowniki systemu (en/windows, en/linux, en/android: np. „Ten komputer” = This PC / Computer), potem wspólne;
        // pierwszy wpis wygrywa.
        string own = OperatingSystem.IsWindows() ? ".Localization.en.windows."
            : OperatingSystem.IsAndroid() ? ".Localization.en.android." : ".Localization.en.linux.";
        static bool IsPlatform(string n) => n.Contains(".Localization.en.windows.") || n.Contains(".Localization.en.linux.")
            || n.Contains(".Localization.en.android.");
        var names = asm.GetManifestResourceNames().Where(n => n.Contains(".Localization.en.") && n.EndsWith(".json")).ToList();
        foreach (var name in names.Where(n => n.Contains(own)).Order().Concat(names.Where(n => !IsPlatform(n)).Order()))
        {
            try
            {
                using var s = asm.GetManifestResourceStream(name)!;
                var part = JsonSerializer.Deserialize<Dictionary<string, string>>(s, new JsonSerializerOptions
                {
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
                if (part == null) continue;
                foreach (var (k, v) in part)
                    if (!string.IsNullOrEmpty(v)) dict.TryAdd(k, v);
            }
            catch { } // uszkodzony słownik: te teksty zostają po polsku
        }
        return dict;
    }

    /// <summary>Zbiera wzorzec (<c>"Usunięto {0} plików"</c>) i wartości z <c>$"…"</c>; formatuje po tłumaczeniu.</summary>
    [InterpolatedStringHandler]
    public ref struct Handler
    {
        readonly StringBuilder _pattern;
        readonly List<object?> _args;

        public Handler(int literalLength, int formattedCount)
        {
            _pattern = new StringBuilder(literalLength + formattedCount * 4);
            _args = new List<object?>(formattedCount);
        }

        public void AppendLiteral(string s) => _pattern.Append(s.Replace("{", "{{").Replace("}", "}}"));

        public void AppendFormatted<TValue>(TValue value) => Hole(value, 0, null);
        public void AppendFormatted<TValue>(TValue value, string? format) => Hole(value, 0, format);
        public void AppendFormatted<TValue>(TValue value, int alignment) => Hole(value, alignment, null);
        public void AppendFormatted<TValue>(TValue value, int alignment, string? format) => Hole(value, alignment, format);

        void Hole(object? value, int alignment, string? format)
        {
            _pattern.Append('{').Append(_args.Count.ToString(CultureInfo.InvariantCulture));
            if (alignment != 0) _pattern.Append(',').Append(alignment.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(format)) _pattern.Append(':').Append(format);
            _pattern.Append('}');
            _args.Add(value);
        }

        internal string Format(Dictionary<string, string>? en)
        {
            var key = _pattern.ToString();
            var pattern = key;
            if (en != null)
            {
                if (en.TryGetValue(key, out var t)) pattern = t;
                else _missing.TryAdd(key, 0);
            }
            try { return string.Format(CultureInfo.CurrentCulture, pattern, _args.ToArray()); }
            catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, key, _args.ToArray()); } // błędne tłumaczenie
        }
    }
}
