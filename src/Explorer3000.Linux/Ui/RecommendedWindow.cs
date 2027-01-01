using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Polecane programy na Linuksie: opis, wykrywanie i instalacja - z repozytorium dystrybucji przez <c>pkexec</c>
/// (apt, pacman, dnf, zypper), a gdy pakietu tam nie ma albo system nie pozwala instalować, z Flathuba. Odpowiednik
/// okna z winget w wersji Windows.
/// </summary>
public sealed class RecommendedWindow : DialogWindow
{
    /// <param name="Package">Nazwy pakietu w repozytoriach dystrybucji (null - tylko Flatpak).</param>
    /// <param name="Binaries">Programy, po których poznajemy, że jest zainstalowany.</param>
    /// <param name="OldApt">Starsza nazwa pakietu apt, gdy nowej nie ma w repozytorium.</param>
    sealed record Recommended(string Name, string Description, SystemPackage? Package, string? Flatpak, string[] Binaries, string Url, string? OldApt = null);

    static readonly Recommended[] Programs =
    {
        new("plocate", L.T("Błyskawiczne szukanie plików na całym komputerze. Explorer3000 używa go w zakresie „Cały komputer”."),
            SystemPackages.Plocate, null, new[] { "plocate", "locate" }, "https://plocate.sesse.net"),
        new("7-Zip", L.T("Archiwa we wszystkich popularnych formatach (7z, zip, rar, tar...) z wiersza poleceń i własnych akcji."),
            SystemPackages.SevenZip, null, new[] { "7z", "7zz" }, "https://www.7-zip.org", "p7zip-full"),
        new("attr (getfattr)", L.T("Dodatkowe informacje, które programy zapisują przy plikach (np. skąd je pobrano). Pokazuje je widok analityka."),
            SystemPackages.Attr, null, new[] { "getfattr" }, "https://savannah.nongnu.org/projects/attr"),
        new("ExifTool", L.T("Metadane zdjęć, dokumentów i PDF-ów: aparat, autor, program, położenie GPS."),
            // Arch: /usr/bin/vendor_perl trafia do PATH dopiero po ponownym zalogowaniu.
            SystemPackages.ExifTool, null, new[] { "exiftool", "/usr/bin/vendor_perl/exiftool" }, "https://exiftool.org"),
        new("GHex", L.T("Edytor heksadecymalny: podgląd i edycja surowych bajtów plików."),
            SystemPackages.GHex, "org.gnome.GHex", new[] { "ghex" }, "https://flathub.org/apps/org.gnome.GHex"),
        new("Meld", L.T("Porównywanie i scalanie plików oraz całych folderów."),
            SystemPackages.Meld, "org.gnome.meld", new[] { "meld" }, "https://meldmerge.org"),
        new("VS Code", L.T("Edytor kodu od Microsoftu (z Flathuba)."),
            null, "com.visualstudio.code", new[] { "code" }, "https://code.visualstudio.com"),
        new("Obsidian", L.T("Notatki w Markdown (z Flathuba)."),
            null, "md.obsidian.Obsidian", new[] { "obsidian" }, "https://obsidian.md"),
    };

    /// <summary>flatpak (NixOS ma go poza /usr/bin) albo null.</summary>
    static string? FlatpakPath => new[] { "/usr/bin/flatpak", "/run/current-system/sw/bin/flatpak" }.FirstOrDefault(File.Exists);

    /// <summary>Stan jednego programu: czy jest, i czym go zainstalować (pakiet z repozytorium albo Flatpak).</summary>
    sealed record State(bool Installed, string? Package, string? FlatpakId);

    readonly List<Row> _rows = new();
    bool _busy;

    public RecommendedWindow() : base(L.T("Polecane programy"), 760)
    {
        Body.Children.Add(new TextBlock
        {
            Text = Intro(),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Look.Muted,
            FontSize = 13,
        });
        // Wiersze stoją od razu, przy każdym w stałym miejscu dopiero później wiadomo, co z nim.
        var list = new StackPanel { Spacing = 8 };
        foreach (var p in Programs)
        {
            var row = new Row(p);
            _rows.Add(row);
            list.Children.Add(row.View);
        }
        Body.Children.Add(list);
        Status.Clear();
        AddButton(L.T("Zamknij"), () => Close(), primary: true);
        Opened += async (_, _) => await RefreshAsync();
    }

