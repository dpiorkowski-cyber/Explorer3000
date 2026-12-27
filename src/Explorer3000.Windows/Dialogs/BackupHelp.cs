using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Dialogs;

/// <summary>Folder na kopię, którego jeszcze nie ma.</summary>
static class BackupFolder
{
    /// <summary>Pyta, czy utworzyć folder, w którym ma powstać repozytorium. False: nie ma zgody albo się nie udało.</summary>
    public static bool Offer(Window owner, SyncJob job)
    {
        // Brak całego dysku: folderu nie da się założyć, o dysku powie sam przebieg.
        if (ResticBackup.MissingFolder(job) is not { } folder || !Directory.Exists(Path.GetPathRoot(folder))) return true;
        var title = L.T("Folder na kopię");
        if (MessageBox.Show(owner, L.F("Folder {0} nie istnieje. Czy utworzyć ten folder?", folder) + "\n\n" + L.T("Jeśli kopia ma być na innym dysku, najpierw go podłącz."),
                title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return false;
        try
        {
            Directory.CreateDirectory(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, L.F("Nie udało się utworzyć folderu {0}: {1}", folder, ex.Message), title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>„Brak programu restic” z gotowym poleceniem i przyciskiem, który je kopiuje; null, gdy restic jest.</summary>
    public static FrameworkElement? MissingRestic(Func<string, FrameworkElement> label)
    {
        if (AppDetect.OnPath("restic.exe") || SystemPackages.InstallHint("restic") is not { } command) return null;
        var copy = new Button { Content = L.T("Kopiuj polecenie"), Margin = new Thickness(0, 6, 0, 0) };
        copy.Click += (_, _) => ShareUi.CopyText(command, L.T("Skopiowano polecenie. Wklej je w terminalu."));
        return new StackPanel { Margin = new Thickness(0, 6, 0, 0), Children = { label(SystemPackages.Missing("restic")), copy } };
    }
}
