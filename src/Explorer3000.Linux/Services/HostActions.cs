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
