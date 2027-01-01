using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Polecane programy: opis, wykrywanie i instalacja przez winget z oficjalnego repozytorium.</summary>
public sealed class RecommendedDialog : DialogBase
{
    sealed record Recommended(string Name, string Description, string WingetId, string Url, Func<bool> Detect);

    static readonly Recommended[] Programs =
    {
        new("Everything", L.T("Błyskawiczne wyszukiwanie plików na całym komputerze. Explorer3000 korzysta z niego w wyszukiwaniu."),
            "voidtools.Everything", "https://www.voidtools.com", () => AppDetect.InstalledByDisplayName("Everything")),
        new("7-Zip", L.T("Archiwa we wszystkich popularnych formatach (zip, 7z, rar, tar...). Dodaje się do menu kontekstowego."),
            "7zip.7zip", "https://www.7-zip.org", () => AppDetect.InstalledByDisplayName("7-Zip")),
        new("Notepad++", L.T("Lekki edytor do wszystkiego. Explorer3000 dodaje do menu „Otwórz w Notepad++”."),
            "Notepad++.Notepad++", "https://notepad-plus-plus.org", () => AppDetect.NotepadPlusPlus != null),
        new("Sysinternals Suite", L.T("sigcheck, strings, Process Explorer, Autoruns i reszta narzędzi Microsoftu."),
            "Microsoft.Sysinternals.Suite", "https://learn.microsoft.com/sysinternals/",
            () => AppDetect.OnPath("sigcheck.exe") || AppDetect.OnPath("sigcheck64.exe")),
        new("HxD", L.T("Edytor heksadecymalny: podgląd i edycja surowych bajtów plików i dysków."),
            "MHNexus.HxD", "https://mh-nexus.de/en/hxd/", () => AppDetect.InstalledByDisplayName("HxD")),
        new("PowerToys", L.T("Narzędzia Microsoftu: FancyZones, PowerRename, podgląd plików i inne."),
            "Microsoft.PowerToys", "https://learn.microsoft.com/windows/powertoys/", () => AppDetect.InstalledByDisplayName("PowerToys")),
        new("Obsidian", L.T("Notatki w Markdown. Explorer3000 otwiera w nim pliki .md z Twoich vaultów."),
            "Obsidian.Obsidian", "https://obsidian.md", () => AppDetect.InstalledByDisplayName("Obsidian")),
        new("VS Code", L.T("Edytor kodu od Microsoftu."),
            "Microsoft.VisualStudioCode", "https://code.visualstudio.com", () => AppDetect.InstalledByDisplayName("Microsoft Visual Studio Code")),
    };

    static string WingetPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");

    /// <summary>Czy w systemie jest winget (bez niego nie ma czym instalować).</summary>
    static bool HasWinget => File.Exists(WingetPath);

    readonly List<Row> _rows = new();
    bool _busy;

