using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Edytuj” na Linuksie: edytor przypisany do rozszerzenia (ustawienia), potem wybrany edytor domyślny, potem
/// domyślny program systemu dla <c>text/plain</c> (<c>xdg-mime</c>). Edytor terminalowy (vim, nano) w oknie terminala.
/// </summary>
public static class Editors
{
    static List<DesktopApp>? _editors;
    static DateTime _loaded;

    /// <summary>Zainstalowane edytory tekstu (lista odświeżana co 30 s - instalacja programu nie wymaga restartu).</summary>
    public static List<DesktopApp> Installed
    {
        get
        {
            if (_editors == null || DateTime.UtcNow - _loaded > TimeSpan.FromSeconds(30))
            {
                _editors = DesktopApps.TextEditors(DesktopApps.All());
                _loaded = DateTime.UtcNow;
            }
            return _editors;
        }
    }

    public static DesktopApp? ById(string? id) => id == null ? null : Installed.FirstOrDefault(a => a.Id == id);

    /// <summary>Domyślny program systemu dla zwykłego tekstu (może nie być na liście edytorów - wtedy null).</summary>
    public static DesktopApp? SystemDefault => ById(Desktop.Capture("xdg-mime", "query", "default", "text/plain")?.Trim());

    /// <summary>Edytor, którym „Edytuj” otworzy ten plik.</summary>
    public static DesktopApp? For(string file)
    {
        var cfg = App.Config;
        if (cfg.Editors.TryGetValue(DesktopApps.EditorKey(Path.GetFileName(file)), out var id) && ById(id) is { } assigned) return assigned;
        return ById(cfg.DefaultEditor) ?? SystemDefault ?? Installed.FirstOrDefault();
    }

    /// <summary>Otwiera plik w edytorze (<paramref name="app"/> albo przypisanym). Błąd pokazuje sam.</summary>
    public static async Task EditAsync(string file, DesktopApp? app = null)
    {
        app ??= For(file);
        var dir = Path.GetDirectoryName(file);
        if (app == null)
        {
            if (!Desktop.Open(file)) App.Ops.Warn(L.T("Nie znaleziono edytora tekstu (np. kate, gedit, mousepad)."));
            return;
        }
        var argv = DesktopApps.BuildArgv(app.Exec, file);
        if (app.Terminal)
        {
            if (Desktop.RunInTerminal(argv, dir ?? "/", app.Name, pause: false) is { } error) App.Ops.Warn(error);
            return;
        }
        var result = await Launcher.StartAsync(argv[0], argv.Skip(1).ToList(), dir);
        if (result.Error != null) App.Ops.Warn(L.T($"Nie udało się otworzyć edytora {app.Name}:\n{result.Error}"));
        else WindowRaise.AfterLaunch(app, [file]);
    }
}
