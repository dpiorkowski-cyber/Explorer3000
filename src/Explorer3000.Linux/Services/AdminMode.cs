using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Otwórz jako administrator” (jak w Nemo): osobne okno Explorer3000 uruchomione przez pkexec jako root.
/// pkexec czyści zmienne środowiska, więc ekran (DISPLAY, XAUTHORITY, Wayland) i folder konfiguracji użytkownika
/// idą jako argumenty, a proces roota ustawia je sobie na starcie. Okno roota ma własną konfigurację
/// (kopia ustawień użytkownika przy każdym starcie), nie pracuje w tle, nie przejmuje D-Bus ani pojedynczej instancji.
/// </summary>
public static class AdminMode
{
    public const string Flag = "--administrator";
    const string DisplayArg = "--ekran=";
    const string XAuthArg = "--xauthority=";
    const string WaylandArg = "--wayland=";
    const string RuntimeArg = "--runtime-dir=";
    const string UserConfigArg = "--konfiguracja-uzytkownika=";

    /// <summary>Ten proces to okno administratora (flaga i naprawdę root).</summary>
    public static bool Active { get; private set; }

    /// <summary>Czy można zaproponować „Otwórz jako administrator” (jest pkexec, a my nie jesteśmy już rootem).</summary>
    public static bool Available => !Active && !IsRoot && Desktop.Which("pkexec") != null && Environment.ProcessPath != null;

    /// <summary>
    /// Pytanie przed uruchomieniem w oknie administratora czegoś z ustawień użytkownika (własna akcja, skrypt z ulubionych,
    /// polecenia „przed / po” zadania): tu działa jako root, a było pisane dla zwykłego konta. W zwykłym oknie bez pytania.
    /// </summary>
    public static async Task<bool> ConfirmRun(Window? owner, string name, IEnumerable<string> commands)
    {
        if (!Active) return true;
        if (owner == null) return false;
        var lines = commands.ToList();
        var text = string.Join("\n", lines.Take(MaxCommands).Select(c => "• " + c));
        if (lines.Count > MaxCommands) text += "\n" + L.T($"...i {lines.Count - MaxCommands} więcej");
        return await Dialogs.Confirm(owner, L.T("Uruchomić jako administrator?"),
            L.T($"„{PathUtil.Printable(name)}” zadziała jako root:\n\n{text}\n\nMoże zmienić każdy plik w systemie, a nowe pliki będą należeć do roota."),
            L.T("Uruchom jako root"), L.T("Anuluj"));
    }

    const int MaxCommands = 8;

    /// <summary>
    /// Zadania synchronizacji zmienia się w zwykłym oknie: tutejsze ustawienia to kopia, która przepada przy następnym
    /// starcie, a harmonogram powstałby dla roota. Zwraca true (i mówi o tym), gdy to okno administratora.
    /// </summary>
    public static bool RefusesJobChanges(Window? owner)
    {
        if (!Active) return false;
        if (owner != null)
            _ = Dialogs.Info(owner, L.T("Synchronizacja"), L.T("Zadania zmień w zwykłym oknie Explorer3000.\n\nOkno administratora ma tylko kopię Twoich ustawień, więc zmiana zniknęłaby po jego zamknięciu."));
        return true;
    }

    static bool IsRoot
    {
        get
        {
            try { return geteuid() == 0; }
            catch { return false; }
        }
    }

