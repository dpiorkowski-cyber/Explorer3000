using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Pokaż w folderze” z przeglądarek i innych programów (<c>org.freedesktop.FileManager1.ShowItems</c>): folder pliku
/// otwiera się z zaznaczonym plikiem. Działa, gdy Explorer3000 jest domyślnym menedżerem plików (jak na Windows).
/// </summary>
public sealed partial class MainWindow
{
    static readonly TimeSpan HandOverLimit = TimeSpan.FromSeconds(3);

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
            FileManagerBus.Adopt(_ => { })?.Dispose();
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
                void Show(string path) => Avalonia.Threading.Dispatcher.UIThread.Post(() => OpenExternal(path));
                var bus = FileManagerBus.Adopt(Show)
                    ?? await FileManagerBus.StartAsync(Show, line => System.Diagnostics.Trace.WriteLine("FileManager1: " + line));
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_fileManagerBusWanted && _fileManagerBus == null) _fileManagerBus = bus;
                    else bus?.Dispose();
                });
                if (bus != null) await bus.StopIdleDolphinAsync();
                // Chwila na programy, które właśnie się zamykają albo dopiero startują z sesją.
                await Task.Delay(5000);
                if (_fileManagerBusWanted && await FileManagerHolderAsync() is { } holder) Notify(FileManagerHolderText(holder));
            }
            catch (Exception ex)
            {
                ErrorLog.Write(ex, "FileManager1");
            }
        });
    }

    /// <summary>Program, który odbiera „Pokaż w folderze” zamiast nas (Dolphin otwarty wcześniej), albo null.</summary>
    async Task<string?> FileManagerHolderAsync()
    {
        if (_fileManagerBus is not { } bus || await bus.HeldByAsync() is not { } program || program.StartsWith("explorer3000", StringComparison.Ordinal)) return null;
        return await Task.Run(() => OpenWith.AllApps.FirstOrDefault(a => DesktopApps.WindowKeys(a).Contains(program))?.Name) ?? program;
    }

    static string FileManagerHolderText(string program) =>
        L.T($"„Pokaż w folderze” z przeglądarki i innych programów otwiera teraz {program}, bo był uruchomiony wcześniej. Zamknij wszystkie jego okna, a wróci do Explorer3000.");

    /// <summary>W ustawieniach pod „Ustaw jako domyślny menedżer plików”: kto teraz odbiera „Pokaż w folderze”, gdy nie my.</summary>
    void AddFileManagerHolder(DialogWindow w)
    {
        var note = Look.Text("", 12);
        note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        note.Margin = new Avalonia.Thickness(28, 0, 0, 0);
        note.IsVisible = false;
        w.Body.Children.Add(note);
        _ = ShowAsync();

        async Task ShowAsync()
        {
            if (await FileManagerHolderAsync() is not { } holder) return;
            note.Text = FileManagerHolderText(holder);
            note.IsVisible = true;
        }
    }

    /// <summary>Zamykamy się, żeby ruszyć od nowa: nazwę ma dostać nowy proces, a nie program z kolejki.</summary>
    bool _handOverFileManagerBus;

    void StopFileManagerBus()
    {
        _fileManagerBusWanted = false;
        if (_handOverFileManagerBus) _fileManagerBus?.HandOver(HandOverLimit);
        _fileManagerBus?.Dispose();
        _fileManagerBus = null;
    }
}
