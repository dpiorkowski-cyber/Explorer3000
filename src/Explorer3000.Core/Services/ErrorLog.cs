using System.Reflection;

namespace Explorer3000.Services;

/// <summary>
/// Nieoczekiwane błędy z pełnym śladem do <c>bledy.log</c> w folderze konfiguracji (Windows i Linux). Sam komunikat
/// wyjątku (np. „Wartość zero parametru Hwnd…”) zwykle nie mówi, skąd błąd - ślad pozwala go znaleźć ze zgłoszenia.
/// </summary>
public static class ErrorLog
{
    /// <summary>Plik dziennika (nie rośnie bez końca: powyżej 1 MB zaczyna od nowa, poprzedni zostaje jako .old).</summary>
    public static string FilePath => Path.Combine(ConfigService.Dir, "bledy.log");

    const long MaxBytes = 1024 * 1024;
    static readonly object Gate = new();

    /// <summary>Dopisuje wyjątek; zwraca ścieżkę pliku albo null, gdy zapis się nie udał.</summary>
    public static string? Write(Exception ex, string? where = null)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(ConfigService.Dir);
                var path = FilePath;
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);
                var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                              ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "?";
                var plus = version.IndexOf('+');
                if (plus > 0) version = version[..plus];
                var head = L.T($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} (wersja {version}, {Environment.OSVersion.Platform}){(where != null ? ", " + where : "")} =====");
                File.AppendAllText(path, $"{head}\n{ex}\n\n");
                return path;
            }
        }
        catch
        {
            return null;
        }
    }
}
