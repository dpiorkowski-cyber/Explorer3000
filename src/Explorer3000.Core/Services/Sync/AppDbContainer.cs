using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Nowy, pusty serwer bazy w kontenerze bez sieci, do którego wczytuje się zrzuty: próbne odtworzenie (dane w
/// kontenerze, znika po sprawdzeniu) i przywracanie aplikacji (dane w nowym wolumenie, który zostaje).
/// </summary>
internal sealed class AppDbContainer : IDisposable
{
    public readonly AppPartKind Kind;
    readonly string _name, _user;
    readonly CancellationToken _ct;

    public static string Podman => ExternalTool.Exe("podman");

    /// <summary>Najdłuższe czekanie na gotowość serwera po starcie.</summary>
    internal static TimeSpan StartLimit = TimeSpan.FromMinutes(5);

    // i18n: bez tłumaczenia
    const string PgCounts = """
        SELECT format('%I.%I', schemaname, tablename),
          (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', schemaname, tablename), false, true, '')))[1]::text
          FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') ORDER BY 1
        """;

    AppDbContainer(AppPartKind kind, string name, string user, CancellationToken ct) => (Kind, _name, _user, _ct) = (kind, name, user, ct);

    /// <param name="image">Obraz z kopii.</param>
    /// <param name="user">PostgreSQL: rola administratora (ta, którą zrobiono zrzut).</param>
    /// <param name="mount">Wolumen i miejsce w kontenerze (przywracanie) albo null - dane zostają w kontenerze.</param>
    /// <param name="dataDir">PostgreSQL: PGDATA, gdy inne niż w obrazie.</param>
    public static AppDbContainer Start(AppPartKind kind, string image, string name, string user, string labelValue,
        (string Volume, string Path)? mount, string? dataDir, string? rootPassword, CancellationToken ct)
    {
        var password = rootPassword is { Length: > 0 } ? rootPassword : Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        var env = new Dictionary<string, string>();
        var args = new List<string> { "run", "-d", "--name", name, "--label", AppTrialRestore.Label + "=" + labelValue, "--network", "none" };
        void Set(string key, string value)
        {
            env[key] = value;
            args.Add("-e");
            args.Add(key); // bez wartości: hasło nie trafia do listy procesów
        }
        if (kind == AppPartKind.Postgres)
        {
            Set("POSTGRES_PASSWORD", password);
            Set("POSTGRES_USER", user);
            if (dataDir is { Length: > 0 }) Set("PGDATA", dataDir);
        }
        else
        {
            Set("MARIADB_ROOT_PASSWORD", password);
            Set("MYSQL_ROOT_PASSWORD", password);
        }
        if (mount is { } m) { args.Add("-v"); args.Add(m.Volume + ":" + m.Path); }
        args.Add(image);
        var (code, output) = Exec(args, null, env, ct, TimeSpan.FromMinutes(10));
        if (code != 0) throw new IOException(L.F("Nie udało się uruchomić kontenera bazy z obrazu {0}: {1}", image, ResticBackup.LastLine(output)));
        return new AppDbContainer(kind, name, user, ct);
    }

    public void WaitReady()
    {
        var waited = Stopwatch.StartNew();
        var ping = Kind == AppPartKind.Postgres
            ? new[] { "exec", _name, "pg_isready", "-q", "-h", "127.0.0.1", "-U", _user }
            : new[] { "exec", _name, "sh", "-c", "MYSQL_PWD=\"$MARIADB_ROOT_PASSWORD\" \"$(command -v mariadb || command -v mysql)\" --protocol=tcp -h 127.0.0.1 -uroot -e 'select 1'" };
        while (true)
        {
            // Po TCP: serwer startowy (tworzący pliki) słucha tylko na gnieździe, więc to już właściwy serwer.
            if (Exec(ping, null, null, _ct, TimeSpan.FromMinutes(1)).Code == 0) return;
            var state = Exec(new[] { "inspect", "--format", "{{.State.Status}}", _name }, null, null, _ct, TimeSpan.FromMinutes(1)).Output.Trim();
            if (state is "exited" or "dead" or "stopped" || waited.Elapsed > StartLimit)
                throw new IOException(L.F("Serwer bazy w kontenerze nie wstał ({0}): {1}", state,
                    ResticBackup.LastLine(Exec(new[] { "logs", "--tail", "20", _name }, null, null, _ct, TimeSpan.FromMinutes(1)).Output)));
            if (_ct.WaitHandle.WaitOne(1000)) _ct.ThrowIfCancellationRequested();
        }
    }

    string[] Client(params string[] args) => Kind == AppPartKind.Postgres
        ? new[] { "exec", "-i", _name }.Concat(args).ToArray()
        : new[] { "exec", "-i", _name, "sh", "-c", "MYSQL_PWD=\"$MARIADB_ROOT_PASSWORD\" exec \"$(command -v mariadb || command -v mysql)\" -uroot \"$@\"", "sh" }.Concat(args).ToArray();

    /// <summary>Konta i role. Błędy „już istnieje” są zwykłe (rola administratora jest w nowym serwerze).</summary>
    public List<string> LoadRoles(string file)
    {
        var args = Kind == AppPartKind.Postgres
            ? Client("psql", "-U", _user, "-d", "postgres", "-q", "-v", "ON_ERROR_STOP=0")
            : Client("--force");
        var (code, output) = Exec(args, file, null, _ct, TimeSpan.FromMinutes(10));
        var errors = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.Contains("ERROR", StringComparison.Ordinal) && !l.Contains("already exists", StringComparison.OrdinalIgnoreCase)).ToList();
        if (code != 0 && errors.Count == 0 && Kind == AppPartKind.Postgres) throw new IOException(L.F("Nie udało się odtworzyć kont użytkowników bazy: {0}", ResticBackup.LastLine(output)));
        return errors;
    }

    public void LoadDatabase(string database, string file)
    {
        string[] args;
        if (Kind == AppPartKind.Postgres)
        {
            if (database != "postgres")
            {
                // Nowy, pusty serwer: baza powstaje ze zrzutu (kodowanie, właściciel), więc pustą domyślną usuwamy.
                Require(Client("dropdb", "-U", _user, "--if-exists", database), null);
                args = Client("pg_restore", "-U", _user, "-d", "postgres", "--create", "--exit-on-error");
            }
            else args = Client("pg_restore", "-U", _user, "-d", "postgres", "--exit-on-error");
        }
        else args = Client(); // zrzut ma CREATE DATABASE i USE
        Require(args, file);
    }

    public Dictionary<string, long> CountRows(string database)
    {
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        if (Kind == AppPartKind.Postgres)
        {
            var output = Require(new[] { "exec", _name, "psql", "-XqAt", "-v", "ON_ERROR_STOP=1", "-F", "\t", "-U", _user, "-d", database, "-c", PgCounts }, null);
            foreach (var f in output.Split('\n').Select(l => l.Split('\t')).Where(f => f.Length == 2))
                if (long.TryParse(f[1], out var n)) rows[f[0]] = n;
        }
        else
        {
            var tables = Require(Client("-N", "-B", "-r", "-e", "show full tables where Table_type = \"BASE TABLE\"", database), null)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')[0]).ToList();
            foreach (var t in tables)
                rows[t] = Require(Client("-N", "-B", "-r", "-e", $"select exists(select 1 from `{t.Replace("`", "``")}`)", database), null).Trim() == "1" ? 1 : 0;
        }
        return rows;
    }

    /// <summary>Zatrzymanie z zapisaniem danych (przy przywracaniu do wolumenu).</summary>
    public void Stop() => Require(new[] { "stop", "-t", "120", _name }, null);

    public void Dispose()
    {
        try { Exec(new[] { "rm", "-f", "-v", _name }, null, null, CancellationToken.None, TimeSpan.FromMinutes(5)); }
        // i18n: bez tłumaczenia
        catch (Exception ex) when (ex is IOException or TimeoutException) { ErrorLog.Write(ex, "kopia aplikacji: kontener " + _name); }
    }

    string Require(string[] args, string? input)
    {
        var (code, output) = Exec(args, input, null, _ct, TimeSpan.FromHours(6));
        if (code != 0) throw new IOException(L.F("Polecenie w kontenerze bazy zakończyło się kodem {0}: {1}", code, ResticBackup.LastLine(output)));
        return output;
    }

    /// <summary>
    /// <c>podman</c> z plikiem na wejściu. Wyjście: standardowe, a gdy kod różny od 0 albo wczytywany jest plik - razem
    /// z błędami (psql wypisuje w nich, co się nie udało).
    /// </summary>
    internal static (int Code, string Output) Exec(IEnumerable<string> args, string? input, IDictionary<string, string>? env,
        CancellationToken ct, TimeSpan limit)
    {
        var psi = new ProcessStartInfo(Podman)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        Process p;
        try { p = Process.Start(psi) ?? throw new IOException(Podman); }
        catch (System.ComponentModel.Win32Exception) { throw new MissingProgramException(Podman); }
        using (p)
        using (var timer = new CancellationTokenSource(limit))
        using (var both = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token))
        using (both.Token.Register(() => { try { p.Kill(true); } catch { } }))
        {
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            try
            {
                if (input != null)
                {
                    using var f = File.OpenRead(input);
                    f.CopyTo(p.StandardInput.BaseStream);
                }
                p.StandardInput.Close();
            }
            catch (IOException) { } // program skończył przed końcem pliku - powód jest w kodzie
            p.WaitForExit();
            var output = o.GetAwaiter().GetResult();
            var error = e.GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            if (timer.IsCancellationRequested) throw new TimeoutException(L.F("{0}: przekroczony czas", "podman"));
            return (p.ExitCode, p.ExitCode != 0 || input != null ? output + "\n" + error : output);
        }
    }
}
