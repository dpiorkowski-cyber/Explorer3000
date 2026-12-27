using System.Security.Cryptography;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Klucz ssh kopii aplikacji: osobny klucz w danych programu, który na serwerze umie tylko uruchomić pomocnika
/// (<c>restrict,command=…</c>) i czytać projekty z listy dozwolonych. Instalacja i cofnięcie idą zwykłym ssh
/// użytkownika; nic nie wymaga roota. Osobno: klucz odzyskiwania repozytorium restic.
/// </summary>
public static class AppKeySetup
{
    public const string Folder = "klucze-kopii";

    public static string KeyPath(SyncJob job) => Path.Combine(SyncEngine.StateDir, Folder, job.Id);

    /// <summary>Trzy zmiany na serwerze, pokazywane przed instalacją.</summary>
    public static string Changes(string project) => string.Join("\n",
        // i18n: bez tłumaczenia
        "~/.local/lib/explorer3000/pomocnik-kopii.sh  " + L.T("(pomocnik tylko do odczytu)"),
        // i18n: bez tłumaczenia
        "~/.config/e3k-kopie/dozwolone  " + L.F("(dopisany projekt {0})", project),
        "~/.ssh/authorized_keys  " + L.T("(jeden wiersz: restrict,command=\"…pomocnik-kopii.sh --klucz\" ssh-ed25519 …)"));

    /// <summary>Adres dla <c>ssh -F none</c> z konfiguracji użytkownika (alias, port, ProxyJump, HostKeyAlias).</summary>
    public static (string Host, int Port, string? HostKeyAlias, string? ProxyJump) Resolve(string host, int port)
    {
        var at = host.IndexOf('@');
        string? user = at > 0 ? host[..at] : null;
        var name = at > 0 ? host[(at + 1)..] : host;
        var info = SshConfig.Resolve(name, port != 22 ? port : null, user);
        if (info == null || info.HostName.Length == 0) return (host, port, null, null);
        if (info.ProxyCommand != null && info.ProxyJump == null)
            throw new InvalidOperationException(L.T("Ten adres łączy się przez ProxyCommand - klucz kopii tego nie obsługuje (ProxyJump tak)."));
        var account = info.User.Length > 0 ? info.User : user;
        return ((account != null ? account + "@" : "") + info.HostName, info.Port, info.HostKeyAlias, info.ProxyJump);
    }

    /// <summary>Tworzy klucz (gdy brak), ustawia serwer i sprawdza połączenie nim; wynik zapisuje w ustawieniach zadania.</summary>
    public static void Install(SyncJob job, CancellationToken ct)
    {
        var app = job.Backup?.App ?? throw new InvalidOperationException("app");
        if (app.Host.Trim().Length == 0) throw new InvalidOperationException(L.T("Klucz kopii jest tylko dla serwera."));
        var (host, port, alias, jump) = Resolve(app.Host.Trim(), app.Port);
        var key = KeyPath(job);
        var publicKey = EnsureKey(key, ct);
        var r = new AppHost(app, useKey: false).RunSetup(ct, InstallScript(), app.Project, publicKey);
        if (r.Code != 0) throw new IOException(L.F("Nie udało się ustawić serwera: {0}", r.Why));
        var previous = (app.KeyFile, app.KeyHost, app.KeyPort, app.HostKeyAlias, app.ProxyJump);
        (app.KeyFile, app.KeyHost, app.KeyPort, app.HostKeyAlias, app.ProxyJump) = (key, host, port, alias, jump);
        try
        {
            var keyed = new AppHost(app);
            keyed.Require(ct, "wersja");
            keyed.Require(ct, "wykryj", app.Project);
        }
        catch
        {
            (app.KeyFile, app.KeyHost, app.KeyPort, app.HostKeyAlias, app.ProxyJump) = previous;
            throw;
        }
    }

    /// <summary>Usuwa wiersz klucza z serwera (z ostatnim także pomocnika i listę) i sam klucz.</summary>
    /// <returns>False: nie ma plików klucza, więc serwer został bez zmian (wiersz trzeba usunąć ręcznie).</returns>
    public static bool Uninstall(SyncJob job, CancellationToken ct)
    {
        var app = job.Backup?.App ?? throw new InvalidOperationException("app");
        var key = app.KeyFile.Length > 0 ? app.KeyFile : KeyPath(job);
        var publicKey = PublicKey(key, ct);
        if (publicKey != null)
        {
            var r = new AppHost(app, useKey: false).RunSetup(ct, RemoveScript(), app.Project, publicKey);
            if (r.Code != 0) throw new IOException(L.F("Nie udało się cofnąć zmian na serwerze: {0}", r.Why));
        }
        // Kasowany tylko klucz utworzony przez program; wskazany ręcznie zostaje.
        if (key == KeyPath(job))
        {
            File.Delete(key);
            File.Delete(key + ".pub");
        }
        (app.KeyFile, app.KeyHost, app.KeyPort, app.HostKeyAlias, app.ProxyJump) = ("", null, null, null, null);
        return publicKey != null;
    }

    /// <summary>Klucz publiczny (sam rodzaj i treść) z pliku .pub albo wyliczony z prywatnego; null, gdy się nie da.</summary>
    internal static string? PublicKey(string key, CancellationToken ct)
    {
        string text;
        if (File.Exists(key + ".pub")) text = File.ReadAllText(key + ".pub");
        else if (File.Exists(key))
        {
            var (code, output, _) = ExternalTool.Run(ExternalTool.Exe("ssh-keygen"), new[] { "-y", "-P", "", "-f", key }, ct);
            if (code != 0) return null;
            text = output;
        }
        else return null;
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? null : parts[0] + " " + parts[1];
    }

