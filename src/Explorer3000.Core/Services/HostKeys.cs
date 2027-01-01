using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Ścieżki kluczy SSH hosta osobno na każdym komputerze. Wspólne ustawienia przenoszą ścieżkę, a nie sam klucz, więc host
/// z drugiego komputera wskazuje czasem plik, którego tu nie ma. Kto wskaże własny klucz, nie psuje przez to hosta tam:
/// w <see cref="HostEntry.SharedKeys"/> zostaje wspólna ścieżka, a <see cref="HostEntry.KeyPath"/> jest zawsze tą, której używa ten komputer.
/// </summary>
public static class HostKeys
{
    const string OfHost = "host";

    /// <summary>Czy wspólne ustawienia są włączone; bez nich ścieżka i tak nigdzie nie idzie.</summary>
    public static bool Sharing(AppConfig config) => !string.IsNullOrWhiteSpace(config.SharedSettings.Folder);

    /// <summary>Ten komputer ma własne ścieżki kluczy tego hosta.</summary>
    public static bool OwnHere(HostEntry h) => h.SharedKeys != null;

    /// <summary>Zmieniona ścieżka zastępuje klucz, którego na tym komputerze nie ma: zwykle host przyszedł z drugiego komputera.</summary>
    public static bool ReplacesMissing(HostEntry now, HostEntry before)
    {
        var after = Paths(now);
        return Paths(before).Any(old => !File.Exists(old.Value) && !Same(after.GetValueOrDefault(old.Key), old.Value));
    }

    /// <summary>Ptaszek „tylko na tym komputerze”: wspólna zostaje ścieżka sprzed zmiany. Bez ptaszka obecna ścieżka idzie na wszystkie komputery.</summary>
    /// <param name="before">Host sprzed zmiany; null = nowy.</param>
    public static void SetOwn(HostEntry h, bool own, HostEntry? before)
    {
        if (!own) h.SharedKeys = null;
        else h.SharedKeys ??= before == null ? new() : Paths(before);
    }

    /// <summary>Zmiana klucza poza oknem hosta (okno sposobu połączenia, instalacja klucza na serwerach): o ptaszka nikt nie pytał. True = zostaje tylko tutaj.</summary>
    public static bool KeepOwn(HostEntry now, HostEntry before, bool sharing)
    {
        if (!sharing || OwnHere(now) || !ReplacesMissing(now, before)) return false;
        SetOwn(now, true, before);
        return true;
    }

    /// <summary>Pod polem klucza, gdy ptaszek jest włączony: co zostaje na innych komputerach.</summary>
    public static string SharedNote(HostEntry h, HostEntry? before) =>
        (h.SharedKeys ?? (before == null ? new() : Paths(before))).GetValueOrDefault(OfHost) is { } path
            ? L.T($"Na innych komputerach zostaje klucz: {path}")
            : L.T("Na innych komputerach ten host zostaje bez wskazanego klucza.");

    /// <summary>Podpis ptaszka, wyjaśnienie i powód, dla którego jest szary: te same w Linuksie i Windows.</summary>
    public static string OwnLabel => L.T("Ta ścieżka klucza tylko na tym komputerze");

    public static string OwnHint => L.T("Włącz, gdy klucz leży na każdym komputerze gdzie indziej albo każdy ma swój. Bez tego ścieżka idzie na wszystkie komputery ze wspólnymi ustawieniami.");

    public static string NoSharing => L.T("Teraz i tak zostaje tylko tutaj. Wybór pojawi się po włączeniu „Wspólnych ustawień” (menu ⚙), które przenoszą hosty między komputerami.");

    /// <summary>Komunikat po <see cref="KeepOwn"/>.</summary>
    public static string KeptOwn => L.T("Nowa ścieżka klucza zostaje tylko na tym komputerze, bo poprzedniego klucza tu nie ma. Zmienisz to w oknie hosta.");

    /// <summary>Host w postaci dla innych komputerów: ze wspólnymi ścieżkami. Zmienia przekazaną kopię.</summary>
    internal static void ToShared(HostEntry h)
    {
        if (h.SharedKeys is not { } shared) return;
        Put(h, shared);
        h.SharedKeys = null;
    }

    /// <summary>Host ze wspólnych ustawień zastępuje <paramref name="mine"/>: własne ścieżki tego komputera zostają, a nowe wspólne są zapamiętane obok.</summary>
    internal static void KeepMine(HostEntry incoming, HostEntry mine)
    {
        if (!OwnHere(mine)) return;
        var shared = Paths(incoming);
        var here = Paths(mine);
        // Sposób połączenia dodany na drugim komputerze: własnej ścieżki tu jeszcze nie ma, więc działa ta stamtąd.
        foreach (var m in incoming.Methods)
            if (mine.Methods.All(x => x.Id != m.Id) && shared.TryGetValue(m.Id, out var path)) here[m.Id] = path;
        Put(incoming, here);
        incoming.SharedKeys = shared;
    }

    /// <summary>Sposób połączenia przeciągnięty do innego hosta zabiera swoją wspólną ścieżkę klucza.</summary>
    internal static void Moved(HostEntry from, HostEntry to, HostMethod m)
    {
        if (string.IsNullOrWhiteSpace(m.KeyPath) || (from.SharedKeys == null && to.SharedKeys == null)) return;
        string? path = m.KeyPath;
        if (from.SharedKeys != null) from.SharedKeys.Remove(m.Id, out path);
        to.SharedKeys ??= Paths(to);
        to.SharedKeys.Remove(m.Id);
        if (path != null) to.SharedKeys[m.Id] = path;
    }

    /// <summary>Kopia hosta: sposoby połączenia mają nowe identyfikatory.</summary>
    internal static void Renamed(HostEntry copy, IReadOnlyDictionary<string, string> newIds)
    {
        if (copy.SharedKeys is { } old) copy.SharedKeys = old.ToDictionary(p => newIds.GetValueOrDefault(p.Key, p.Key), p => p.Value);
    }

    static Dictionary<string, string> Paths(HostEntry h)
    {
        var paths = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(h.KeyPath)) paths[OfHost] = h.KeyPath.Trim();
        foreach (var m in h.Methods)
            if (!string.IsNullOrWhiteSpace(m.KeyPath)) paths[m.Id] = m.KeyPath.Trim();
        return paths;
    }

    static void Put(HostEntry h, IReadOnlyDictionary<string, string> paths)
    {
        h.KeyPath = paths.GetValueOrDefault(OfHost);
        foreach (var m in h.Methods)
        {
            m.KeyPath = paths.GetValueOrDefault(m.Id);
            if (m.Connection is { } c) c.KeyPath = c.Auth is RemoteAuth.Key or RemoteAuth.Auto ? h.KeyFor(m) : null; // jak HostEdit.Prepare
        }
    }

    static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.Ordinal);
}
