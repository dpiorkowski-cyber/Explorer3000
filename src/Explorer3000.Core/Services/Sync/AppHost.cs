using System.Diagnostics;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Wynik pomocnika: kod, wyjście tekstowe (puste przy zapisie do pliku) i błędy.</summary>
public sealed record HelperResult(int Code, string Stdout, string Stderr)
{
    /// <summary>Wiersze „e3k-nazwa…” ze stderr, podzielone po tabulatorach (bez samej nazwy).</summary>
    public IEnumerable<string[]> Data(string name) => Stderr.Split('\n')
        .Where(l => l.StartsWith(name + "\t", StringComparison.Ordinal) || l.StartsWith(name + " ", StringComparison.Ordinal))
        .Select(l => l[(name.Length + 1)..].Split('\t'));

    /// <summary>Ostatni wiersz błędów, który nie jest danymi ani ostrzeżeniem Podmana.</summary>
    public string Why => Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .LastOrDefault(l => !l.StartsWith("e3k-", StringComparison.Ordinal) && !l.Contains("level=warning")) ?? "";
}

/// <summary>
/// Pomocnik kopii aplikacji (<c>pomocnik-kopii.sh</c>) na tym komputerze albo na serwerze przez ssh. Argumenty idą
/// w base64, więc nazwy ze spacjami nie trafiają do żadnej powłoki. Na serwerze z kluczem kopii działa tylko to,
/// co pozwala wiersz <c>authorized_keys</c>; bez klucza (ustawianie) skrypt jest podawany przez zwykłe ssh.
/// </summary>
public sealed class AppHost
{
    public const string Version = "2";

    readonly string _host, _key, _script;
    readonly int _port;
    readonly string? _hostKeyAlias, _proxyJump;

    /// <summary>Po tylu minutach bez ani jednego nowego bajtu przebieg jest przerywany.</summary>
    internal static TimeSpan StallLimit = TimeSpan.FromMinutes(30);

    public AppHost(AppBackupSettings app, bool useKey = true)
    {
        _key = useKey && app.Host.Trim().Length > 0 ? app.KeyFile.Trim() : "";
        // Z kluczem (-F none) potrzebny rozwinięty adres; bez klucza alias i cała konfiguracja użytkownika.
        _host = (_key.Length > 0 && app.KeyHost is { Length: > 0 } k ? k : app.Host).Trim();
        _port = _key.Length > 0 ? app.KeyPort ?? app.Port : app.Port;
        _hostKeyAlias = app.HostKeyAlias;
        _proxyJump = app.ProxyJump;
        if (_host.Length > 0 && HostError(_host) is { } bad) throw new InvalidOperationException(bad);
        _script = _host.Length == 0 || _key.Length == 0 ? Script() : "";
    }

    public bool IsLocal => _host.Length == 0;

