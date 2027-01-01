using System.Diagnostics;

namespace Explorer3000.Services;

/// <summary>
/// Wpisy zadań w crontabie użytkownika. <c>crontab</c> zapisuje zawsze całą tabelę, razem z cudzymi wpisami, więc każda
/// zmiana wymaga pełnego odczytu: gdy się nie uda, wyjątek i żadnego zapisu.
/// </summary>
public static class CronTable
{
    /// <summary>Koniec wiersza zadania; po nim jego identyfikator.</summary>
    public const string Marker = "# explorer3000-sync:";

    /// <summary>Czy wiersz należy do tego zadania.</summary>
    public static bool IsJob(string line, string jobId) => line.TrimEnd().EndsWith(Marker + jobId, StringComparison.Ordinal);

    /// <summary>Wiersze z wyniku <c>crontab -l</c> (uruchomionego z LC_ALL=C). Brak crontaba to pusta lista, błąd to wyjątek.</summary>
    public static List<string> Lines(CapturedProcess listed)
    {
        // Najpierw to: urwany wynik wygląda jak krótsza (albo pusta) tabela, a zapis usunąłby resztę wpisów.
        if (!listed.Complete)
            throw new InvalidOperationException(L.T("Nie udało się odczytać całego crontaba. Wpisy zostają bez zmian."));
        var (exitCode, output, error) = (listed.ExitCode, listed.Output, listed.Error);
        if (exitCode != 0)
        {
            // Brak crontaba to nie błąd (cronie, Vixie: „no crontab for …”; busybox: „No such file or directory”).
            // Kody 126 i 127: samo polecenie nie ruszyło (np. brak biblioteki, też „No such file”).
            if (exitCode is not (126 or 127) && output.Length == 0 &&
                (error.Contains("no crontab", StringComparison.OrdinalIgnoreCase) || error.Contains("No such file", StringComparison.OrdinalIgnoreCase)))
                return new();
            throw new InvalidOperationException("crontab -l: " + (error.Trim().Length > 0 ? error.Trim() : exitCode.ToString()));
        }
        var lines = output.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    public static List<string> Read(string program = "crontab") =>
        Lines(ProcessCapture.Run(program, ["-l"], TimeSpan.FromSeconds(10), new Dictionary<string, string> { ["LC_ALL"] = "C" })
              ?? throw new InvalidOperationException(L.T("Nie udało się odczytać ani zapisać terminów, bo nie uruchomił się program crontab. Sprawdź, czy pakiet cron jest zainstalowany.")));

    /// <summary>Wpisy zadania na nowo, jednym zapisem: dawne znikają, <paramref name="entries"/> trafiają na koniec.</summary>
    public static void SetJob(string jobId, IEnumerable<string> entries, string program = "crontab")
    {
        var lines = Read(program);
        lines.RemoveAll(l => IsJob(l, jobId));
        lines.AddRange(entries);
        Write(lines, program);
    }

    /// <summary>Usuwa wpisy zadania; bez takich wpisów niczego nie zapisuje.</summary>
    public static void RemoveJob(string jobId, string program = "crontab")
    {
        var lines = Read(program);
        if (lines.RemoveAll(l => IsJob(l, jobId)) > 0) Write(lines, program);
    }

    /// <summary>Usuwa wpisy zadań, których identyfikator wskaże <paramref name="orphan"/>. Cudzych wierszy nie rusza.</summary>
    public static void RemoveJobs(Func<string, bool> orphan, string program = "crontab")
    {
        var lines = Read(program);
        int removed = lines.RemoveAll(l =>
        {
            int at = l.LastIndexOf(Marker, StringComparison.Ordinal);
            return at >= 0 && orphan(l[(at + Marker.Length)..].Trim());
        });
        if (removed > 0) Write(lines, program);
    }

    /// <summary>Prywatne: zapis bez udanego <see cref="Read"/> zgubiłby cudze wpisy.</summary>
    static void Write(List<string> lines, string program)
    {
        if (lines.Count == 0)
        {
            // Nic nie zostało - bez pustego crontaba. Liczy się kod wyjścia, nie tekst.
            var removed = ProcessCapture.Run(program, ["-r"], TimeSpan.FromSeconds(15))
                          ?? throw new InvalidOperationException(L.T("Nie udało się odczytać ani zapisać terminów, bo nie uruchomił się program crontab. Sprawdź, czy pakiet cron jest zainstalowany."));
            if (removed.ExitCode != 0) throw new InvalidOperationException("crontab: " + removed.Error.Trim());
            return;
        }
        var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się odczytać ani zapisać terminów, bo nie uruchomił się program crontab. Sprawdź, czy pakiet cron jest zainstalowany."));
        bool whole = false;
        try
        {
            p.StandardInput.Write(string.Join("\n", lines) + "\n");
            p.StandardInput.Close();
            whole = true;
        }
        catch (IOException) { } // crontab skończył, zanim przeczytał całość: powód jest w kodzie wyjścia i na stderr
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit(10_000);
        if (p.ExitCode != 0 || !whole)
            throw new InvalidOperationException("crontab: " + (err.Trim().Length > 0 ? err.Trim() : p.ExitCode.ToString()));
    }
}
