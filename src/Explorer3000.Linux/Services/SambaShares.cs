using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Services;

/// <summary>Brak w konfiguracji Samby, który program umie naprawić (<see cref="SambaShares.FixAsync"/>).</summary>
public sealed class SambaSetupException(string message) : ShareException(message);

/// <summary>
/// Udział SMB na Linuksie przez Sambę: <c>net usershare</c> - bez roota, jak „Udostępnianie” w Nemo. Wymaga serwera
/// Samby i członkostwa w grupie udziałów; brak = naprawa z oknem hasła (<see cref="SambaSetup"/>) albo gotowe komendy.
/// Opis udziału „Explorer3000 &lt;id&gt;” odróżnia nasze udziały od cudzych.
/// </summary>
public sealed class SambaShares : ISystemShares
{
    public string? Validate(SharedFolder share) => null;

    public string LoginHelp(SharedFolder share) => share.Login == ShareLogin.Guest
        ? L.T("Gość bez hasła - tylko odczyt. Uwaga: Windows 10 i 11 blokują dostęp gościa do udziałów - do połączeń z Windows wybierz „Konto tego komputera”.")
        : L.T($"Logowanie kontem Samby tego komputera: użytkownik {SmbNames.LoginName(App.Config.SambaLogin)} i hasło Samby (osobne od hasła systemu - ustawia je „Skonfiguruj logowanie…”).");

    /// <summary>Jest serwer Samby (pakiet samba), a nie tylko polecenie net z samba-common-bin.</summary>
    static bool ServerInstalled => SambaSetup.SmbdPaths.Any(File.Exists);

    static string? _group;

    /// <summary>Grupa udziałów: właściciel katalogu udziałów (openSUSE bywa „users”, Fedora „usershares”), inaczej sambashare.</summary>
    public static string Group => _group ?? (ExistingGroup() is { } g ? _group = g : SambaSetup.DefaultGroup);

    /// <summary>Grupa istniejącego katalogu udziałów (null - katalogu nie ma).</summary>
    static string? ExistingGroup()
    {
        if (!Directory.Exists(SambaSetup.UsershareDir)) return null;
        var (code, owner, _) = Run("stat", "-c", "%G", SambaSetup.UsershareDir);
        return code == 0 && SambaSetup.IsUsershareGroup(owner) ? owner : null;
    }

    internal static (int Code, string Out, string Err) Net(params string[] args)
    {
        // Konto dopisane do grupy udziałów w tej sesji (np. naprawą z programu) - bez ponownego logowania:
        // sg (na Archu newgrp) uruchamia polecenie z tą grupą, bo konto jest jej członkiem w /etc/group.
        if (InGroupFile() && !InSessionGroup() &&
            SambaSetup.AsGroup(Group, "net " + string.Join(' ', args.Select(Quote)), File.Exists) is { } sg)
            return Run(sg.Program, sg.Args);
        return Run("net", args);
    }