    public static string? HostError(string host) =>
        host.Length > 0 && (host.StartsWith('-') || !host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '@' or ':' or '[' or ']' or '%'))
            ? L.F("Niedozwolony adres serwera: {0}", host) : null;

    /// <summary>Treść pomocnika wbudowanego w program (końce wierszy zawsze uniksowe).</summary>
    public static string Script()
    {
        using var s = typeof(AppHost).Assembly.GetManifestResourceStream("pomocnik-kopii.sh")
                      ?? throw new InvalidOperationException("pomocnik-kopii.sh");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd().Replace("\r", "");
    }

    // Pusty argument zginąłby między spacjami polecenia ssh, więc idzie jako „=”.
    static string B64(string s) => s.Length == 0 ? "=" : Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    /// <summary>Program i argumenty; skrypt na standardowe wejście, gdy <c>input</c> nie jest nullem.</summary>
    internal (string Exe, List<string> Args, string? Input) Command(string cmd, IEnumerable<string> args)
    {
        var encoded = args.Select(B64).ToList();
        if (IsLocal)
        {
            // „-s --”: skrypt z wejścia, nic nie trzeba zapisywać na dysk.
            return (ExternalTool.Exe("bash"), new List<string> { "-s", "--", cmd }.Concat(encoded).ToList(), _script);
        }
        var ssh = new List<string> { "-o", "BatchMode=yes", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=8" };
        if (_key.Length > 0)
        {
            // -F none i IdentityAgent=none: bez nich agent mógłby podać klucz administratora i obejść ograniczenie.
            ssh.InsertRange(0, new[] { "-F", "none", "-i", _key, "-o", "IdentitiesOnly=yes", "-o", "IdentityAgent=none" });
            ssh.AddRange(new[] { "-p", _port.ToString() });
            if (!string.IsNullOrEmpty(_hostKeyAlias)) ssh.AddRange(new[] { "-o", "HostKeyAlias=" + _hostKeyAlias });
            if (!string.IsNullOrEmpty(_proxyJump)) ssh.AddRange(new[] { "-o", "ProxyJump=" + _proxyJump });
            ssh.Add("--");
            ssh.Add(_host);
            ssh.Add(string.Join(' ', new[] { cmd }.Concat(encoded)));
            return (ExternalTool.Exe("ssh"), ssh, null);
        }
        // ControlMaster=no: ssh z ControlPersist zostawiłby w tle połączenie trzymające nasze stderr.
        ssh.AddRange(new[] { "-o", "ControlMaster=no" });
        if (_port != 22) ssh.AddRange(new[] { "-p", _port.ToString() });
        ssh.Add("--");
        ssh.Add(_host);
        ssh.Add("bash -s -- " + string.Join(' ', new[] { cmd }.Concat(encoded)));
        return (ExternalTool.Exe("ssh"), ssh, _script);
    }

    /// <summary>Własny skrypt przez zwykłe ssh użytkownika (instalacja i cofnięcie klucza), argumenty w base64.</summary>
    public HelperResult RunSetup(CancellationToken ct, string script, params string[] args)
    {
        if (IsLocal || _key.Length > 0) throw new InvalidOperationException("ssh");
        var encoded = args.Select(B64).ToList();
        var ssh = new List<string> { "-o", "BatchMode=yes", "-o", "ConnectTimeout=20", "-o", "ControlMaster=no" };
        if (_port != 22) ssh.AddRange(new[] { "-p", _port.ToString() });
        ssh.AddRange(new[] { "--", _host, "bash -s -- " + string.Join(' ', encoded) });
        using var text = new MemoryStream();
        var r = Pipe(ExternalTool.Exe("ssh"), ssh, script, text, ct, null, TimeSpan.FromMinutes(5));
        return r with { Stdout = Encoding.UTF8.GetString(text.ToArray()) };
    }

    /// <summary>Polecenie z wyjściem tekstowym (wykrywanie, listy).</summary>
    public HelperResult Run(CancellationToken ct, string cmd, params string[] args)
    {
        using var text = new MemoryStream();
        var r = Stream(text, ct, null, TimeSpan.FromMinutes(10), cmd, args);
        return r with { Stdout = Encoding.UTF8.GetString(text.ToArray()) };
    }

    /// <summary>Jak <see cref="Run"/>, a błąd to wyjątek z powodem od pomocnika.</summary>
    public HelperResult Require(CancellationToken ct, string cmd, params string[] args) => Check(Run(ct, cmd, args), cmd);

    /// <summary>Wyjście (dane binarne) prosto do pliku; <paramref name="progress"/> dostaje rozmiar w bajtach.</summary>
    public HelperResult ToFile(string file, CancellationToken ct, Action<long>? progress, string cmd, params string[] args)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var f = new FileStream(file, options);
        return Check(Stream(f, ct, progress, StallLimit, cmd, args), cmd);
    }

    HelperResult Check(HelperResult r, string cmd) =>
        r.Code == 0 ? r
        : r.Why == "pomocnik: brak programu podman" ? throw (IsLocal ? new MissingProgramException("podman") // i18n: bez tłumaczenia
            : new IOException(L.F("Na serwerze {0} nie ma programu podman.", _host)))
        : throw new IOException(r.Code == 255 && r.Why.Length > 0
            ? L.F("Połączenie z serwerem nie działa: {0}", r.Why)
            : L.F("Pomocnik kopii ({0}) zakończył się kodem {1}", cmd, r.Code) + (r.Why.Length > 0 ? ": " + r.Why : ""));

    HelperResult Stream(Stream output, CancellationToken ct, Action<long>? progress, TimeSpan stall, string cmd, string[] args)
    {
        var (exe, list, input) = Command(cmd, args);
        return Pipe(exe, list, input, output, ct, progress, stall);
    }

    static HelperResult Pipe(string exe, List<string> list, string? input, Stream output, CancellationToken ct, Action<long>? progress, TimeSpan stall)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in list) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi) ?? throw new IOException(exe); }
        catch (System.ComponentModel.Win32Exception) { throw new MissingProgramException(exe); }
        using (p)
        using (ct.Register(() => Kill(p)))
        {
            var error = p.StandardError.ReadToEndAsync();
            var send = Task.Run(() =>
            {
                try
                {
                    if (input != null)
                    {
                        var bytes = Encoding.UTF8.GetBytes(input);
                        p.StandardInput.BaseStream.Write(bytes);
                    }
                    p.StandardInput.Close();
                }
                catch (IOException) { } // pomocnik skończył wcześniej - powód jest w kodzie i na stderr
            });
            long total = 0, last = Environment.TickCount64, reported = 0;
            bool stalled = false;
            using var watch = new Timer(_ =>
            {
                if (Environment.TickCount64 - Interlocked.Read(ref last) <= stall.TotalMilliseconds) return;
                stalled = true;
                Kill(p);
            }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            try
            {
                var buffer = new byte[1 << 16];
                var source = p.StandardOutput.BaseStream;
                int n;
                while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, n);
                    total += n;
                    Interlocked.Exchange(ref last, Environment.TickCount64);
                    if (progress != null && Environment.TickCount64 - reported > 500)
                    {
                        reported = Environment.TickCount64;
                        progress(total);
                    }
                }
            }
            catch
            {
                Kill(p); // np. brak miejsca na dysku: nikt już nie czyta wyjścia
                throw;
            }
            p.WaitForExit();
            send.Wait(CancellationToken.None);
            var err = error.GetAwaiter().GetResult();
            ct.ThrowIfCancellationRequested();
            if (stalled) throw new TimeoutException(L.F("{0}: przekroczony czas", "pomocnik-kopii"));
            progress?.Invoke(total);
            return new HelperResult(p.ExitCode, "", err);
        }
    }

    static void Kill(Process p)
    {
        try { p.Kill(true); } catch { }
    }
}
