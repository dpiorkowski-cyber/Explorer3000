using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Pokaż w folderze” z przeglądarek i innych programów (<c>org.freedesktop.FileManager1.ShowItems</c>): folder pliku
/// otwiera się z zaznaczonym plikiem. Działa, gdy Explorer3000 jest domyślnym menedżerem plików (jak na Windows).
/// </summary>
public sealed partial class MainWindow
{
    FileManagerBus? _fileManagerBus;
    bool _fileManagerBusWanted;

    /// <summary>Przy starcie: sprawdzenie ustawienia (xdg-mime) i szyna poza wątkiem okna.</summary>
    void StartFileManagerBus() => _ = Task.Run(() =>
    {
        bool enabled;
        try
        {
            // Nieudany odczyt to nie „wyłączone”: plik aktywacji zostaje.
            if (DefaultFileManager.CurrentDefault is not { } current) return;
            enabled = DefaultFileManager.IsOurs(current);
        }
        catch { return; }
        if (!enabled)
        {
            try { FileManagerBus.RemoveActivationFile(); } catch { }
            return;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdateFileManagerBus(true));
    });

    /// <summary>Włącza albo wyłącza usługę razem z ustawieniem domyślnego menedżera plików. Wołać z wątku okna.</summary>
    void UpdateFileManagerBus(bool enable)
    {
        _fileManagerBusWanted = enable;
        if (!enable)
        {
            _fileManagerBus?.Dispose();
            _fileManagerBus = null;
            return;
        }
        if (_fileManagerBus != null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                FileManagerBus.EnsureActivationFile(); // ścieżka programu mogła się zmienić (wersja przenośna)
                var bus = await FileManagerBus.StartAsync(
                    path => Avalonia.Threading.Dispatcher.UIThread.Post(() => OpenExternal(path)),
                    line => System.Diagnostics.Trace.WriteLine("FileManager1: " + line));
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_fileManagerBusWanted && _fileManagerBus == null) _fileManagerBus = bus;
                    else bus?.Dispose();
                });
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex, "FileManager1");
            }
        });
    }

    void StopFileManagerBus()
    {
        _fileManagerBusWanted = false;
        _fileManagerBus?.Dispose();
        _fileManagerBus = null;
    }
}