    internal static (int Code, string Out, string Err) Run(string program, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(); } catch { }
                return (-1, "", L.T("Samba nie odpowiedziała w ciągu 15 s."));
            }
            var err = errTask.Result.Trim();
            // sg bez programu net zwraca 127 z „net: not found”
            if (program != "net" && p.ExitCode == 127 && err.Contains("not found", StringComparison.OrdinalIgnoreCase)) return (-2, "", "");
            return (p.ExitCode, outTask.Result.Trim(), err);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-2, "", "");
        }
    }

    /// <summary>Argument dla powłoki w apostrofach (nazwa, ścieżka i opis udziału mogą mieć spacje i znaki specjalne).</summary>
    internal static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>Konto dopisane do grupy, ale ta sesja jej nie ma, a system nie ma sg ani newgrp - trzeba się zalogować od nowa.</summary>
    public static bool NeedsRelogin => InGroupFile() && !InSessionGroup() && SambaSetup.AsGroup(Group, "true", File.Exists) == null;

    /// <summary>Konto jest w grupie udziałów według /etc/group (może jeszcze nie w tej sesji).</summary>
    static bool InGroupFile()
    {
        try
        {
            var line = File.ReadLines("/etc/group").FirstOrDefault(l => l.StartsWith(Group + ":", StringComparison.Ordinal));
            return line != null && line.Split(':').Last().Split(',').Contains(Environment.UserName);
        }
        catch { return false; }
    }

    /// <summary>Grupa udziałów jest w uprawnieniach tego procesu (sesja po zalogowaniu albo po newgrp).</summary>
    static bool InSessionGroup()
    {
        var (code, output, _) = Run("id", "-nG");
        return code == 0 && output.Split(' ').Contains(Group);
    }

    static ShareException Explain(int code, string output)
    {
        if (code == -2)
            return new SambaSetupException(L.T("Brak Samby (polecenie net) - pakiet samba nie jest zainstalowany."));
        var lower = output.ToLowerInvariant();
        // Sam samba-common-bin (net) bez serwera albo smbd zatrzymany: net nie zamieni „Everyone” na SID
        // i zgłasza odmowę połączenia.
        // i18n: bez tłumaczenia
        if (!ServerInstalled || lower.Contains("smbd is not running") || lower.Contains("to a sid"))
            return new SambaSetupException(ServerInstalled
                ? L.T($"Serwer Samby (smbd) nie działa.\n\n{output}")
                : L.T($"Brak serwera Samby (smbd) - jest tylko polecenie net, pakiet samba nie jest zainstalowany.\n\n{output}"));
        // i18n: bez tłumaczenia
        if (lower.Contains("usershare allow guests"))
            return new SambaSetupException(L.T($"Samba nie pozwala na udziały dla gości (usershare allow guests).\n\n{output}"));
        // i18n: bez tłumaczenia (nazwa grupy z openSUSE „users” pasowałaby do każdego błędu o „usershare”)
        if (lower.Contains("permission denied") || lower.Contains("not allowed") || lower.Contains("do not have permission") || lower.Contains(SambaSetup.DefaultGroup))
            return NeedsRelogin
                ? new ShareException(L.T($"Twoje konto jest już w grupie {Group}, ale ta zmiana działa dopiero w nowej sesji. Wyloguj się i zaloguj ponownie (albo uruchom komputer od nowa), potem uruchom udostępnienie."))
                : new SambaSetupException(L.T($"Twoje konto nie może tworzyć udziałów Samby - nie jest w grupie {Group}.\n\n{output}"));
        if (lower.Contains("cannot open usershare directory") || lower.Contains("enable user sharing"))
            return new SambaSetupException(L.T($"Samba nie ma katalogu udziałów użytkowników ({SambaSetup.UsershareDir}) - udostępnianie przez użytkowników nie jest jeszcze włączone w tym systemie.\n\n{output}"));
        if (lower.Contains("currently disabled") || lower.Contains("max shares"))
            return new SambaSetupException(L.T($"Samba ma wyłączone udziały użytkowników (usershare max shares = 0).\n\n{output}"));
        return new ShareException(output.Length > 0 ? output : L.T($"Samba zgłosiła błąd i nie podała przyczyny (kod {code}). Spróbuj jeszcze raz."));
    }

    /// <summary>SELinux włączony (Fedora, openSUSE).</summary>
    public static bool SelinuxEnabled => File.Exists("/sys/fs/selinux/enforce");

    /// <summary>
    /// Komendy, które włączają udziały użytkowników (to samo robi <see cref="FixAsync"/> z oknem hasła), dla tej
    /// dystrybucji: <see cref="SambaSetup.FixCommands"/>.
    /// </summary>
    public static string FixCommands(bool guest) =>
        SambaSetup.FixCommands(SystemPackages.Current, Environment.UserName, ExistingGroup(), guest, SelinuxEnabled);

    /// <summary>SELinux w trybie wymuszającym nie wpuści serwera Samby do folderu: komendy, które to zmieniają, albo null.</summary>
    public static string? SelinuxHint(string folder)
    {
        try
        {
            if (!SelinuxEnabled || File.ReadAllText("/sys/fs/selinux/enforce").Trim() != "1") return null;
            var getsebool = new[] { "/usr/sbin/getsebool", "/usr/bin/getsebool" }.FirstOrDefault(File.Exists);
            if (getsebool == null) return null;
            bool? Boolean(string name)
            {
                var (code, output, _) = Run(getsebool, name); // „nazwa --> on”
                return code != 0 ? null : output.EndsWith(" on", StringComparison.Ordinal) ? true : output.EndsWith(" off", StringComparison.Ordinal) ? false : null;
            }
            var (stat, label, _) = Run("stat", "-c", "%C", folder);
            var mount = FileSystems.MountOf(Path.GetFullPath(folder), FileSystems.Mounts());
            return SambaSetup.SelinuxCommands(folder, KnownPaths.Profile, mount?.FsType ?? "", stat == 0 ? label : "", Boolean);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Włącza udziały użytkowników jako root (pkexec - systemowe okno hasła). Null = gotowe, inaczej komunikat.
    /// Po naprawie udział zwykle działa od razu (<see cref="Net"/> użyje sg); system bez sg i newgrp wymaga ponownego
    /// logowania. <paramref name="guest"/>: udział dla gości.
    /// </summary>
    public static Task<string?> FixAsync(bool guest) =>
        RunRootAsync(user => SambaSetup.FixCommand(user, SystemPackages.Current, guest), null);

    /// <summary>
    /// Kreator logowania: jedno okno hasła administratora - Samba gotowa na udziały (jak <see cref="FixAsync"/>) i konto
    /// Samby bieżącego użytkownika z podanym hasłem. Hasło przez stdin, nigdy w argumentach. Null = gotowe.
    /// </summary>
    public static Task<string?> SetupLoginAsync(string password, string login, bool disconnect)
    {
        if (password.Length == 0 || password.Any(c => c is '\n' or '\r' or '\0')) return Task.FromResult<string?>(L.T("Hasło nie może być puste ani zawierać znaku nowej linii."));
        if (login != Environment.UserName && SmbNames.LoginNameError(login) is { } bad) return Task.FromResult<string?>(bad);
        return RunRootAsync(user => SambaSetup.SetupCommand(user, SystemPackages.Current, login, disconnect), password + "\n", login);
    }

    static string CannotInstall =>
        L.F("Brak Samby, a w tym systemie program jej nie zainstaluje. Zainstaluj ją sam: {0}", SystemPackages.Hint(SystemPackages.Samba));

    static async Task<string?> RunRootAsync(Func<string, string[]> command, string? input, string login = "")
    {
        var user = Environment.UserName;
        if (user.Length == 0 || user.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return L.T($"Nietypowa nazwa konta ({user}) - użyj komend z instrukcji.");
        // Bez menedżera pakietów (NixOS, rpm-ostree) Samby nie doinstalujemy - od razu nazwa pakietu, bez pytania o hasło.
        if (!SystemPackages.CanInstall(SystemPackages.Current) && (!ServerInstalled || Desktop.Which("net") == null))
            return CannotInstall;
        if (!File.Exists("/usr/bin/pkexec")) return L.T("Brak programu pkexec - użyj komend z instrukcji w terminalu.");
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/pkexec") { UseShellExecute = false, RedirectStandardInput = input != null, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in command(user)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return L.T("Nie udało się uruchomić pkexec.");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (input != null)
            {
                try
                {
                    await p.StandardInput.WriteAsync(input).ConfigureAwait(false);
                    p.StandardInput.Close();
                }
                catch (IOException) { } // pkexec zakończony przed odczytem (anulowane okno hasła)
            }
            await p.WaitForExitAsync().ConfigureAwait(false);
            await outTask.ConfigureAwait(false);
            var err = (await errTask.ConfigureAwait(false)).Trim();
            _group = null; // katalog udziałów mógł dopiero powstać
            var line = err.Split('\n').LastOrDefault();
            return p.ExitCode switch
            {
                0 => null,
                126 => L.T("Anulowano podawanie hasła."),
                127 => L.T("Brak uprawnień administratora."),
                SambaSetup.LoginTakenExit when login.Length > 0 => L.T($"Nazwa logowania {login} to nazwa innego konta na tym komputerze - wybierz inną."),
                SambaSetup.InstallFailedExit when SystemPackages.Current == PackageFamily.Pacman && SystemPackages.PacmanOutOfDate(err) =>
                    SystemPackages.PacmanOutOfDateMessage + "\n\n" + line,
                SambaSetup.InstallFailedExit => L.T($"Instalacja Samby nie powiodła się: {line}"),
                SambaSetup.NoPackageManagerExit => CannotInstall,
                _ => L.T($"Naprawa nie powiodła się (kod {p.ExitCode}): {line}"),
            };
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
    /// <summary>Nazwa udziału (spacje dozwolone - sprawdzone z net usershare).</summary>
    static string ShareName(SharedFolder s) => s.Name.Trim();

    public void Start(SharedFolder share)
    {
        var name = ShareName(share);
        var (code, info, _) = Net("usershare", "info", name);
        if (code == -2) throw Explain(code, "");
        if (code == 0 && share.ReplaceSystemShare != name && !info.Contains(SmbNames.Comment(share), StringComparison.Ordinal) && info.Contains("comment="))
        {
            var comment = info.Split('\n').FirstOrDefault(l => l.StartsWith("comment=", StringComparison.Ordinal))?[8..];
            if (!SmbNames.IsOurs(comment))
                throw new ShareException(L.T($"Udział o nazwie „{name}” już jest w systemie (nie z Explorer3000) - zmień nazwę udostępnienia."));
        }
        var acl = "Everyone:" + (share.ReadOnly ? "R" : "F");
        var guest = share.Login == ShareLogin.Guest ? "guest_ok=y" : "guest_ok=n";
        var r = Net("usershare", "add", name, share.Path, SmbNames.Comment(share), acl, guest);
        if (r.Code != 0) throw Explain(r.Code, (r.Err + "\n" + r.Out).Trim());
        if (!IsActive(share)) throw new ShareException(L.T("Udział SMB nie powstał (Samba nie zgłosiła błędu)."));
        // Przejęty udział pod inną nazwą: stary usunięty dopiero teraz, gdy nowy działa.
        if (share.ReplaceSystemShare is { } old && old != name) Net("usershare", "delete", old);
    }

    public void Stop(SharedFolder share)
    {
        if (!IsActive(share)) return;
        var r = Net("usershare", "delete", ShareName(share));
        if (r.Code != 0) throw Explain(r.Code, (r.Err + "\n" + r.Out).Trim());
    }

    public bool IsActive(SharedFolder share)
    {
        var (code, info, _) = Net("usershare", "info", ShareName(share));
        return code == 0 && info.Contains(SmbNames.Comment(share), StringComparison.Ordinal);
    }

    public IReadOnlyList<string> Addresses(SharedFolder share, IReadOnlyList<LanAddress> lan)
    {
        var name = ShareName(share);
        var escaped = Uri.EscapeDataString(name);
        var list = new List<string> { $"smb://{Environment.MachineName.ToLowerInvariant()}.local/{escaped}" };
        list.AddRange(lan.Select(a => $"smb://{a.Address}/{escaped}"));
        list.AddRange(lan.Select(a => $@"\\{a.Address}\{name}"));
        return list;
    }
}
