using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
    bool _busy;

    /// <summary>Wszystko już jest (po udanej instalacji).</summary>
    public event Action? Installed;

    /// <param name="button">Napis przycisku; domyślnie „Zainstaluj …”.</param>
    public MissingProgramsPanel(string? button = null)
    {
        _button = button;
        Spacing = 6;
        IsVisible = false;
    }

    /// <summary>Których z tych programów nie ma w systemie.</summary>
    public static List<string> Missing(IEnumerable<string> programs) =>
        programs.Where(p => ExternalTool.Exe(p) is var exe && (Path.IsPathRooted(exe) ? !File.Exists(exe) : Desktop.Which(exe) == null)).ToList();

    public void Show(IEnumerable<string> programs)
    {
        if (_busy) return;
        var missing = Missing(programs);
        Children.Clear();
        IsVisible = missing.Count > 0;
        if (missing.Count == 0) return;

        var names = string.Join(", ", missing);
        var text = Look.Text(missing.Count == 1 ? L.F("Do tej kopii potrzebny jest program {0}, a nie ma go w systemie.", names)
            : L.F("Do tej kopii potrzebne są programy, których nie ma w systemie: {0}.", names), 13);
        text.Foreground = Look.Alert;
        text.TextWrapping = TextWrapping.Wrap;
        Children.Add(text);

        var packages = missing.Select(SystemPackages.ForProgram).OfType<SystemPackage>()
            .SelectMany(p => p.Name(SystemPackages.Current).Split(' ')).Distinct().ToList();
        if (packages.Count == 0) return;
        var status = Look.Text("", 12);
        status.Foreground = Look.Error;
        status.TextWrapping = TextWrapping.Wrap;
        status.IsVisible = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (LinuxUpdates.CanInstallPackages)
        {
            var install = new Button { Content = _button ?? L.F("Zainstaluj {0}", names) };
            install.Classes.Add("accent");
            install.Click += async (_, _) =>
            {
                if (_busy) return;
                _busy = true;
                var label = install.Content;
                install.IsEnabled = false;
                install.Content = L.T("Instaluję…");
                status.IsVisible = false;
                string? error;
                try { error = await LinuxUpdates.InstallPackagesAsync(packages); }
                catch (Exception ex) { error = ex.Message; }
                _busy = false;
                install.IsEnabled = true;
                install.Content = label;
                if (error == null && Missing(programs) is { Count: > 0 } still) error = L.F("Pakiet się zainstalował, ale programu {0} nadal nie widać.", string.Join(", ", still));
                if (error != null)
                {
                    status.Text = error;
                    status.IsVisible = true;
                    return;
                }
                App.Ops.Status(L.F("Zainstalowano: {0}", names));
                Show(programs);
                Installed?.Invoke();
            };
            row.Children.Add(install);
        }
        var hint = SystemPackages.Hint(SystemPackages.Current, string.Join(' ', packages));
        row.Children.Add(new SelectableTextBlock { Text = hint, FontFamily = new FontFamily("monospace"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        if (SystemPackages.Current != PackageFamily.Unknown)
            row.Children.Add(Look.Button(L.T("Kopiuj polecenie"), async () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clip, hint);
            }));
        Children.Add(row);
        Children.Add(status);
        Margin = new Thickness(0, 4, 0, 6);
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
                L.T("Utwórz folder"), L.T("Nie")))
            return false;
        try
        {
            Directory.CreateDirectory(folder);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(owner, L.T("Folder na kopię"), L.F("Nie udało się utworzyć folderu {0}: {1}", folder, ex.Message));
            return false;
        }
    }
}
