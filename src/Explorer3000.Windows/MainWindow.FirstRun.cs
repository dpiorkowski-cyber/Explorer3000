using Explorer3000.Dialogs;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Okno „Witaj w Explorer3000” przy pierwszym starcie i z ⚙ („Kreator pierwszego uruchomienia…”).</summary>
public partial class MainWindow
{
    /// <summary>
    /// Pokazuje okno i stosuje wybór. Przy pierwszym starcie „Pomiń” (albo zamknięcie okna) zostawia domyślne
    /// ustawienia programu i niczego nie zmienia w systemie. Zmieniane jest tylko to, co różni się od stanu bieżącego,
    /// tymi samymi metodami co pozycje menu (te same komunikaty błędów).
    /// </summary>
    void ShowFirstRun(bool firstRun)
    {
        var dlg = new FirstRunDialog(firstRun) { Owner = this };
        bool apply = dlg.ShowDialog() == true;
        if (firstRun)
        {
            Cfg.FirstRunDone = true;
            ScheduleSave();
        }
        if (!apply) return;

        if (dlg.ThemeMode != Cfg.ThemeMode)
        {
            Cfg.ThemeMode = dlg.ThemeMode;
            ThemeService.Apply(dlg.ThemeMode);
            RebuildTabs();
        }
        Cfg.CheckUpdatesOnStartup = dlg.CheckUpdates;
        Cfg.TransferAutoClose = dlg.TransferAutoClose;
        if (dlg.FileDialogBar != Cfg.FileDialogBar) SetFileDialogBar(dlg.FileDialogBar);
        // Najpierw praca w tle: komunikat po włączeniu domyślnego eksploratora zależy od niej.
        if (dlg.RunInBackground != Cfg.RunInBackground) SetRunInBackground(dlg.RunInBackground);
        if (dlg.DefaultExplorerOn != DefaultExplorer.IsEnabled) SetDefaultExplorer(dlg.DefaultExplorerOn);
        ScheduleSave();
        // Na końcu: zmiana języka uruchamia program ponownie (przy pierwszym starcie bez pytania - właśnie go wybrano).
        if (dlg.Language != Cfg.Language) SetLanguage(dlg.Language, ask: !firstRun);
    }
}
