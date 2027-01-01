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
/// Remote rclone jako cel (D32): przycisk ☁ przy folderze pary (wpisuje <c>rclone:remote:</c>), „Dane wrażliwe”
/// i limity rclone w sekcji „Usuwanie i porównanie”.
/// </summary>
public sealed partial class SyncJobWindow
{
    readonly CheckBox _sensitive = new();
    readonly TextBox _tpsLimit = new() { Width = 60 };
    readonly TextBox _checkers = new() { Width = 60 };

    /// <summary>☁: menu zdalnych lokalizacji rclone; wybór wpisuje <c>rclone:nazwa:</c> (ścieżkę dopisuje się po dwukropku).</summary>
    Button RcloneButton(TextBox target)
    {
        Button b = null!;
        b = Look.Button("☁", () => _ = ShowRemotesAsync(b, target), L.T("Folder w chmurze przez program rclone (wpisuje rclone:nazwa:ścieżka), bez montowania dysku"));
        return b;
    }

    async Task ShowRemotesAsync(Control anchor, TextBox target)
    {
        List<RcloneRemote> remotes;
        try { remotes = await Task.Run(() => RcloneCli.Remotes()); }
        catch (Exception ex)
        {
            RcloneProblem(ex.Message, () => _ = ShowRemotesAsync(anchor, target));
            return;
        }
        if (remotes.Count == 0)
        {
            RcloneProblem(null, () => _ = ShowRemotesAsync(anchor, target));
            return;
        }
        Status.Clear();
        var cm = new ContextMenu();
        foreach (var r in remotes)
        {
            var item = new MenuItem { Header = $"{(r.Type == "crypt" ? "🔒 " : "")}{r.Name}  ({Rclone.TypeLabel(r.Type)})" };
            item.Click += (_, _) =>
            {
                var keep = RclonePath.TryParse(target.Text, out var old, out var sub) && old == r.Name ? sub : "";
                target.Text = $"{RclonePath.Prefix}{r.Name}:{keep}";
                target.Focus();
                target.CaretIndex = target.Text.Length;
            };
            cm.Items.Add(item);
        }
        cm.Open(anchor);
    }

    /// <summary>Nie ma z czego wybrać: brak programu, brak skonfigurowanej chmury albo rclone zgłosił błąd.</summary>
    void RcloneProblem(string? error, Action retry)
    {
        var again = (L.T("Spróbuj ponownie"), retry);
        if (ExternalTool.Exe("rclone") is var exe && (Path.IsPathRooted(exe) ? !File.Exists(exe) : Desktop.Which(exe) == null))
        {
            var hint = SystemPackages.Hint(SystemPackages.Current, "rclone");
            var actions = new List<(string, Action)>();
            if (LinuxUpdates.CanInstallPackages) actions.Add((L.T("Zainstaluj"), async () =>
            {
                Status.Info(L.F("Instaluję {0}…", "rclone"));
                string? failed;
                try { failed = await LinuxUpdates.InstallPackagesAsync(["rclone"]); }
                catch (Exception ex) { failed = ex.Message; }
                if (failed != null) Status.Error(failed, again);
                else retry();
            }));
            actions.Add((L.T("Kopiuj polecenie"), () => _ = Pieces.CopyAsync(this, hint)));
            actions.Add(again);
            Status.Warn(L.F("Foldery w chmurze obsługuje program rclone, a nie ma go w systemie. Zainstaluj go: {0}", hint), [.. actions]);
        }
        else if (error == null)
            Status.Warn(L.T("W rclone nie ma jeszcze żadnej chmury. Dodaj ją w terminalu poleceniem „rclone config” i spróbuj ponownie."),
                (L.T("Kopiuj polecenie"), () => _ = Pieces.CopyAsync(this, "rclone config")), again);
        else Status.Error(L.F("Nie udało się odczytać listy chmur z rclone: {0}", SystemMessages.Explain(error)), again);
    }

    void AddRcloneOptions(StackPanel options, SyncJob src)
    {
        options.Children.Add(Header(L.T("Chmura (rclone)")));
        _sensitive.IsChecked = src.Sensitive;
        _sensitive.Content = L.T("Dane wrażliwe: do chmury tylko przez remote rclone typu crypt"); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_sensitive, L.T("Np. klucze, pliki .env. Cel rclone: (albo folder zamontowany przez rclone) innego typu niż crypt wstrzymuje parę - także z harmonogramu."));
        options.Children.Add(_sensitive);
        _tpsLimit.Text = src.RcloneTpsLimit.ToString();
        _checkers.Text = src.RcloneCheckers.ToString();
        Control Label(string text)
        {
            var t = Look.Text(text, 13);
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }
        options.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { Label(L.T("Zapytań na sekundę:")), _tpsLimit, Label(L.T("Równoległe sprawdzanie:")), _checkers },
        });
        var help = Look.Text(L.T("Dla par z adresem rclone: (--tpslimit i --checkers; 0 = bez limitu). Niskie wartości chronią przed blokadą konta, np. w Proton Drive."), 12, muted: true);
        help.TextWrapping = TextWrapping.Wrap;
        options.Children.Add(help);
    }

    /// <summary>Limity z pól albo błąd.</summary>
    (int Tps, int Checkers, string? Error) ReadRcloneOptions()
    {
        bool okT = int.TryParse((_tpsLimit.Text ?? "").Trim(), out var tps) && tps is >= 0 and <= 1000;
        bool okC = int.TryParse((_checkers.Text ?? "").Trim(), out var checkers) && checkers is >= 0 and <= 64;
        return okT && okC ? (tps, checkers, null) : (0, 0, L.T("Limity rclone: zapytań na sekundę 0-1000, równoległe sprawdzanie 0-64 (0 = bez limitu)."));
    }

    /// <summary>Zadanie wrażliwe: sprawdzenie celów przy zapisie (to samo, co wstrzymuje przebieg).</summary>
    static string? SensitiveError(SyncJob job) =>
        job.Pairs.Select(p => SyncSensitive.Problem(job, p, () =>
            {
                try { return RcloneCli.Remotes(); }
                catch { return []; }
            }, () => MountTable.Read())).FirstOrDefault(e => e != null);
}
