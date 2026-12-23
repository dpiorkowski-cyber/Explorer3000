using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Wpis z dziennika błędów. <paramref name="Text"/>: rodzaj błędu, komunikat i ślad (jak w pliku, bez nagłówka).</summary>
public sealed record ErrorLogEntry(DateTime Time, string Version, string Where, string Text);

/// <summary>
/// Błędy z pełnym śladem w <c>bledy.log</c> w folderze konfiguracji (Windows i Linux): nieoczekiwane oraz te, które program
/// pokazał w oknie (<see cref="WriteShown"/>). Sam komunikat (np. „Wartość zero parametru Hwnd…”) zwykle nie mówi, skąd
/// błąd - ślad pozwala go znaleźć ze zgłoszenia (<see cref="BugReport"/>). Haseł i tokenów w pliku nie ma
/// (<see cref="SecretMask"/>), nazwy plików i serwerów są: plik zostaje na tym komputerze.
/// </summary>
public static partial class ErrorLog
{
    /// <summary>Plik dziennika (nie rośnie bez końca: powyżej 1 MB zaczyna od nowa, poprzedni zostaje jako .old).</summary>
    public static string FilePath => Path.Combine(ConfigService.Dir, "bledy.log");

    const long MaxBytes = 1024 * 1024;

    /// <summary>Jeden wpis: ślad nieskończonej rekurencji ma megabajty, a mówi tyle, co jego początek.</summary>
    const int MaxEntryChars = 20_000;

    /// <summary>Ten sam błąd w pętli (np. przy każdym odświeżeniu okna) wypchnąłby z dziennika wszystkie inne.</summary>
    static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(30);

    static readonly object Gate = new();
    static string? _lastText;
    static long _lastTicks;

    /// <summary>Wyjątki już zapisane: ten sam błąd nie trafia do dziennika drugi raz, gdy okno pokazuje jego komunikat.</summary>
    static readonly ConditionalWeakTable<Exception, object> Written = new();

