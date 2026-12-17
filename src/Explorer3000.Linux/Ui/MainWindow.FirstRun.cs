using Explorer3000.Linux.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okno „Witaj w Explorer3000” przy pierwszym starcie i z ⚙ („Kreator pierwszego uruchomienia…”).</summary>
public sealed partial class MainWindow
{
    /// <summary>Pierwsze pokazanie okna: najpierw okno powitalne (nowa instalacja), potem sprawdzenie aktualizacji z już wybranym ustawieniem.</summary>
    async Task FirstOpenAsync()
    {
        if (AdminMode.Active) return; // okno administratora: bez kreatora i bez aktualizacji jako root
        if (!Cfg.FirstRunDone)
        {
            await Task.Delay(300); // okno główne niech się najpierw narysuje pod oknem powitalnym
            try { await ShowFirstRunAsync(firstRun: true); }
            catch (Exception ex) { App.Ops.Warn(L.T($"Okno powitalne:\n{ex.Message}")); }
        }
        CheckForUpdatesOnStartup();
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
        if (w.DefaultFileManagerOn != DefaultFileManager.IsEnabled) SetDefaultFileManager(w.DefaultFileManagerOn);
        if (w.HotkeyOn is bool hotkey && hotkey != Hotkey.IsEnabled && TrySetHotkey(hotkey))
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