    /// <summary>
    /// Uruchamia okno administratora w folderze. pkexec pokazuje systemowe okno hasła; anulowanie kończy
    /// pkexec bez śladu. Zwraca null albo powód, dla którego nie dało się nawet spróbować.
    /// </summary>
    public static string? Launch(string folder)
    {
        var exe = Environment.ProcessPath;
        if (Desktop.Which("pkexec") is not { } pkexec || exe == null)
            return L.T($"Brak programu pkexec (pakiet {SystemPackages.Pkexec.Name(SystemPackages.Current)}), więc nie da się otworzyć okna administratora.");
        var args = new List<string> { exe, Flag };
        void Pass(string name, string prefix)
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } v) args.Add(prefix + v);
        }
        Pass("DISPLAY", DisplayArg);
        // Bez XAUTHORITY X11 szuka ~/.Xauthority - u roota to inny plik niż u użytkownika.
        var xauth = Environment.GetEnvironmentVariable("XAUTHORITY");
        if (string.IsNullOrEmpty(xauth))
        {
            var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Xauthority");
            if (File.Exists(home)) xauth = home;
        }
        if (!string.IsNullOrEmpty(xauth)) args.Add(XAuthArg + xauth);
        Pass("WAYLAND_DISPLAY", WaylandArg);
        Pass("XDG_RUNTIME_DIR", RuntimeArg);
        args.Add(UserConfigArg + ConfigService.Dir);
        args.Add(folder);
        return Desktop.Run(pkexec, args) ? null : L.T("Nie udało się uruchomić pkexec.");
    }

    /// <summary>
    /// „Zrób to jako administrator”: proces roota dla jednej operacji (<see cref="AdminTransfer"/>), bez okna i bez ekranu.
    /// Hasło pyta system, za każdym razem. Null: pkexec się nie uruchomił.
    /// </summary>
    public static Process? StartTransfer()
    {
        if (Desktop.Which("pkexec") is not { } pkexec || Environment.ProcessPath is not { } exe) return null;
        var psi = new ProcessStartInfo(pkexec) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { exe, Flag, UserConfigArg + ConfigService.Dir, AdminTransfer.Flag }) psi.ArgumentList.Add(arg);
        try { return Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>
    /// Na samym początku Main (przed konfiguracją i językiem): rozpoznaje okno administratora, ustawia ekran
    /// i osobny folder konfiguracji z kopią ustawień użytkownika. Zwraca argumenty bez flag trybu.
    /// </summary>
    public static string[] Prepare(string[] args)
    {
        if (!args.Any(a => a == Flag) || !IsRoot) return args;
        Active = true;
        string? userConfig = null;
        var rest = new List<string>();
        foreach (var a in args)
        {
            if (a == Flag) continue;
            if (a.StartsWith(DisplayArg)) SetEnv("DISPLAY", a[DisplayArg.Length..]);
            else if (a.StartsWith(XAuthArg)) SetEnv("XAUTHORITY", a[XAuthArg.Length..]);
            else if (a.StartsWith(WaylandArg)) SetEnv("WAYLAND_DISPLAY", a[WaylandArg.Length..]);
            else if (a.StartsWith(RuntimeArg)) SetEnv("XDG_RUNTIME_DIR", a[RuntimeArg.Length..]);
            else if (a.StartsWith(UserConfigArg)) userConfig = a[UserConfigArg.Length..];
            else rest.Add(a);
        }

        // Własny folder konfiguracji roota: zapis nie zostawia plików roota w katalogu użytkownika.
        var home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h ? h : "/root";
        var dir = Path.Combine(home, ".config", "Explorer3000-administrator");
        try
        {
            Directory.CreateDirectory(dir);
            var src = userConfig != null ? Path.Combine(userConfig, "config.json") : null;
            if (src != null && File.Exists(src)) File.Copy(src, Path.Combine(dir, "config.json"), overwrite: true);
        }
        catch { }
        SetEnv(ConfigService.OverrideVariable, dir);
        if (userConfig != null) ThemeStore.TakeColorsFrom(userConfig);
        return rest.ToArray();
    }

    /// <summary>Zmienna dla .NET i dla bibliotek natywnych (X11 czyta środowisko procesu, nie kopię .NET).</summary>
    static void SetEnv(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        try { setenv(name, value, 1); } catch { }
    }

    [DllImport("libc")] static extern uint geteuid();
    [DllImport("libc", SetLastError = true)] static extern int setenv(string name, string value, int overwrite);
}