    /// <summary>Dopisuje wyjątek; zwraca ścieżkę pliku albo null, gdy zapis się nie udał.</summary>
    public static string? Write(Exception ex, string? where = null)
    {
        try
        {
            var text = Describe(ex);
            lock (Gate)
            {
                Written.AddOrUpdate(ex, Gate);
                var path = FilePath;
                if (text == _lastText && Environment.TickCount64 - _lastTicks < RepeatWindow.TotalMilliseconds && File.Exists(path)) return path;
                SafeFile.CreateDirectory(ConfigService.Dir);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);
                var head = L.T($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} (wersja {Updates.CurrentLabel}, {Environment.OSVersion.Platform}){(where != null ? ", " + where : "")} =====");
                var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var log = new StreamWriter(path, Encoding.UTF8, options))
                    log.Write($"{head}\n{text}\n\n");
                _lastText = text;
                _lastTicks = Environment.TickCount64;
                return path;
            }
        }
        catch
        {
            return null;
        }
    }

    // =====================================================================
    // Błędy pokazane w oknach
    // =====================================================================

    /// <summary>
    /// Ostatnio rzucone wyjątki. Program łapie błąd i pokazuje w oknie sam jego komunikat; tu da się odnaleźć wyjątek ze
    /// śladem bez dopisywania go w każdym takim miejscu. Słabe odwołania: niczego nie zatrzymują w pamięci.
    /// </summary>
    static readonly WeakReference<Exception?>[] Recent = Enumerable.Range(0, 64).Select(_ => new WeakReference<Exception?>(null)).ToArray();
    static int _next = -1, _watching;

    /// <summary>Włącza zapamiętywanie rzucanych wyjątków. Raz, przy starcie programu.</summary>
    public static void Watch()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 0) AppDomain.CurrentDomain.FirstChanceException += OnThrown;
    }

    static void OnThrown(object? sender, FirstChanceExceptionEventArgs e)
    {
        // Rzucany dalej (await, throw;) zgłasza się na każdym poziomie - jeden wpis wystarcza.
        if (e.Exception is OperationCanceledException || Recent[_next & 63].TryGetTarget(out var last) && ReferenceEquals(last, e.Exception)) return;
        Recent[Interlocked.Increment(ref _next) & 63].SetTarget(e.Exception);
    }

    /// <summary>
    /// Komunikat pokazany użytkownikowi: gdy zawiera treść niedawnego wyjątku, zapisuje ten wyjątek ze śladem. Zwykłe
    /// informacje („Folder docelowy nie istnieje”) nie mają wyjątku i do dziennika nie trafiają.
    /// </summary>
    public static void WriteShown(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0, from = _next; i < Recent.Length; i++)
        {
            if (!Recent[(from - i) & 63].TryGetTarget(out var ex) || ex.Message.Length < 3 || !text.Contains(ex.Message, StringComparison.Ordinal)) continue;
            if (!Written.TryGetValue(ex, out _)) Write(ex, L.T("pokazany w oknie"));
            return;
        }
    }

    // =====================================================================
    // Opis wyjątku
    // =====================================================================

    /// <summary>Rodzaj, kod, komunikat i ślad, potem wyjątki wewnętrzne. Własny układ: <c>ToString()</c> wyjątku może dopisać cokolwiek.</summary>
    internal static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        Append(sb, ex, "", 0);
        return sb.Length <= MaxEntryChars ? sb.ToString().TrimEnd() : sb.ToString(0, MaxEntryChars).TrimEnd() + "\n   …";
    }

    static void Append(StringBuilder sb, Exception ex, string lead, int depth)
    {
        if (depth > 8 || sb.Length > MaxEntryChars) return;
        var message = SecretMask.Apply(ex.Message.Trim()).ReplaceLineEndings("\n");
        sb.Append(lead).Append(ex.GetType().FullName).Append(Code(ex)).Append(": ").Append(message).Append('\n');
        if (ex.StackTrace is { Length: > 0 } stack) sb.Append(stack.ReplaceLineEndings("\n").TrimEnd()).Append('\n');
        if (ex is AggregateException many)
            foreach (var inner in many.InnerExceptions.Take(5)) Append(sb, inner, " ---> ", depth + 1);
        else if (ex.InnerException is { } inner) Append(sb, inner, " ---> ", depth + 1);
    }

    /// <summary>Numer błędu z systemu albo serwera: komunikat bywa w języku systemu, a numer jest wszędzie ten sam.</summary>
    static string Code(Exception ex) => ex switch
    {
        SocketException s => $" [{s.SocketErrorCode}]",
        Win32Exception w => $" [{w.NativeErrorCode}]",
        HttpRequestException { StatusCode: { } status } => $" [HTTP {(int)status}]",
        ExternalException or IOException or UnauthorizedAccessException => string.Create(CultureInfo.InvariantCulture, $" [0x{ex.HResult:X8}]"),
        _ => "",
    };

    // =====================================================================
    // Odczyt
    // =====================================================================

    [GeneratedRegex(@"^===== (\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) \(\S+ ([^,()]+), [^()]*\)(?:, (.*))? =====\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Head();

    /// <summary>Najnowsze wpisy, od ostatniego. Bez dziennika albo przy błędzie odczytu - pusta lista.</summary>
    public static IReadOnlyList<ErrorLogEntry> Read(int max)
    {
        var list = new List<ErrorLogEntry>();
        foreach (var path in new[] { FilePath, FilePath + ".old" })
        {
            if (list.Count >= max) break;
            try
            {
                if (!File.Exists(path)) continue;
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file, Encoding.UTF8);
                list.AddRange(Parse(reader.ReadToEnd()).Reverse());
            }
            catch { }
        }
        return list.Count > max ? list.GetRange(0, max) : list;
    }

    internal static IEnumerable<ErrorLogEntry> Parse(string log)
    {
        var heads = Head().Matches(log);
        for (int i = 0; i < heads.Count; i++)
        {
            var m = heads[i];
            if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) continue;
            int start = m.Index + m.Length, end = i + 1 < heads.Count ? heads[i + 1].Index : log.Length;
            yield return new ErrorLogEntry(time, m.Groups[2].Value.Trim(), m.Groups[3].Value.Trim(), log[start..end].Trim('\r', '\n', ' '));
        }
    }
}
