using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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

    readonly StackPanel _list = new();

    public RecommendedDialog() : base(L.T("Polecane programy"), 760)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = 820;

        var intro = Label(L.T("Programy, które dobrze współpracują z Explorer3000. Instalacja idzie przez winget z oficjalnego repozytorium Microsoftu, w oknie konsoli widać postęp, a niektóre programy poproszą o uprawnienia administratora."), secondary: true, size: 13);
        intro.Margin = new Thickness(0, 0, 0, 12);

        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        close.Click += (_, _) => Close();

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(intro);
        body.Children.Add(new ScrollViewer { Content = _list, MaxHeight = 620, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(close);
        SetBody(body);

        Loaded += async (_, _) => await RefreshAsync();
    }

    async Task RefreshAsync()
    {
        _list.Children.Clear();
        _list.Children.Add(Label(L.T("Sprawdzam, co jest zainstalowane…"), secondary: true));
        var installed = await Task.Run(() => Programs.Select(p =>
        {
            try { return p.Detect(); }
            catch { return false; }
        }).ToArray());

        _list.Children.Clear();
        bool hasWinget = File.Exists(WingetPath);
        for (int i = 0; i < Programs.Length; i++)
            _list.Children.Add(MakeRow(Programs[i], installed[i], hasWinget));
    }

    UIElement MakeRow(Recommended p, bool installed, bool hasWinget)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel();
        var name = Label(p.Name);
        name.FontWeight = FontWeights.SemiBold;
        text.Children.Add(name);
        text.Children.Add(Label(p.Description, secondary: true, size: 13));
        grid.Children.Add(text);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        var site = new Button { Content = L.T("Strona"), Margin = new Thickness(6, 0, 0, 0) };
        site.Click += (_, _) => MenuActions.OpenUrl(p.Url);

        if (installed)
        {
            var ok = new TextBlock { Text = L.T("✓ zainstalowany"), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            ok.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentBrush");
            actions.Children.Add(ok);
        }
        else if (hasWinget)
        {
            var install = new Button { Content = L.T("Zainstaluj") };
            install.Click += async (_, _) =>
            {
                install.IsEnabled = false;
                install.Content = L.T("Instaluję…");
                try
                {
                    var proc = Process.Start(new ProcessStartInfo(WingetPath,
                        $"install --id {p.WingetId} -e --source winget --accept-source-agreements --accept-package-agreements")
                    {
                        UseShellExecute = true,
                    });
                    if (proc != null) await proc.WaitForExitAsync();
                }
                catch (Exception ex)
                {
                    App.Ops.Warn(L.T($"Nie udało się uruchomić winget:\n{ex.Message}"));
                }
                AppDetect.Reset();
                await RefreshAsync();
            };
            actions.Children.Add(install);
        }
        actions.Children.Add(site);

        var border = new Border { Child = grid, Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return border;
    }
}
