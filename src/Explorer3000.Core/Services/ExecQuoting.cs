namespace Explorer3000.Services;

/// <summary>Ścieżka programu w plikach, z których coś go potem uruchamia: każdy format ma własne cytowanie.</summary>
public static class ExecQuoting
{
    /// <summary>Znaki, przy których argument trzeba ująć w cudzysłów (specyfikacja Desktop Entry).</summary>
    const string Reserved = " \t\"'\\><~|&;$*?#()`";

    static string OneArgument(string path)
    {
        if (path.Any(char.IsControl)) throw new InvalidOperationException(L.T("Nieprawidłowa ścieżka programu."));
        if (path.Length > 0 && path.IndexOfAny(Reserved.ToCharArray()) < 0) return path;
        return "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$").Replace("`", "\\`") + "\"";
    }

    /// <summary>Składnia powłoki: skróty gsettings (GLib) i pliki usług D-Bus.</summary>
    public static string Shell(string path) => OneArgument(path);

    /// <summary>Argument w polu Exec pliku .desktop: najpierw cudzysłów, potem „\” na poziomie napisu i „%%”.</summary>
    public static string DesktopExec(string path) => OneArgument(path).Replace("\\", "\\\\").Replace("%", "%%");

    /// <summary>Polecenie w crontabie: apostrofy dla powłoki, „\%” dla crona (goły „%” to koniec polecenia).</summary>
    public static string Cron(string path)
    {
        if (path.Any(char.IsControl)) throw new InvalidOperationException(L.T("Nieprawidłowa ścieżka programu."));
        return SshCommand.ShellQuote(path).Replace("%", "\\%");
    }

    /// <summary>Program w ExecStart usługi systemd: cudzysłów, „%%” (specyfikatory); „$” w nazwie programu zostaje.</summary>
    public static string Systemd(string path)
    {
        if (path.Any(char.IsControl)) throw new InvalidOperationException(L.T("Nieprawidłowa ścieżka programu."));
        return "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%") + "\"";
    }

    /// <summary>Tekst w jednej linii pliku (Name=, Description=): nazwa z nową linią dopisałaby własne klucze.</summary>
    public static string OneLine(string text) => new(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
}
