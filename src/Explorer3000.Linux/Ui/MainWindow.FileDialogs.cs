using Avalonia.Threading;
using Explorer3000.Linux.Services.X11;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okna otwierania i zapisu: ustawienia (portal) i pasek folderów przy oknach innych programów (X11).</summary>
public sealed partial class MainWindow
{
    FolderBarWatcher? _folderWatcher;
    FolderBarWindow? _folderBar;

    void ShowFileDialogSettings() => _ = new FileDialogsWindow(this).ShowDialog(this);

    /// <summary>Włącza albo wyłącza pasek zgodnie z ustawieniem (tylko X11).</summary>
    public void ApplyFolderBar(bool save = false)
    {
        if (App.Config.FolderBarEnabled && _folderWatcher == null)
        {
            try
            {
                if (FolderBarWatcher.Start() is { } watcher)
                {
                    _folderWatcher = watcher;
                    _folderBar = new FolderBarWindow(watcher);
                    watcher.DialogChanged += d => Dispatcher.UIThread.Post(() =>
                    {
                        if (_folderWatcher == watcher) _folderBar?.Update(d);
                    });
                }
            }
            catch (Exception ex)
            {
                ShowProblem(L.T($"Pasek folderów przy oknach innych programów nie działa. {SystemMessages.Explain(ex.Message)}"), (L.T("Ustawienia okien…"), ShowFileDialogSettings));
            }
        }
        else if (!App.Config.FolderBarEnabled && _folderWatcher != null)
        {
            _folderWatcher.Dispose();
            _folderWatcher = null;
            _folderBar?.Close();
            _folderBar = null;
        }
        if (save) ScheduleSave();
    }
}
