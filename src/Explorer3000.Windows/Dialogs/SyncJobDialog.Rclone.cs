using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Remote rclone jako cel (D32): przycisk ☁ przy folderze pary (wpisuje <c>rclone:remote:</c>), „Dane wrażliwe”
/// i limity rclone w sekcji „Usuwanie i porównanie”.
/// </summary>
public sealed partial class SyncJobDialog
{
    readonly CheckBox _sensitive = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBox _tpsLimit = new() { Width = 60 };
    readonly TextBox _checkers = new() { Width = 60 };

    /// <summary>☁: menu zdalnych lokalizacji rclone; wybór wpisuje <c>rclone:nazwa:</c> (ścieżkę dopisuje się po dwukropku).</summary>
    Button RcloneButton(TextBox target)
    {
        var b = new Button { Content = "☁", Margin = new Thickness(4, 0, 0, 0), MinWidth = 32, ToolTip = L.T("Folder w chmurze przez program rclone (wpisuje rclone:nazwa:ścieżka), bez montowania dysku") };
        b.Click += (_, _) => _ = ShowRemotesAsync(b, target);
        return b;
    }

    async Task ShowRemotesAsync(Button anchor, TextBox target)
    {
        void Again() => _ = ShowRemotesAsync(anchor, target);
        List<RcloneRemote> remotes;
        try { remotes = await Task.Run(() => RcloneCli.Remotes()); }
        catch (Exception ex)
        {
            RcloneProblem(ex.Message, Again);
            return;
        }
        if (remotes.Count == 0)
        {
            RcloneProblem(null, Again);
            return;
        }
        Status.Clear();
        var cm = new ContextMenu { PlacementTarget = anchor };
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
        cm.IsOpen = true;
    }

    /// <summary>Nie ma z czego wybrać: brak programu, brak skonfigurowanej chmury albo rclone zgłosił błąd.</summary>
    void RcloneProblem(string? error, Action retry)
    {
        var again = (L.T("Spróbuj ponownie"), retry);
        (string, Action) Copy(string command) => (L.T("Kopiuj polecenie"), () => ShareUi.CopyText(command, L.T("Skopiowano polecenie. Wklej je w terminalu.")));
        if (ExternalTool.Exe("rclone") is var exe && (Path.IsPathRooted(exe) ? !File.Exists(exe) : !AppDetect.OnPath("rclone.exe")))
        {
            var hint = SystemPackages.InstallHint("rclone") ?? "https://rclone.org/downloads/";
            Status.Warn(L.F("Foldery w chmurze obsługuje program rclone, a nie ma go w systemie. Zainstaluj go: {0}", hint), Copy(hint), again);
        }
        else if (error == null)
            Status.Warn(L.T("W rclone nie ma jeszcze żadnej chmury. Dodaj ją w terminalu poleceniem „rclone config” i spróbuj ponownie."), Copy("rclone config"), again);
        else Status.Error(L.F("Nie udało się odczytać listy chmur z rclone: {0}", SystemMessages.Explain(error)), again);
    }

    void AddRcloneOptions(StackPanel options, SyncJob src)
    {
        var head = Label(L.T("Chmura (rclone)"), size: 13);
        head.FontWeight = FontWeights.SemiBold;
        head.Margin = new Thickness(0, 12, 0, 0);
        options.Children.Add(head);
        _sensitive.IsChecked = src.Sensitive;
        _sensitive.Content = L.T("Dane wrażliwe: do chmury tylko przez remote rclone typu crypt"); // układ: raz, przy budowaniu okna
        _sensitive.ToolTip = L.T("Np. klucze, pliki .env. Cel rclone: (albo folder zamontowany przez rclone) innego typu niż crypt wstrzymuje parę - także z harmonogramu.");
        options.Children.Add(_sensitive);
        _tpsLimit.Text = src.RcloneTpsLimit.ToString();
        _checkers.Text = src.RcloneCheckers.ToString();
        UIElement Lbl(string text, double left)
        {
            var t = Label(text, size: 13);
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(left, 0, 8, 0);
            return t;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(Lbl(L.T("Zapytań na sekundę:"), 0));
        row.Children.Add(_tpsLimit);
        row.Children.Add(Lbl(L.T("Równoległe sprawdzanie:"), 16));
        row.Children.Add(_checkers);
        options.Children.Add(row);
        var help = Label(L.T("Dla par z adresem rclone: (--tpslimit i --checkers; 0 = bez limitu). Niskie wartości chronią przed blokadą konta, np. w Proton Drive."), secondary: true, size: 12);
        help.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(help);
    }

    (int Tps, int Checkers, string? Error) ReadRcloneOptions()
    {
        bool okT = int.TryParse(_tpsLimit.Text.Trim(), out var tps) && tps is >= 0 and <= 1000;
        bool okC = int.TryParse(_checkers.Text.Trim(), out var checkers) && checkers is >= 0 and <= 64;
        return okT && okC ? (tps, checkers, null) : (0, 0, L.T("Limity rclone: zapytań na sekundę 0-1000, równoległe sprawdzanie 0-64 (0 = bez limitu)."));
    }

    /// <summary>Zadanie wrażliwe: sprawdzenie celów przy zapisie. Na Windows montowań rclone się nie rozpoznaje - tylko adresy rclone:.</summary>
    static string? SensitiveError(SyncJob job) =>
        job.Pairs.Select(p => SyncSensitive.Problem(job, p, () =>
            {
                try { return RcloneCli.Remotes(); }
                catch { return []; }
            }, () => [])).FirstOrDefault(e => e != null);
}
