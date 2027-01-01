using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okno „Witaj w Explorer3000” przy pierwszym starcie i z ⚙ („Kreator pierwszego uruchomienia…”).</summary>
public sealed partial class MainWindow
{
    /// <summary>Pierwsze pokazanie okna: najpierw okno powitalne (nowa instalacja), potem sprawdzenie aktualizacji z już wybranym ustawieniem.</summary>
    async Task FirstOpenAsync()
    {
        if (AdminMode.Active) return; // okno administratora: bez kreatora i bez aktualizacji jako root
        _ = Task.Run(() =>
        {
            try { Hotkey.Kde.Repair(); }
            catch (Exception ex) { ErrorLog.Write(ex, "Super+E"); }
        });
        if (!Cfg.FirstRunDone)
        {
            Cfg.LastRunVersion = Updates.CurrentLabel; // nowa instalacja: bez „Co nowego” (okno powitalne ustawi FirstRunDone)
            await Task.Delay(300); // okno główne niech się najpierw narysuje pod oknem powitalnym
            try { await ShowFirstRunAsync(firstRun: true); }
            catch (Exception ex) { App.Ops.Warn(L.T($"Okno powitalne:\n{ex.Message}")); }
        }
        CheckForUpdatesOnStartup();
        WatchForReplacedProgram();
        ShowWhatsNewOnStartup();
    }

    /// <summary>
    /// Pokazuje okno i stosuje wybór. Przy pierwszym starcie „Pomiń” (albo zamknięcie okna) zostawia domyślne
    /// ustawienia programu i niczego nie zmienia w systemie. Zmieniane jest tylko to, co różni się od stanu bieżącego,
    /// tymi samymi metodami co menu (te same komunikaty błędów; portal pyta o pkexec i restart usługi jak w swoim oknie).
    /// </summary>
    async Task ShowFirstRunAsync(bool firstRun)
    {
        var w = new FirstRunWindow(firstRun);
        bool apply = await w.ShowDialog<bool>(this);
        if (firstRun)
        {
            Cfg.FirstRunDone = true;
            ScheduleSave();
        }
        if (!apply) return;

        if (w.ThemeMode != Cfg.ThemeMode)
        {
            Cfg.ThemeMode = w.ThemeMode;
            App.ApplyTheme(w.ThemeMode);
        }
        Cfg.CheckUpdatesOnStartup = w.CheckUpdates;
        Cfg.TransferAutoClose = w.TransferAutoClose;
        if (w.RunInBackground != Cfg.RunInBackground) SetRunInBackground(w.RunInBackground);
        if (w.DefaultFileManagerOn != w.DefaultFileManagerWasOn) SetDefaultFileManager(w.DefaultFileManagerOn);
        if (w.HotkeyOn is bool hotkey && hotkey != w.HotkeyWasOn && TrySetHotkey(hotkey))
            SetStatus(hotkey ? L.T("Super+E otwiera teraz Explorer3000") : L.T("Super+E wróciło do poprzedniej akcji"));
        if (w.FolderBarOn is bool bar && bar != Cfg.FolderBarEnabled)
        {
            Cfg.FolderBarEnabled = bar;
            ApplyFolderBar(save: true);
        }
        ScheduleSave();
        // Na końcu: może pytać o hasło (pkexec) i o restart usługi portalu.
        if (w.PortalOn is bool portal && portal != w.PortalWasEnabled)
            await FileDialogsWindow.SetPortalAsync(this, this, portal);
        // Zmiana języka uruchamia program ponownie (przy pierwszym starcie bez pytania - właśnie go wybrano).
        if (w.Language != Cfg.Language) await SetLanguageAsync(w.Language, ask: !firstRun);
    }
}
