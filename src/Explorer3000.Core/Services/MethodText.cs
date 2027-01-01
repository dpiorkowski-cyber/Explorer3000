using System.IO;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Co okno sposobu połączenia mówi obok „Więcej”: wartości, które program przyjmie, gdy nic tam nie zmienisz.</summary>
public static class MethodText
{
    /// <summary>Np. „port 22 · logowanie automatyczne · folder domowy · klucze z ~/.ssh”.</summary>
    /// <param name="port">0 = ten rodzaj nie używa portu.</param>
    /// <param name="keyFile">Klucz wpisany w sposobie, <paramref name="hostKey"/>: klucz hosta.</param>
    public static string Files(RemoteProtocol protocol, string name, int port, RemoteAuth auth, string startPath, string keyFile, string? hostKey)
    {
        var parts = Common(name, port);
        parts.Add(auth switch
        {
            RemoteAuth.Auto => L.T("logowanie automatyczne"),
            RemoteAuth.Agent => L.T("logowanie agentem SSH"),
            RemoteAuth.Key => L.T("logowanie kluczem"),
            RemoteAuth.Anonymous => L.T("logowanie anonimowe"),
            _ => L.T("logowanie hasłem"),
        });
        var start = startPath.Trim();
        parts.Add(start.Length > 0 ? L.T($"folder {start}") : RemoteConnection.IsWebDav(protocol) ? L.T("główny folder serwera") : L.T("folder domowy"));
        if (protocol == RemoteProtocol.Sftp && auth is RemoteAuth.Auto or RemoteAuth.Key)
            parts.Add(Key(keyFile.Trim().Length > 0 ? keyFile.Trim() : hostKey) ?? (auth == RemoteAuth.Auto ? L.T("klucze z ~/.ssh") : L.T("brak pliku klucza")));
        return string.Join(" · ", parts);
    }

    public static string Ssh(string name, int port, bool password, string? hostKey)
    {
        var parts = Common(name, port);
        parts.Add(password ? L.T("logowanie hasłem") : L.T("logowanie automatyczne"));
        if (!password) parts.Add(Key(hostKey) ?? L.T("klucze z ~/.ssh"));
        return string.Join(" · ", parts);
    }

    static string? Key(string? path) => string.IsNullOrWhiteSpace(path) ? null : L.T($"klucz {Path.GetFileName(path)}");

    /// <summary>Pozostałe rodzaje: własna nazwa i port, a przy własnym programie jego nazwa.</summary>
    /// <param name="program">Null = rodzaj bez wpisywanego programu, pusty = trzeba go podać.</param>
    public static string Other(string name, int port, string? program = null)
    {
        var parts = Common(name, port);
        if (program != null) parts.Insert(0, program.Trim() is { Length: > 0 } p ? L.T($"program {HostLauncher.ProgramName(p)}") : L.T("podaj program"));
        return parts.Count > 0 ? string.Join(" · ", parts) : L.T("własna nazwa");
    }

    static List<string> Common(string name, int port)
    {
        var parts = new List<string>();
        if (name.Trim() is { Length: > 0 } n) parts.Add(L.T($"nazwa „{n}”"));
        if (port > 0) parts.Add(L.T($"port {port}"));
        return parts;
    }

    /// <summary>Podpowiedź w pustym polu „Użytkownik”.</summary>
    public static string UserHint(HostMethodKind kind, string hostUser) =>
        kind == HostMethodKind.Web ? L.T("niepotrzebny: strona otwiera się w przeglądarce") : hostUser.Trim() is { Length: > 0 } u ? L.T($"{u} (z hosta)") : L.T("w hoście nie podano");
}
