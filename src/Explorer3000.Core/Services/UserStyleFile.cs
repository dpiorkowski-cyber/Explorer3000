using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Pilnuje pliku <see cref="UserStyle.FileName"/>: czyta go przy starcie i po każdej zmianie. Plik bywa podmieniany w całości
/// (zapis obok i zmiana nazwy) albo jest dowiązaniem do pliku innego programu, dlatego obserwowane są oba foldery.
/// </summary>
public sealed class UserStyleFile : IDisposable
{
    readonly Action _changed;
    readonly Timer _reload;
    readonly object _lock = new();
    FileSystemWatcher? _watcher, _targetWatcher;
    string? _text, _watchedTarget;
    int _retries;
    bool _disposed;

    /// <param name="changed">Po zmianie kolorów, w wątku z puli.</param>
    public UserStyleFile(Action changed) : this(System.IO.Path.Combine(ConfigService.Dir, UserStyle.FileName), changed) { }

    internal UserStyleFile(string path, Action changed)
    {
        Path = path;
        _changed = changed;
        _reload = new Timer(_ => Reload(notify: true));
        try { SafeFile.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); } // pierwsze uruchomienie: folderu jeszcze nie ma
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _watcher = Watch(path);
        Reload(notify: false);
    }

    public string Path { get; }

    public UserStyle Style { get; private set; } = UserStyle.None;

    public bool Exists => File.Exists(Path);

    /// <summary>Tworzy przykładowy plik. Istniejącego nie rusza.</summary>
    public void CreateExample(Models.ColorTheme? theme)
    {
        if (Exists) return;
        SafeFile.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        SafeFile.Write(Path, Encoding.UTF8.GetBytes(UserStyle.Example(theme)));
    }

    internal static string? ReadText(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[UserStyle.MaxBytes + 1];
            int length = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
            return length > UserStyle.MaxBytes ? "" : Encoding.UTF8.GetString(data, 0, length).TrimStart('\uFEFF');
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    void Reload(bool notify)
    {
        lock (_lock)
        {
            if (_disposed) return;
            string? text;
            try { text = ReadText(Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Program, który zapisuje plik, trzyma go jeszcze otwartego (Windows): kilka prób, potem do następnej zmiany.
                if (_retries++ < 5) _reload.Change(300, Timeout.Infinite);
                return;
            }
            _retries = 0;
            WatchTarget();
            if (text == _text) return;
            _text = text;
            Style = text == null ? UserStyle.None : UserStyle.Parse(text);
        }
        if (notify) _changed();
    }

    /// <summary>Dowiązanie: zmiana pliku, na który wskazuje, nie daje zdarzenia w folderze ustawień.</summary>
    void WatchTarget()
    {
        string? target = null;
        try { target = File.ResolveLinkTarget(Path, returnFinalTarget: true)?.FullName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (target == _watchedTarget) return;
        _targetWatcher?.Dispose();
        _watchedTarget = target;
        _targetWatcher = target == null ? null : Watch(target);
    }

    FileSystemWatcher? Watch(string file)
    {
        try
        {
            var watcher = new FileSystemWatcher(System.IO.Path.GetDirectoryName(file)!, System.IO.Path.GetFileName(file))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler changed = (_, _) => Later();
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, _) => Later();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        // Brak folderu albo limit obserwowanych plików w systemie: kolory zostają takie jak przy starcie.
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Zapis to zwykle kilka zdarzeń, a w połowie zapisu plik jest niepełny: czytany dopiero, gdy ucichnie.</summary>
    void Later()
    {
        try { _reload.Change(150, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _watcher?.Dispose();
            _targetWatcher?.Dispose();
            _reload.Dispose();
        }
    }
}
