using System.Diagnostics;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Wynik polecenia. Kod wyjścia jest pewny zawsze, tekst tylko przy <paramref name="Complete"/>.</summary>
/// <param name="Complete">
/// Czy oba strumienie doczytano do końca. False: <paramref name="Output"/> i <paramref name="Error"/> mogą być puste
/// albo urwane w dowolnym miejscu, także przy kodzie 0 (np. wyjście trzyma proces w tle).
/// </param>
public sealed record CapturedProcess(int ExitCode, string Output, string Error, bool Complete)
{
    /// <summary>Kod 0 i całe wyjście: dopiero wtedy pusty tekst znaczy „nic nie ma”, a nie „nie wiadomo”.</summary>
    public bool Succeeded => Complete && ExitCode == 0;
}

/// <summary>
/// Krótkie polecenie z przechwyconym wyjściem. Oba strumienie czytane naraz (pełny bufor błędów nie zakleszczy),
/// limit czasu z zabiciem procesu, a proces w tle, który odziedziczył wyjście, nie trzyma nas po końcu polecenia
/// (wynik jest wtedy oznaczony jako niepełny).
/// </summary>
public static class ProcessCapture
{
    /// <summary>Tyle czekamy na resztę wyjścia po końcu polecenia.</summary>
    static readonly TimeSpan Drain = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Null: nie uruchomił się albo przekroczył <paramref name="timeout"/> (wtedy zabity). Kto coś zapisuje lub usuwa
    /// na podstawie wyjścia, sprawdza <see cref="CapturedProcess.Complete"/> albo woła <see cref="Require"/>.
    /// </summary>
    public static CapturedProcess? Run(string program, IEnumerable<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? environment = null)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            foreach (var (name, value) in environment ?? new Dictionary<string, string>()) psi.Environment[name] = value;
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = new StreamCopy(p.StandardOutput);
            var error = new StreamCopy(p.StandardError);
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            var drain = Stopwatch.StartNew();
            bool complete = output.WaitForEnd(Drain) & error.WaitForEnd(Drain - drain.Elapsed);
            return new CapturedProcess(p.ExitCode, output.Text, error.Text, complete);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Wyjście polecenia, od którego zależy późniejszy zapis: wyjątek, gdy polecenie się nie uruchomiło, nie skończyło
    /// na czas, zwróciło błąd albo nie oddało całego wyjścia. Pusty wynik znaczy tu naprawdę pusty.
    /// </summary>
    public static string Require(string program, IEnumerable<string> args, TimeSpan timeout, IReadOnlyDictionary<string, string>? environment = null)
    {
        var result = Run(program, args, timeout, environment);
        if (result is { Succeeded: true }) return result.Output;
        var name = Path.GetFileName(program);
        throw new InvalidOperationException(
            result == null ? L.T($"Polecenie {name} nie uruchomiło się albo nie skończyło na czas.")
            : !result.Complete ? L.T($"Nie udało się odczytać całego wyniku polecenia {name}.")
            : L.T($"Polecenie {name} zakończyło się błędem (kod {result.ExitCode}).") + (result.Error.Trim() is { Length: > 0 } why ? "\n" + why : ""));
    }

    /// <summary>
    /// Strumień czytany na własnym wątku. Odczyt przez pulę (<c>ReadAsync</c>) przy zajętej puli nie zaczyna się na czas:
    /// polecenie już się skończyło, a wynik był pusty.
    /// </summary>
    sealed class StreamCopy
    {
        readonly StringBuilder _text = new();
        readonly Thread _thread;
        bool _ended;

        public StreamCopy(StreamReader reader)
        {
            _thread = new Thread(() => Read(reader)) { IsBackground = true, Name = "ProcessCapture" };
            _thread.Start();
        }

        public string Text { get { lock (_text) return _text.ToString(); } }

        /// <summary>Czy w tym czasie strumień doszedł do końca (przerwany błędem to nie koniec).</summary>
        public bool WaitForEnd(TimeSpan timeout) => _thread.Join(timeout > TimeSpan.Zero ? timeout : TimeSpan.Zero) && _ended;

        void Read(StreamReader reader)
        {
            var buffer = new char[4096];
            try
            {
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                    lock (_text) _text.Append(buffer, 0, read);
                _ended = true;
            }
            catch { } // strumień zamknięty razem z procesem
        }
    }
}
