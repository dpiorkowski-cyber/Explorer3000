using System.Diagnostics;
using System.IO;
using Explorer3000.Models;
using Microsoft.Win32;

namespace Explorer3000.Services;

/// <summary>Sekcja „Hosty”: zapis bazy, terminal SSH (Windows Terminal albo konsola z ssh.exe), sesje PuTTY.</summary>
public static class HostActions
{
    /// <summary>Zmiana i zapis bazy hostów; błąd zapisu pokazuje komunikat. False = nie zapisano.</summary>
    public static bool Save(Action<HostsDatabase>? change = null)
    {
        try
        {
            App.Hosts.Update(change ?? (_ => { }));
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zapisać bazy hostów:\n{ex.Message}"));
            return false;
        }
    }

    /// <summary>Czy sposób ma hasło do zapomnienia (pliki: hasło albo hasło klucza w magazynie; RDP: zawsze można spróbować).</summary>
    public static bool CanForgetPassword(HostEntry h, HostMethod m)
    {
        if (m.Kind == HostMethodKind.Rdp) return true;
        if (m.Kind != HostMethodKind.Files || m.Connection is not { Auth: not RemoteAuth.Anonymous } c) return false;
        try { return Remote.Secrets?.Get(c.CredentialTarget) != null; }
        catch { return false; }
    }

    /// <summary>Zapomina zapamiętane hasło sposobu (pliki: wpis magazynu, RDP: też poświadczenie TERMSRV) i pokazuje to w pasku stanu.</summary>
    public static void ForgetPassword(HostEntry h, HostMethod m)
    {
        if (m.Kind == HostMethodKind.Rdp)
        {
            HostLaunch.ForgetRdpPassword(h, m);
            App.Ops.Status(L.T($"Usunięto hasło RDP dla {h.DisplayName}"));
            return;
        }
        if (m.Connection is not { } c) return;
        Remote.Disconnect(c);
        try { Remote.Secrets?.Delete(c.CredentialTarget); }
        catch { }
        App.Ops.Status(L.T("Usunięto hasło z Menedżera poświadczeń"));
    }

