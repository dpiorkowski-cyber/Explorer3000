using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Polecane programy na Linuksie: opis, wykrywanie i instalacja - z repozytorium dystrybucji przez
/// <c>pkexec apt</c>, a gdy pakietu tam nie ma, z Flathuba. Odpowiednik okna z winget w wersji Windows.
/// </summary>
public sealed class RecommendedWindow : DialogWindow
{
    /// <param name="Apt">Nazwy pakietu apt od najnowszej (pierwsza dostępna w repozytorium wygrywa).</param>
    /// <param name="Binaries">Programy, po których poznajemy, że jest zainstalowany.</param>
    sealed record Recommended(string Name, string Description, string[] Apt, string? Flatpak, string[] Binaries, string Url);

    static readonly Recommended[] Programs =
    {
        new("plocate", L.T("Błyskawiczne szukanie plików na całym komputerze. Explorer3000 używa go w zakresie „Cały komputer”."),
            new[] { "plocate" }, null, new[] { "plocate", "locate" }, "https://plocate.sesse.net"),
        new("7-Zip", L.T("Archiwa we wszystkich popularnych formatach (7z, zip, rar, tar...) z wiersza poleceń i własnych akcji."),
            new[] { "7zip", "p7zip-full" }, null, new[] { "7z", "7zz" }, "https://www.7-zip.org"),
        new("attr (getfattr)", L.T("Odczyt i zapis rozszerzonych atrybutów plików (xattr), które pokazuje widok analityka."),
            new[] { "attr" }, null, new[] { "getfattr" }, "https://savannah.nongnu.org/projects/attr"),
        new("ExifTool", L.T("Metadane zdjęć, dokumentów i PDF-ów: aparat, autor, program, położenie GPS."),
            new[] { "libimage-exiftool-perl" }, null, new[] { "exiftool" }, "https://exiftool.org"),
        new("GHex", L.T("Edytor heksadecymalny: podgląd i edycja surowych bajtów plików."),
            new[] { "ghex" }, "org.gnome.GHex", new[] { "ghex" }, "https://flathub.org/apps/org.gnome.GHex"),
        new("Meld", L.T("Porównywanie i scalanie plików oraz całych folderów."),
            new[] { "meld" }, "org.gnome.meld", new[] { "meld" }, "https://meldmerge.org"),
        new("VS Code", L.T("Edytor kodu od Microsoftu (z Flathuba)."),
            Array.Empty<string>(), "com.visualstudio.code", new[] { "code" }, "https://code.visualstudio.com"),
        new("Obsidian", L.T("Notatki w Markdown (z Flathuba)."),
            Array.Empty<string>(), "md.obsidian.Obsidian", new[] { "obsidian" }, "https://obsidian.md"),
    };

    const string FlatpakPath = "/usr/bin/flatpak";

    /// <summary>Stan jednego programu: czy jest, i czym go zainstalować (pakiet apt albo Flatpak).</summary>
    sealed record State(bool Installed, string? AptPackage, string? FlatpakId);

    readonly StackPanel _list = new() { Spacing = 8 };
    bool _busy;