    /// <summary>Wiersz programu: opis po lewej, po prawej jeden z trzech stanów w miejscu o stałej szerokości.</summary>
    sealed class Row
    {
        public readonly TextBlock Checking = Look.Text(L.T("Sprawdzam…"), 12, muted: true);
        public readonly TextBlock Installed = new() { Text = L.T("✓ zainstalowany"), Foreground = Look.AccentText, FontWeight = FontWeight.SemiBold };
        public readonly TextBlock Hint = Steady.Lines(Look.Text("", 12, muted: true), 2);
        public readonly Button Install;
        public readonly Variants State;
        public readonly Border View;

        public Row(Recommended p)
        {
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Look.Text(p.Name, 14, bold: true));
            text.Children.Add(new TextBlock { Text = p.Description, TextWrapping = TextWrapping.Wrap, Foreground = Look.Muted, FontSize = 13 });
            Install = Steady.Captions(new Button { Content = L.T("Zainstaluj") }, L.T("Zainstaluj"), L.T("Instaluję…"), L.T("Zainstaluj flatpak"));
            foreach (var c in new Control[] { Checking, Installed, Hint }) c.VerticalAlignment = VerticalAlignment.Center;
            Install.HorizontalAlignment = HorizontalAlignment.Right;
            State = new Variants(Checking, Installed, Install, Hint) { Width = 170, Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var site = new Button { Content = L.T("Strona www ↗") };
            ToolTip.SetTip(site, p.Url);
            site.Click += (_, _) => Desktop.OpenUrl(p.Url);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            Grid.SetColumn(State, 1);
            Grid.SetColumn(site, 2);
            grid.Children.Add(text);
            grid.Children.Add(State);
            grid.Children.Add(site);
            View = new Border { Child = grid, Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Look.Stroke };
        }
    }

    static string Intro()
    {
        var tool = SystemPackages.Current switch
        {
            PackageFamily.Apt => "apt",
            PackageFamily.Pacman => "pacman",
            PackageFamily.Dnf => "dnf",
            PackageFamily.Zypper => "zypper",
            _ => null,
        };
        return tool != null && LinuxUpdates.CanInstallPackages
            ? L.T($"Programy, które dobrze współpracują z Explorer3000. Instalacja idzie z repozytorium Twojej dystrybucji ({tool}, poprosi o hasło), a programy, których tam nie ma, z Flathuba.")
            : L.T("Programy, które dobrze współpracują z Explorer3000. W tym systemie program nie instaluje pakietów sam: zainstaluj je narzędziem systemu (nazwa pakietu jest przy programie) albo z Flathuba.");
    }

    async Task RefreshAsync()
    {
        var states = await Task.Run(() => Programs.Select(Inspect).ToArray());
        for (int i = 0; i < Programs.Length; i++) Show(_rows[i], Programs[i], states[i]);
    }

    static State Inspect(Recommended p)
    {
        bool installed = p.Binaries.Any(b => Desktop.Which(b) != null) || (p.Flatpak != null && FlatpakInstalled(p.Flatpak));
        string? package = LinuxUpdates.CanInstallPackages ? Candidates(p).FirstOrDefault(Available) : null;
        string? flatpak = package == null && p.Flatpak != null && FlatpakPath != null ? p.Flatpak : null;
        return new State(installed, package, flatpak);
    }

    static IEnumerable<string> Candidates(Recommended p) =>
        p.Package == null ? []
        : SystemPackages.Current == PackageFamily.Apt && p.OldApt != null ? [p.Package.Apt, p.OldApt]
        : [p.Package.Name(SystemPackages.Current)];

    EventHandler<Avalonia.Interactivity.RoutedEventArgs>?[] _clicks = new EventHandler<Avalonia.Interactivity.RoutedEventArgs>?[Programs.Length];

    void Show(Row row, Recommended p, State st)
    {
        if (st.Installed)
        {
            row.State.Show(row.Installed);
            return;
        }
        if (st.Package != null || st.FlatpakId != null)
        {
            Wire(row, L.T("Zainstaluj"), st.Package != null ? SystemPackages.Hint(SystemPackages.Current, st.Package) : $"flatpak install flathub {st.FlatpakId}",
                () => _ = Install(p, st, row));
            return;
        }
        // Tylko z Flathuba, a w systemie nie ma programu flatpak: można go doinstalować stąd.
        if (p.Package == null && LinuxUpdates.CanInstallPackages)
        {
            Wire(row, L.T("Zainstaluj flatpak"), L.T("Ten program jest tylko na Flathubie. Do pobierania stamtąd potrzebny jest program flatpak.") + "\n" + SystemPackages.Hint(SystemPackages.Flatpak),
                () => _ = InstallFlatpakAsync(row));
            return;
        }
        row.Hint.Text = p.Package != null ? L.T($"pakiet: {p.Package.Name(SystemPackages.Current)}") : L.T("tylko z Flathuba: zainstaluj flatpak");
        ToolTip.SetTip(row.Hint, p.Package != null ? SystemPackages.Hint(p.Package) : SystemPackages.Hint(SystemPackages.Flatpak));
        row.State.Show(row.Hint);
    }