    public RecommendedDialog() : base(L.T("Polecane programy"), 760)
    {
        StatusLines = 2;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var intro = Label(L.T("Programy, które dobrze współpracują z Explorer3000. Instalacja idzie przez winget z oficjalnego repozytorium Microsoftu, w oknie konsoli widać postęp, a niektóre programy poproszą o uprawnienia administratora."), secondary: true, size: 13);
        intro.Margin = new Thickness(0, 0, 0, 12);
        // Wiersze stoją od razu, przy każdym w stałym miejscu dopiero później wiadomo, co z nim.
        var list = new StackPanel();
        foreach (var p in Programs)
        {
            var row = new Row(p);
            row.Install.Click += async (_, _) => await InstallAsync(p, row);
            _rows.Add(row);
            list.Children.Add(row.View);
        }
        Status.Clear();
        var close = Primary(L.T("Zamknij"), Close);
        close.IsCancel = true;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(intro);
        body.Children.Add(new ScrollViewer { Content = list, Height = Math.Min(540, SystemParameters.WorkArea.Height - 280), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(Buttons(close));
        SetBody(body);

        Loaded += async (_, _) => await RefreshAsync();
    }

    /// <summary>Wiersz programu: opis po lewej, po prawej jeden z trzech stanów w miejscu o stałej szerokości.</summary>
    sealed class Row
    {
        public readonly TextBlock Checking = Label(L.T("Sprawdzam…"), secondary: true, size: 12);
        public readonly TextBlock Installed = new() { Text = L.T("✓ zainstalowany"), FontWeight = FontWeights.SemiBold };
        public readonly TextBlock Hint = Steady.Lines(Label("", secondary: true, size: 12), 3);
        public readonly Button Install;
        public readonly Variants State;
        public readonly Border View;

        public Row(Recommended p)
        {
            var name = Label(p.Name);
            name.FontWeight = FontWeights.SemiBold;
            var text = new StackPanel { Children = { name, Label(p.Description, secondary: true, size: 13) } };
            Installed.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentTextBrush");
            Install = Steady.Captions(new Button { Content = L.T("Zainstaluj"), HorizontalAlignment = HorizontalAlignment.Right }, L.T("Zainstaluj"), L.T("Instaluję…"));
            foreach (var c in new FrameworkElement[] { Checking, Installed, Hint }) c.VerticalAlignment = VerticalAlignment.Center;
            State = new Variants(Checking, Installed, Install, Hint) { Width = 170, Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var site = new Button { Content = L.T("Strona www ↗"), ToolTip = p.Url, VerticalAlignment = VerticalAlignment.Center };
            site.Click += (_, _) => MenuActions.OpenUrl(p.Url);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(State, 1);
            Grid.SetColumn(site, 2);
            grid.Children.Add(text);
            grid.Children.Add(State);
            grid.Children.Add(site);
            View = new Border { Child = grid, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            View.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        }
    }

    async Task RefreshAsync()
    {
        var installed = await Task.Run(() => Programs.Select(p =>
        {
            try { return p.Detect(); }
            catch { return false; }
        }).ToArray());
        for (int i = 0; i < Programs.Length; i++) Show(_rows[i], Programs[i], installed[i], HasWinget);
    }

    void Show(Row row, Recommended p, bool installed, bool hasWinget)
    {
        if (installed)
        {
            row.State.Show(row.Installed);
            return;
        }
        if (hasWinget)
        {
            row.Install.Content = L.T("Zainstaluj");
            row.Install.ToolTip = $"winget install --id {p.WingetId}";
            row.State.Show(row.Install);
            Pieces.Enable(row.Install, !_busy, L.T("Poczekaj, aż skończy się poprzednia instalacja."));
            return;
        }
        row.Hint.Text = L.T("W systemie nie ma winget: pobierz program z jego strony."); // układ: trzy linie o stałej wysokości
        row.State.Show(row.Hint);
    }

    Task InstallAsync(Recommended p, Row row) => RunInstallAsync(p.Name, row, () => WingetAsync(p.WingetId), () => _ = InstallAsync(p, row));

    async Task RunInstallAsync(string name, Row row, Func<Task<string?>> install, Action retry)
    {
        if (_busy) return; // winget nie lubi równoległych instalacji
        _busy = true;
        foreach (var other in _rows) Pieces.Enable(other.Install, false, L.T("Poczekaj, aż skończy się poprzednia instalacja."));
        row.Install.Content = L.T("Instaluję…");
        Status.Info(L.F("Instaluję {0}…", name));
        string? error;
        try { error = await install(); }
        catch (Exception ex) { error = ex.Message; }
        _busy = false;
        foreach (var other in _rows) Pieces.Enable(other.Install, true, "");
        if (error != null) Failed(name, error, retry);
        else
        {
            Status.Ok(L.T($"Zainstalowano: {name}"));
            App.Ops.Status(L.T($"Zainstalowano: {name}"));
        }
        AppDetect.Reset();
        await RefreshAsync();
    }

    void Failed(string name, string error, Action retry)
    {
        var text = L.T($"Nie udało się zainstalować {name}: {SystemMessages.Explain(error)}");
        ErrorLog.WriteShown(text);
        Status.Error(text, (L.T("Spróbuj ponownie"), retry));
    }

    /// <summary>Instalacja w oknie konsoli winget; null = udało się.</summary>
    static async Task<string?> WingetAsync(string id)
    {
        using var proc = Process.Start(new ProcessStartInfo(WingetPath, $"install --id {id} -e --source winget --accept-source-agreements --accept-package-agreements")
        {
            UseShellExecute = true,
        });
        if (proc == null) return L.T("Nie udało się uruchomić winget.");
        await proc.WaitForExitAsync();
        return proc.ExitCode == 0 ? null : L.T($"Instalacja się nie udała albo została przerwana (winget, kod {proc.ExitCode}). Spróbuj jeszcze raz.");
    }
}
