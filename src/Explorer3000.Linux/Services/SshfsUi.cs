using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Podłącz jako dysk (sshfs)” dla hosta SFTP (D27): folder <c>~/Serwery/&lt;nazwa&gt;</c> widoczny dla wszystkich
/// programów. Profil z <c>~/.ssh/config</c> - systemowy ssh i jego <c>known_hosts</c>; host z bazy programu -
/// klucz serwera zapamiętany w programie (pierwsze połączenie potwierdza go jak zwykle), wpisany do prywatnego
/// <c>known_hosts</c> programu. Zawsze <c>StrictHostKeyChecking=yes</c>. Hasło przez standardowe wejście.
/// Zamknięcie programu nie odłącza dysku; zerwane połączenie (punkt montowania „nie odpowiada”) - odłączenie
/// i podłączenie od nowa.
/// </summary>
public static class SshfsUi
{
    public static bool Available => Desktop.Which("sshfs") != null;

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Prywatny known_hosts programu (0600, folder 0700).</summary>
    static string KnownHostsFile
    {
        get
        {
            var dir = Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } d ? d : Path.Combine(Home, ".local", "share"), "Explorer3000", "ssh");
            Directory.CreateDirectory(dir);
            try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
            return Path.Combine(dir, "known_hosts");
        }
    }

    public static async Task MountAsync(RemoteConnection c, Action<string> navigate)
    {
        if (!Available)
        {
            App.Ops.Warn(L.T($"Brak programu sshfs. Zainstaluj go: {SystemPackages.Hint(SystemPackages.Sshfs)}"));
            return;
        }
        var remotePath = string.IsNullOrWhiteSpace(c.StartPath) ? "" : c.StartPath.Trim();
        if (SshfsMount.Validate(c, remotePath) is { } invalid)
        {
            App.Ops.Warn(invalid);
            return;
        }
        var alias = SshfsMount.SshConfigAlias(c, HostImport.FromSshConfig().Select(i => i.Host.Name));
        var trust = alias != null ? SshfsTrust.SshConfig : SshfsTrust.Pinned;
        var mountPoint = SshfsMount.MountPointFor(Home, c, SshfsMount.Source(c, remotePath, trust, alias), MountTable.Read());

        // Już podłączony: wejdź; zerwany (punkt nie odpowiada): odłącz i podłącz od nowa.
        if (IsMounted(mountPoint))
        {
            if (await Task.Run(() => Responds(mountPoint)))
            {
                navigate(mountPoint);
                return;
            }
            await CloudRemotes.UnmountAsync(mountPoint, lazy: true);
        }

        string? knownHosts = null;
        try
        {
            if (trust == SshfsTrust.Pinned)
            {
                App.Ops.Status(L.T($"Sprawdzanie klucza serwera {c.DisplayName}…"));
                // Klucz jeszcze niepotwierdzony: zwykłe połączenie programu pyta o niego (i o hasło).
                if (c.HostKeySha256 == null) await Remote.ConnectAsync(c);
                var key = await Task.Run(() => SshfsMount.FetchHostKey(c));
                if (key == null)
                {
                    App.Ops.Warn(L.T($"Nie można pobrać klucza serwera {c.Host}:{c.Port}."));
                    return;
                }
                var fp = SshfsMount.Fingerprint(key.Value.Key);
                if (c.HostKeySha256 == null || !string.Equals(c.HostKeySha256.TrimEnd('='), fp, StringComparison.Ordinal))
                {
                    App.Ops.Warn(new HostKeyChangedException(c, c.HostKeySha256 ?? "-", fp).Message);
                    return;
                }
                knownHosts = KnownHostsFile;
                var existing = File.Exists(knownHosts) ? await File.ReadAllTextAsync(knownHosts) : null;
                await File.WriteAllTextAsync(knownHosts, SshfsMount.UpdateKnownHosts(existing, c.Host, c.Port, key.Value.Algorithm, key.Value.Key));
                File.SetUnixFileMode(knownHosts, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (RemoteCancelledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można połączyć z {c.Host}.\n{ex.Message}"));
            return;
        }

        string? secret = null;
        if (c.Auth == RemoteAuth.Password)
        {
            secret = await Task.Run(() => Secret(c));
            if (secret == null) return;
        }

        try
        {
            Directory.CreateDirectory(mountPoint);
            if (Directory.EnumerateFileSystemEntries(mountPoint).Any())
            {
                App.Ops.Warn(L.T($"Folder {mountPoint} nie jest pusty - sshfs montuje tylko w pustym folderze."));
                return;
            }
        }
        catch (Exception ex)
        {
            App.Ops.Warn(ex.Message);
            return;
        }

        App.Ops.Status(L.T($"Podłączanie {c.DisplayName} jako dysku (sshfs)…"));
        var sshLog = SshLogFile();
        var args = SshfsMount.Arguments(c, remotePath, mountPoint, trust, alias, knownHosts, sshLog);
        var (code, stderr) = await Task.Run(() => Run(args, secret));
        var log = ReadAndDelete(sshLog);
        if (code != 0 && secret != null && SshfsMount.NeedsKeyboardInteractive(log))
        {
            // Serwer bez metody „password” (tylko keyboard-interactive): jedna próba tą metodą.
            sshLog = SshLogFile();
            args = SshfsMount.Arguments(c, remotePath, mountPoint, trust, alias, knownHosts, sshLog, keyboardInteractive: true);
            (code, stderr) = await Task.Run(() => Run(args, secret));
            log = ReadAndDelete(sshLog);
        }
        if (code == 0)
        {
            App.Ops.Status(L.T($"Podłączono {c.DisplayName} w {mountPoint} (sshfs). Odłączysz go prawym klikiem w sekcji „Sieć”."));
            navigate(mountPoint);
            return;
        }
        try { if (!Directory.EnumerateFileSystemEntries(mountPoint).Any()) Directory.Delete(mountPoint); } catch { }
        var details = string.Join("\n", new[] { log.Trim(), stderr.Trim() }.Where(x => x.Length > 0).Distinct());
        var failure = SshfsMount.Diagnose(details);
        if (failure == SshfsFailure.HostKey && trust == SshfsTrust.SshConfig)
        {
            var owner = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (owner != null && await Ui.Dialogs.Confirm(owner, L.T("Nieznany klucz serwera"),
                    L.T($"ssh nie zna jeszcze klucza serwera „{alias}” (albo klucz się zmienił). Połącz się raz w terminalu, sprawdź odcisk klucza i potwierdź go - potem „Podłącz jako dysk” zadziała.\n\n{details}"),
                    L.T("Zweryfikuj hosta w terminalu"), L.T("Anuluj")))
            {
                if (Desktop.RunInTerminal(["ssh", alias!, "exit"], Home, L.T($"Weryfikacja hosta {alias}")) is { } error) App.Ops.Warn(error);
            }
            return;
        }
        var reason = failure switch
        {
            SshfsFailure.HostKey => L.T("Serwer przedstawił inny klucz niż zapamiętany - podłączenie wstrzymane. Jeśli klucz zmieniono celowo, połącz się z hostem w programie i potwierdź nowy klucz."),
            SshfsFailure.Auth when c.Auth == RemoteAuth.Password => L.T("Serwer odrzucił hasło. Popraw je we właściwościach hosta (zapisane hasło) i spróbuj ponownie."),
            SshfsFailure.Auth when trust == SshfsTrust.SshConfig => L.T("Serwer odrzucił logowanie. Profil z ~/.ssh/config musi logować się kluczem bez pytań (np. przez ssh-agent) - sprawdź to poleceniem ssh w terminalu."),
            SshfsFailure.Auth => L.T("Serwer odrzucił klucz. Sprawdź ścieżkę klucza we właściwościach hosta; klucz z hasłem musi być dodany do ssh-agent."),
            SshfsFailure.Network => L.T("Nie można połączyć się z serwerem (adres, port albo sieć)."),
            SshfsFailure.NoPath => L.T("Na serwerze nie ma folderu startowego z właściwości hosta."),
            _ => null,
        };
        var text = reason == null
            ? L.T($"Nie udało się podłączyć {c.DisplayName} (sshfs, kod {code}):\n{details}")
            : L.T($"Nie udało się podłączyć {c.DisplayName} (sshfs). {reason}\n\n{details}");
        App.Ops.Warn(text);
    }

    /// <summary>Dziennik ssh dla jednego podłączenia (w katalogu sesji, bez spacji i przecinków - patrz <see cref="SshfsMount.UsableLogPath"/>).</summary>
    static string? SshLogFile()
    {
        var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
        var path = Path.Combine(dir, $"explorer3000-sshfs-{Guid.NewGuid():N}.log");
        return SshfsMount.UsableLogPath(path) ? path : null;
    }

    static string ReadAndDelete(string? path)
    {
        if (path == null || !File.Exists(path)) return "";
        try
        {
            var text = File.ReadAllText(path);
            File.Delete(path);
            return text.Length > 4000 ? text[..4000] : text;
        }
        catch { return ""; }
    }

    static string? Secret(RemoteConnection c)
    {
        try
        {
            if (Remote.Secrets?.Get(c.CredentialTarget) is { Length: > 0 } stored) return stored;
        }
        catch { }
        var answer = Remote.AskSecret?.Invoke(new SecretQuestion(c, ForKey: false, Error: null));
        if (answer == null) return null;
        if (answer.Remember)
        {
            try { Remote.Secrets?.Set(c.CredentialTarget, c.User, answer.Secret); } catch { }
        }
        return answer.Secret;
    }

    static bool IsMounted(string path) => MountTable.Read().Any(m => m.Root == path.TrimEnd('/'));

    /// <summary>Punkt montowania odpowiada (zerwany sshfs zwraca „Transport endpoint is not connected”).</summary>
    static bool Responds(string path)
    {
        var t = Task.Run(() =>
        {
            try
            {
                _ = Directory.EnumerateFileSystemEntries(path).FirstOrDefault();
                return true;
            }
            catch { return false; }
        });
        return t.Wait(TimeSpan.FromSeconds(5)) && t.Result;
    }

    static (int Code, string Stderr) Run(List<string> args, string? secret)
    {
        try
        {
            var psi = new ProcessStartInfo("sshfs")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            if (secret != null) p.StandardInput.WriteLine(secret);
            p.StandardInput.Close();
            var stderr = p.StandardError.ReadToEndAsync();
            var stdout = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(45_000))
            {
                try { p.Kill(true); } catch { }
                return (-2, L.T("sshfs nie odpowiedział w ciągu 45 s."));
            }
            // sshfs przechodzi w tło (proces dziecka może trzymać wyjście) - nie czekamy dłużej niż 2 s.
            Task.WaitAll([stderr, stdout], TimeSpan.FromSeconds(2));
            return (p.ExitCode, stderr.IsCompleted ? stderr.Result : "");
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