    void Wire(Row row, string caption, string tip, Action run)
    {
        int i = _rows.IndexOf(row);
        if (_clicks[i] != null) row.Install.Click -= _clicks[i];
        _clicks[i] = (_, _) => run();
        row.Install.Click += _clicks[i];
        row.Install.Content = caption;
        ToolTip.SetTip(row.Install, tip);
        row.State.Show(row.Install);
        Pieces.Enable(row.Install, !_busy, L.T("Poczekaj, aż skończy się poprzednia instalacja."));
    }

    Task Install(Recommended p, State st, Row row) => RunInstallAsync(p.Name, row,
        () => st.Package != null ? LinuxUpdates.InstallPackagesAsync([st.Package]) : FlatpakInstallAsync(st.FlatpakId!),
        () => _ = Install(p, st, row));

    Task InstallFlatpakAsync(Row row) => RunInstallAsync("flatpak", row,
        () => LinuxUpdates.InstallPackagesAsync(SystemPackages.Flatpak.Name(SystemPackages.Current).Split(' ')),
        () => _ = InstallFlatpakAsync(row));

    async Task RunInstallAsync(string name, Row row, Func<Task<string?>> install, Action retry)
    {
        if (_busy) return; // menedżer pakietów i flatpak nie lubią równoległych instalacji
        _busy = true;
        foreach (var other in _rows) Pieces.Enable(other.Install, false, L.T("Poczekaj, aż skończy się poprzednia instalacja."));
        row.Install.Content = L.T("Instaluję…");
        Status.Info(L.F("Instaluję {0}…", name));
        string? error;
        try { error = await install(); }
        catch (Exception ex) { error = ex.Message; }
        _busy = false;
        SevenZip.Refresh(); // archiwa od razu widzą nowo zainstalowanego 7-Zipa
        foreach (var other in _rows) Pieces.Enable(other.Install, true, "");
        if (error != null) Failed(name, error, retry);
        else
        {
            Status.Ok(L.T($"Zainstalowano: {name}"));
            App.Ops.Status(L.T($"Zainstalowano: {name}"));
        }
        await RefreshAsync();
    }

    void Failed(string name, string error, Action retry)
    {
        var text = L.T($"Nie udało się zainstalować {name}: {SystemMessages.Explain(error)}");
        ErrorLog.WriteShown(text);
        Status.Error(text, (L.T("Spróbuj ponownie"), retry));
    }

    // ---------------------------------------------------------- repozytorium / flatpak

    /// <summary>Czy pakiet jest w repozytoriach tej dystrybucji (<see cref="SystemPackages.AvailabilityQuery"/>).</summary>
    static bool Available(string package)
    {
        var family = SystemPackages.Current;
        if (SystemPackages.AvailabilityQuery(family, package) is not { } query) return false;
        var result = Query(query.Program, query.Args);
        return result != null && SystemPackages.IsAvailable(family, package, result.ExitCode, result.Output);
    }

    static bool FlatpakInstalled(string id) => FlatpakPath is { } flatpak && Query(flatpak, ["info", id]) is { ExitCode: 0 };

    static CapturedProcess? Query(string program, string[] args) =>
        !File.Exists(program) ? null
        : ProcessCapture.Run(program, args, TimeSpan.FromSeconds(15), new Dictionary<string, string> { ["LC_ALL"] = "C" }); // „Candidate:” bez tłumaczenia

    /// <summary>Instalacja systemowa z Flathuba (uprawnienia nadaje polkit, flatpak sam o nie prosi).</summary>
    static async Task<string?> FlatpakInstallAsync(string id)
    {
        var psi = new ProcessStartInfo(FlatpakPath ?? "flatpak") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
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
        return (line != null ? L.T($"flatpak zgłosił błąd (kod {proc.ExitCode}): {line}") : L.T($"flatpak zgłosił błąd i nie podał przyczyny (kod {proc.ExitCode}).")) +
               (err.Contains("flathub", StringComparison.OrdinalIgnoreCase) && err.Contains("No remote", StringComparison.OrdinalIgnoreCase)
                   ? "\n\n" + L.T("Dodaj Flathub: flatpak remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo")
                   : "");
    }
}