    static string EnsureKey(string path, CancellationToken ct)
    {
        if (!File.Exists(path) || !File.Exists(path + ".pub"))
        {
            AppBackup.CreatePrivate(Path.GetDirectoryName(path)!);
            File.Delete(path);
            File.Delete(path + ".pub");
            ExternalTool.Check(ExternalTool.Exe("ssh-keygen"), new[] { "-q", "-t", "ed25519", "-N", "", "-C", "e3k-kopie", "-f", path }, ct);
        }
        return File.ReadAllText(path + ".pub").Trim();
    }

    const string ScriptStart = """
        set -euo pipefail
        export LC_ALL=C
        projekt="$(printf '%s' "$1" | base64 -d)"
        klucz="$(printf '%s' "$2" | base64 -d)"
        odmowa() { printf '%s\n' "$*" >&2; exit 64; }
        [[ "$projekt" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]*$ ]] || odmowa "niedozwolona nazwa projektu"
        [[ "$klucz" =~ ^ssh-ed25519\ ([A-Za-z0-9+/=]+)(\ [A-Za-z0-9._@-]+)?$ ]] || odmowa "niedozwolony klucz"
        blob="${BASH_REMATCH[1]}"
        [[ "$HOME" != *[\"\'\\]* ]] || odmowa "cudzyslow w sciezce HOME"
        umask 077
        bin="$HOME/.local/lib/explorer3000"
        cfg="$HOME/.config/e3k-kopie"
        ak="$HOME/.ssh/authorized_keys"
        """;

    // i18n: bez tłumaczenia
    internal static string InstallScript() => ScriptStart + """

        mkdir -p "$bin" "$cfg" "$HOME/.ssh"
        cat > "$bin/pomocnik-kopii.sh.nowy" <<'E3K_KONIEC_POMOCNIKA'

        """ + AppHost.Script().TrimEnd('\n') + """

        E3K_KONIEC_POMOCNIKA
        chmod 700 "$bin/pomocnik-kopii.sh.nowy"
        mv "$bin/pomocnik-kopii.sh.nowy" "$bin/pomocnik-kopii.sh"
        touch "$cfg/dozwolone"
        grep -qxF -- "$projekt" "$cfg/dozwolone" || printf '%s\n' "$projekt" >> "$cfg/dozwolone"
        touch "$ak"
        chmod 600 "$ak"
        if ! grep -qF -- "$blob" "$ak"; then
          if [[ -s "$ak" && -n "$(tail -c 1 "$ak")" ]]; then printf '\n' >> "$ak"; fi
          q=\'
          printf 'restrict,command="%s%s%s --klucz" %s\n' "$q" "$bin/pomocnik-kopii.sh" "$q" "$klucz" >> "$ak"
        fi

        """;

    // i18n: bez tłumaczenia
    internal static string RemoveScript() => ScriptStart + """

        if [[ -f "$ak" ]]; then
          # Kopia obok i podmiana przez mv: przy pełnym dysku albo błędzie grepa oryginał zostaje nietknięty, inaczej
          # ucięty plik odciąłby logowanie ssh. Przy dowiązaniu podmieniany jest plik docelowy.
          cel="$(readlink -f -- "$ak")"
          nowy="$cel.e3k"
          rm -f -- "$nowy"
          cp -p -- "$cel" "$nowy"
          ile="$(grep -cF -- "$blob" "$cel" || true)"
          kod=0; grep -vF -- "$blob" "$cel" > "$nowy" || kod=$?
          przed="$(grep -c '' "$cel" || true)"; po="$(grep -c '' "$nowy" || true)"
          if (( kod > 1 )) || (( przed - po != ile )); then
            rm -f -- "$nowy"
            printf '%s\n' "nie udalo sie bezpiecznie przepisac authorized_keys - nic nie zmieniono" >&2
            exit 65
          fi
          mv -f -- "$nowy" "$cel"
        fi
        # Ostatni klucz kopii na tym koncie: znika też pomocnik i lista projektów.
        if [[ ! -f "$ak" ]] || ! grep -qF "pomocnik-kopii.sh" "$ak"; then
          rm -f "$cfg/dozwolone" "$bin/pomocnik-kopii.sh"
          rmdir "$cfg" "$bin" 2>/dev/null || true
        fi

        """;

    /// <summary>
    /// Drugie hasło repozytorium restic do zapisania poza komputerem (menedżer haseł, papier). Pokazywane raz;
    /// program go nie przechowuje.
    /// </summary>
    public static string AddRecoveryKey(SyncJob job, CancellationToken ct)
    {
        const string letters = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // bez znaków łatwych do pomylenia na papierze
        var password = new StringBuilder();
        for (int i = 0; i < 30; i++)
        {
            if (i > 0 && i % 5 == 0) password.Append('-');
            password.Append(letters[RandomNumberGenerator.GetInt32(letters.Length)]);
        }
        var folder = Path.Combine(SyncEngine.StateDir, Folder);
        AppBackup.CreatePrivate(folder);
        var file = Path.Combine(folder, job.Id + ".nowe-haslo");
        try
        {
            File.Delete(file);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var w = new StreamWriter(new FileStream(file, options))) w.Write(password.ToString());
            ExternalTool.Check(ExternalTool.Exe("restic"), new[] { "key", "add", "--user", "klucz-odzyskiwania", "--new-password-file", file },
                ct, ResticBackup.Env(job), timeout: TimeSpan.FromMinutes(10));
        }
        finally
        {
            File.Delete(file);
        }
        return password.ToString();
    }
}