    public RecommendedWindow() : base(L.T("Polecane programy"), 760)
    {
        Body.Children.Add(new TextBlock
        {
            Text = L.T("Programy, które dobrze współpracują z Explorer3000. Instalacja idzie z repozytorium Twojej dystrybucji (apt, poprosi o hasło), a programy, których tam nie ma, z Flathuba."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Look.Muted,
            FontSize = 13,
        });
        Body.Children.Add(_list);
        AddButton(L.T("Zamknij"), () => Close(), primary: true);
        Opened += async (_, _) => await RefreshAsync();
    }

    async Task RefreshAsync()
    {
        _list.Children.Clear();
        _list.Children.Add(Look.Text(L.T("Sprawdzam, co jest zainstalowane…"), 13, muted: true));
        var states = await Task.Run(() => Programs.Select(Inspect).ToArray());
        _list.Children.Clear();
        for (int i = 0; i < Programs.Length; i++)
            _list.Children.Add(MakeRow(Programs[i], states[i]));
    }

    static State Inspect(Recommended p)
    {
        bool installed = p.Binaries.Any(b => Desktop.Which(b) != null) || (p.Flatpak != null && FlatpakInstalled(p.Flatpak));
        string? apt = LinuxUpdates.CanUseApt ? p.Apt.FirstOrDefault(AptAvailable) : null;
        string? flatpak = apt == null && p.Flatpak != null && File.Exists(FlatpakPath) ? p.Flatpak : null;
        return new State(installed, apt, flatpak);
    }

    Control MakeRow(Recommended p, State st)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(Look.Text(p.Name, 14, bold: true));
        text.Children.Add(new TextBlock { Text = p.Description, TextWrapping = TextWrapping.Wrap, Foreground = Look.Muted, FontSize = 13 });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        if (st.Installed)
        {
            actions.Children.Add(new TextBlock { Text = L.T("✓ zainstalowany"), Foreground = Look.Accent, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        }
        else if (st.AptPackage != null || st.FlatpakId != null)
        {
            var install = new Button { Content = L.T("Zainstaluj") };
            ToolTip.SetTip(install, st.AptPackage != null ? $"sudo apt install {st.AptPackage}" : $"flatpak install flathub {st.FlatpakId}");
            install.Click += async (_, _) => await Install(p, st, install);
            actions.Children.Add(install);
        }
        else
        {
            var hint = Look.Text(p.Apt.Length > 0 ? L.T($"pakiet: {p.Apt[0]}") : L.T("brak apt i flatpak"), 12, muted: true);
            hint.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(hint);
        }
        var site = new Button { Content = L.T("Strona www ↗") };
        ToolTip.SetTip(site, p.Url);
        site.Click += (_, _) => Desktop.OpenUrl(p.Url);
        actions.Children.Add(site);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(actions, 1);
        grid.Children.Add(text);
        grid.Children.Add(actions);
        return new Border
        {
            Child = grid,
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Stroke,
        };
    }

    async Task Install(Recommended p, State st, Button button)
    {
        if (_busy) return; // apt i flatpak nie lubią równoległych instalacji
        _busy = true;
        button.IsEnabled = false;
        button.Content = L.T("Instaluję…");
        string? error;
        try
        {
            error = st.AptPackage != null
                ? await LinuxUpdates.AptInstallAsync(new[] { st.AptPackage })
                : await FlatpakInstallAsync(st.FlatpakId!);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        _busy = false;
        if (error != null) await Dialogs.Info(this, L.T("Polecane programy"), L.T($"Nie udało się zainstalować {p.Name}:\n{error}"));
        else App.Ops.Status(L.T($"Zainstalowano: {p.Name}"));
        await RefreshAsync();
    }

    // ---------------------------------------------------------- apt / flatpak

    /// <summary>Czy pakiet ma wersję do zainstalowania w skonfigurowanych repozytoriach (apt-cache policy: Candidate).</summary>
    static bool AptAvailable(string package)
    {
        var output = RunCapture("/usr/bin/apt-cache", "policy", package);
        return output != null && output.Split('\n').Any(l =>
            l.TrimStart().StartsWith("Candidate:", StringComparison.Ordinal) && !l.Contains("(none)"));
    }

    static bool FlatpakInstalled(string id) =>
        File.Exists(FlatpakPath) && RunCapture(FlatpakPath, "info", id) != null;

    /// <summary>Instalacja systemowa z Flathuba (uprawnienia nadaje polkit, flatpak sam o nie prosi).</summary>
    static async Task<string?> FlatpakInstallAsync(string id)
    {
        var psi = new ProcessStartInfo(FlatpakPath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "install", "-y", "--noninteractive", "flathub", id }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi);
        if (proc == null) return L.T("Nie udało się uruchomić flatpak.");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        await stdout;
        var err = (await stderr).Trim();
        if (proc.ExitCode == 0) return null;
        var line = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return (line != null ? L.T($"flatpak zakończył się kodem {proc.ExitCode}: {line}") : L.T($"flatpak zakończył się kodem {proc.ExitCode}.")) +
               (err.Contains("flathub", StringComparison.OrdinalIgnoreCase) && err.Contains("No remote", StringComparison.OrdinalIgnoreCase)
                   ? "\n\n" + L.T("Dodaj Flathub: flatpak remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo")
                   : "");
    }

    /// <summary>Wyjście programu przy kodzie 0, inaczej null (także gdy programu nie ma).</summary>
    static string? RunCapture(string program, params string[] args)
    {
        try
        {
            if (!File.Exists(program)) return null;
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.Environment["LC_ALL"] = "C"; // „Candidate:” bez tłumaczenia
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            var errors = proc.StandardError.ReadToEndAsync(); // równolegle, żeby pełny bufor nie zablokował procesu
            var output = proc.StandardOutput.ReadToEnd();
            errors.Wait(5000);
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
                return null;
            }
            return proc.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }
}
