using Avalonia;
using Avalonia.Controls;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Brakuje programu restic”: przycisk instalacji (systemowe okno hasła) i gotowe polecenie do terminala. Gdy niczego
/// nie brakuje, nie zajmuje miejsca.
/// </summary>
public sealed class MissingProgramsPanel : StackPanel
{
    readonly string? _button;
    readonly Notice _notice = new(3);
    bool _busy;

    /// <summary>Wszystko już jest (po udanej instalacji).</summary>
    public event Action? Installed;

    /// <param name="button">Napis przycisku; domyślnie „Zainstaluj …”.</param>
    public MissingProgramsPanel(string? button = null)
    {
        _button = button;
        Margin = new Thickness(0, 4, 0, 6);
        Children.Add(_notice);
        IsVisible = false;
    }

    /// <summary>Których z tych programów nie ma w systemie.</summary>
    public static List<string> Missing(IEnumerable<string> programs) =>
        programs.Where(p => ExternalTool.Exe(p) is var exe && (Path.IsPathRooted(exe) ? !File.Exists(exe) : Desktop.Which(exe) == null)).ToList();

    public void Show(IEnumerable<string> programs)
    {
        if (_busy) return;
        var missing = Missing(programs);
        IsVisible = missing.Count > 0; // układ: okno, które pokazuje ten panel, trzyma dla niego miejsce
        if (missing.Count == 0) return;

        var names = string.Join(", ", missing);
        var text = missing.Count == 1 ? L.F("Do tej kopii potrzebny jest program {0}, a nie ma go w systemie.", names)
            : L.F("Do tej kopii potrzebne są programy, których nie ma w systemie: {0}.", names);
        var packages = missing.Select(SystemPackages.ForProgram).OfType<SystemPackage>()
            .SelectMany(p => p.Name(SystemPackages.Current).Split(' ')).Distinct().ToList();
        var actions = new List<(string, Action)>();
        if (packages.Count > 0)
        {
            var hint = SystemPackages.Hint(SystemPackages.Current, string.Join(' ', packages));
            text += " " + L.F("Zainstaluj go: {0}", hint);
            if (LinuxUpdates.CanInstallPackages) actions.Add((_button ?? L.F("Zainstaluj {0}", names), () => _ = InstallAsync()));
            if (SystemPackages.Current != PackageFamily.Unknown) actions.Add((L.T("Kopiuj polecenie"), () => _ = Pieces.CopyAsync(TopLevel.GetTopLevel(this), hint)));
        }
        else text += " " + L.T("Zainstaluj go menedżerem programów swojego systemu i otwórz to okno jeszcze raz.");
        _notice.Warn(text, actions.ToArray());

        async Task InstallAsync()
        {
            if (_busy) return;
            _busy = true;
            _notice.Info(L.F("Instaluję {0}…", names));
            string? error;
            try { error = await LinuxUpdates.InstallPackagesAsync(packages); }
            catch (Exception ex) { error = ex.Message; }
            _busy = false;
            if (error == null && Missing(programs) is { Count: > 0 } still) error = L.F("Pakiet się zainstalował, ale programu {0} nadal nie widać.", string.Join(", ", still));
            if (error != null)
            {
                _notice.Error(error, actions.ToArray());
                return;
            }
            App.Ops.Status(L.F("Zainstalowano: {0}", names));
            Show(programs);
            Installed?.Invoke();
        }
    }
}

/// <summary>Folder na kopię, którego jeszcze nie ma.</summary>
public static class BackupFolder
{
    /// <summary>
    /// Pyta, czy utworzyć folder, w którym ma powstać repozytorium, i zakłada go na koncie użytkownika. False: nie ma
    /// zgody albo się nie udało. Dysk niepodłączony: bez pytania, bo folder powstałby na dysku systemowym - powie
    /// o tym sam przebieg.
    /// </summary>
    public static async Task<bool> OfferAsync(Window owner, SyncJob job)
    {
        if (ResticBackup.MissingFolder(job) is not { } folder || ResticBackup.DiskMissing(folder) != null) return true;
        if (!await Dialogs.Confirm(owner, L.T("Folder na kopię"),
                L.F("Folder {0} nie istnieje. Czy utworzyć ten folder?", folder) + "\n\n" + L.T("Jeśli kopia ma być na innym dysku, najpierw go podłącz."),
                L.T("Utwórz folder"), L.T("Anuluj")))
            return false;
        try
        {
            Directory.CreateDirectory(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(owner, L.T("Folder na kopię"), L.F("Nie udało się utworzyć folderu {0}: {1}", folder, SystemMessages.Explain(ex.Message)) + "\n\n" + L.T("Wybierz inny folder w oknie zadania."));
            return false;
        }
    }
}
