using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Sekcja „Hosty”: zapis bazy i terminal SSH (wykryty emulator terminala, każdy z własną składnią).</summary>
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

    /// <summary>
    /// Czy sposób ma zapamiętane hasło (pliki: hasło albo hasło klucza, RDP xfreerdp: hasło pod celem metody).
    /// secret-tool bywa wolny - odczyt poza wątkiem UI.
    /// </summary>
    public static Task<bool> CanForgetPasswordAsync(HostEntry h, HostMethod m)
    {
        string? target = m.Kind == HostMethodKind.Rdp ? h.SecretTarget(m)
            : m.Kind == HostMethodKind.Files && m.Connection is { Auth: not RemoteAuth.Anonymous } c ? c.CredentialTarget : null;
        if (target == null) return Task.FromResult(false);
        return Task.Run(() =>
        {
            try { return Remote.Secrets?.Get(target) != null; }
            catch { return false; }
        });
    }

    /// <summary>Zapomina zapamiętane hasło sposobu (pęk kluczy) i pokazuje to w pasku stanu.</summary>
    public static void ForgetPassword(HostEntry h, HostMethod m)
    {
        string? target = m.Kind == HostMethodKind.Rdp ? h.SecretTarget(m) : m.Connection?.CredentialTarget;
        if (target == null) return;
        if (m.Connection is { } c) Remote.Disconnect(c);
        _ = Task.Run(() =>
        {
            try { Remote.Secrets?.Delete(target); }
            catch { }
        });
        App.Ops.Status(m.Kind == HostMethodKind.Rdp ? L.T($"Usunięto hasło RDP dla {h.DisplayName}") : L.T("Usunięto zapamiętane hasło"));
    }

    /// <summary>
    /// „Zapisz połączenie”: okno sposobu połączenia z polami z adresu (<see cref="HostEdit.FromAddress"/>), potem
    /// zapis bez okna hosta - nowy host o tym adresie albo sposób dopisany do istniejącego. Gdy czegoś brakuje
    /// (np. użytkownika przy logowaniu hasłem) - pełne okno hosta. Null = anulowano albo nie zapisano.
    /// </summary>
    public static async Task<HostEntry?> SaveFoundAsync(Avalonia.Controls.Window owner, HostEntry found)
    {
        if (!await HostsVaultUi.EnsureUnlockedAsync(owner) || found.Methods.Count == 0) return null;
        var preview = HostEdit.ForSaving(App.Hosts.Database, found.Clone(), out bool existing);
        HostEdit.UserIntoMethod(found, existing ? preview : null);
        if (await Ui.HostDialogs.EditMethod(owner, found.Methods[0], preview, isNew: true, HostEdit.SaveTitle(found, preview, existing)) is not { } edited) return null;
        found.Methods[0] = edited;
        // Nowy host bez użytkownika: wpisany w sposobie staje się użytkownikiem hosta (terminal SSH weźmie go stąd).
        if (!existing && found.User.Length == 0 && edited.User is { } u)
        {
            found.User = u;
            edited.User = null;
        }
        var h = HostEdit.ForSaving(App.Hosts.Database, found, out existing);
        HostEdit.Prepare(h, existing ? App.Hosts.Database.Hosts.FirstOrDefault(x => x.Id == h.Id) : null);
        var result = h;
        if (HostEdit.Problem(h) is { } problem)
        {
            App.Ops.Warn(problem);
            if (await Ui.HostDialogs.EditHost(owner, h, isNew: !existing, HostsTree.AllGroups(App.Hosts.Database)) is not { } full) return null;
            result = full;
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
            App.Ops.Save();
        }
        App.Ops.Status(L.T($"Zapisano w Hostach: {result.DisplayName}"));
        return result;
    }

    /// <summary>
    /// Udział SMB podłączony przez gvfs, w którym leży <paramref name="path"/> (<c>…/gvfs/smb-share:server=…,share=…</c>):
    /// host do zapisania (adres, użytkownik, udział); null = to nie udział SMB.
    /// </summary>
    public static HostEntry? ShareFromGvfsPath(string path)
    {
        if (!Gvfs.Contains(path)) return null;
        var id = path[(Gvfs.Root.Length + 1)..].Split('/')[0];
        if (!id.StartsWith("smb-share:", StringComparison.Ordinal)) return null;
        var (_, uri) = Gvfs.Describe(id);
        return HostEdit.FromAddress(uri);
    }

    /// <summary>
    /// Terminal: pierwszy znaleziony z <see cref="SshCommand.LinuxTerminals"/>. x-terminal-emulator jest rozpoznawany
    /// po pliku, na który wskazuje (na Mincie gnome-terminal.wrapper → gnome-terminal), żeby użyć właściwej składni.
    /// </summary>
    static (string Program, string Kind)? Terminal()
    {
        foreach (var t in SshCommand.LinuxTerminals)
        {
            var path = Desktop.Which(t);
            if (path == null) continue;
            if (t != "x-terminal-emulator") return (path, t);
            try
            {
                var target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true);
                if (target != null && SshCommand.KnownTerminal(Path.GetFileName(target.FullName)) is { } known && Desktop.Which(known) is { } real)
                    return (real, known);
            }
            catch { }
            return (path, t);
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
        Launch(title, c.Host, c.Port, c.User, c.Auth == RemoteAuth.Key ? c.KeyPath : null, serverPath);
    }

    /// <summary>
    /// ssh w nowym oknie terminala, argumenty zawsze jako lista (bez sklejania w napis). Hasło nie idzie nigdzie -
    /// ssh zapyta w terminalu i użyje własnego known_hosts. Nieudane połączenie zostawia okno do Entera.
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
            App.Ops.Warn(L.T($"Plik klucza nie istnieje:\n{key}"));
            return;
        }
        if (Desktop.Which("ssh") == null)
        {
            App.Ops.Warn(L.T("Nie znaleziono programu ssh. Zainstaluj pakiet openssh-client."));
            return;
        }
        if (Terminal() is not { } term)
        {
            App.Ops.Warn(L.T("Nie znaleziono emulatora terminala (gnome-terminal, konsole, xfce4-terminal, xterm…)."));
            return;
        }
        var sshArgs = SshCommand.Args(host, port, user, key, cdPath == null ? null : SshCommand.CdCommand(cdPath), passwordLogin);
        var args = SshCommand.TerminalArgs(term.Kind, title, SshCommand.WithPauseOnError("ssh", sshArgs));
        try
        {
            var psi = new ProcessStartInfo(term.Program) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się uruchomić terminala:\n{ex.Message}"));
        }
    }
}