    /// <summary>
    /// „Zapisz połączenie”: okno sposobu połączenia z polami z adresu (<see cref="HostEdit.FromAddress"/>), potem
    /// zapis bez okna hosta - nowy host o tym adresie albo sposób dopisany do istniejącego. Gdy czegoś brakuje
    /// (np. użytkownika przy logowaniu hasłem) - pełne okno hosta. Null = anulowano albo nie zapisano.
    /// </summary>
    public static async Task<HostEntry?> SaveFoundAsync(System.Windows.Window? owner, HostEntry found)
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(owner) || found.Methods.Count == 0) return null;
        var preview = HostEdit.ForSaving(App.Hosts.Database, found.Clone(), out bool existing);
        HostEdit.UserIntoMethod(found, existing ? preview : null);
        var method = new Dialogs.HostMethodDialog(found.Methods[0], preview, isNew: true, HostEdit.SaveTitle(found, preview, existing));
        if (owner != null) method.Owner = owner;
        if (method.ShowDialog() != true) return null;
        found.Methods[0] = method.Result;
        // Nowy host bez użytkownika: wpisany w sposobie staje się użytkownikiem hosta (terminal SSH weźmie go stąd).
        if (!existing && found.User.Length == 0 && method.Result.User is { } u)
        {
            found.User = u;
            method.Result.User = null;
        }
        var h = HostEdit.ForSaving(App.Hosts.Database, found, out existing);
        var before = existing ? App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == h.Id) : null;
        HostEdit.Prepare(h, before);
        HostEntry result = h;
        if (HostEdit.Problem(h, before) is { } problem)
        {
            App.Ops.Warn(problem);
            var dlg = new Dialogs.HostDialog(h, isNew: !existing, HostsTree.AllGroups(App.Hosts.Database));
            if (owner != null) dlg.Owner = owner;
            if (dlg.ShowDialog() != true) return null;
            result = dlg.Result;
        }
        if (!Save(db =>
            {
                int i = db.Hosts.FindIndex(x => x.Id == result.Id);
                if (i >= 0) db.Hosts[i] = result;
                else db.Hosts.Add(result);
                db.CollapsedGroups.RemoveAll(g => result.Group == g || result.Group.StartsWith(g + "/", StringComparison.Ordinal));
            })) return null;
        if (!App.Config.SidebarHostsExpanded)
        {
            App.Config.SidebarHostsExpanded = true;
            ConfigService.Save(App.Config);
        }
        App.Ops.Status(L.T($"Zapisano w Hostach: {result.DisplayName}"));
        return result;
    }

    // ---------------------------------------------------------- terminal SSH

    /// <summary>Windows Terminal: z PATH albo alias aplikacji w %LOCALAPPDATA%\Microsoft\WindowsApps.</summary>
    static string? WindowsTerminal()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim().Trim('"'), "wt.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        return File.Exists(alias) ? alias : null;
    }

    /// <summary>ssh-keygen.exe obok ssh.exe (known_hosts terminala w oknie „Klucze serwerów”); null = brak.</summary>
    public static string? SshKeygenExe()
    {
        if (SshExe() is not { } ssh || Path.GetDirectoryName(ssh) is not { } dir) return null;
        var k = Path.Combine(dir, "ssh-keygen.exe");
        return File.Exists(k) ? k : null;
    }

    /// <summary>Systemowy klient OpenSSH (System32\OpenSSH), a gdy go nie ma - ssh.exe z PATH.</summary>
    static string? SshExe()
    {
        var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
        if (File.Exists(system)) return system;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim().Trim('"'), "ssh.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    /// <summary>Terminal SSH dla sposobu połączenia hosta (port i użytkownik sposobu, klucz hosta).</summary>
    public static void OpenSsh(HostEntry host, HostMethod? method)
    {
        int port = method != null ? host.PortFor(method) : 22;
        var user = method != null ? host.UserFor(method) : host.User;
        Launch(host.DisplayName, host.Address, port, user, host.KeyPath, null, method?.PasswordLogin == true);
    }

    /// <summary>„Terminal SSH tutaj”: ssh na serwer połączenia SFTP i od razu w folderze z panelu.</summary>
    public static void OpenSshHere(RemoteConnection c, string serverPath)
    {
        var title = App.Hosts.Database.HostOf(c)?.DisplayName ?? c.DisplayName;
        Launch(title, c.Host, c.Port, c.User, c.Auth is RemoteAuth.Key or RemoteAuth.Auto ? c.KeyPath : null, serverPath);
    }

    /// <summary>
    /// Nowa karta Windows Terminal z tytułem hosta, a bez niego ssh.exe w nowej konsoli. Argumenty zawsze jako lista;
    /// hasło nie idzie nigdzie - ssh zapyta w terminalu i użyje własnego known_hosts.
    /// </summary>
    static void Launch(string title, string host, int port, string? user, string? key, string? cdPath, bool passwordLogin = false)
    {
        if (passwordLogin) key = null;
        if (SshCommand.Problem(host, user) is { } problem)
        {
            App.Ops.Warn(problem);
            return;
        }
        if (!string.IsNullOrEmpty(key) && !File.Exists(key))
        {
            // Host ze wspólnych ustawień: samo ssh ma tu swoje klucze (~/.ssh, agent) i hasło.
            App.Ops.Status(L.T($"Klucza {Path.GetFileName(key)} nie ma na tym komputerze, ssh spróbuje innych kluczy albo hasła"));
            key = null;
        }
        var ssh = SshExe();
        if (ssh == null)
        {
            App.Ops.Warn(L.T("Nie znaleziono klienta SSH (ssh.exe).\nZainstaluj go: Ustawienia → System → Funkcje opcjonalne → „Klient OpenSSH”."));
            return;
        }
        var wt = WindowsTerminal();
        if (wt != null)
        {
            var sshArgs = SshCommand.Args(host, port, user, key, cdPath == null ? null : SshCommand.CdCommand(cdPath, noDoubleQuotes: true), passwordLogin);
            if (SshCommand.WindowsTerminalArgs(title, ssh, sshArgs) is { } wtArgs && Start(wt, wtArgs)) return;
        }
        if (!Start(ssh, SshCommand.Args(host, port, user, key, cdPath == null ? null : SshCommand.CdCommand(cdPath), passwordLogin)))
            App.Ops.Warn(L.T("Nie udało się uruchomić ssh.exe."));
    }

    static bool Start(string exe, List<string> args)
    {
        try
        {
            // Bez powłoki: proces okienkowy startujący program konsolowy dostaje dla niego nowe okno konsoli.
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            return p != null;
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------- PuTTY

    /// <summary>Sesje PuTTY z rejestru (tylko pola potrzebne do importu; PuTTY i tak nie trzyma haseł).</summary>
    public static List<(string Key, IReadOnlyDictionary<string, object?> Values)> PuttySessions()
    {
        var list = new List<(string, IReadOnlyDictionary<string, object?>)>();
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\SimonTatham\PuTTY\Sessions");
        if (root == null) return list;
        foreach (var name in root.GetSubKeyNames())
        {
            try
            {
                using var k = root.OpenSubKey(name);
                if (k == null) continue;
                var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in new[] { "HostName", "UserName", "PortNumber", "Protocol", "PublicKeyFile" })
                    values[v] = k.GetValue(v);
                list.Add((name, values));
            }
            catch { }
        }
        return list;
    }
}
