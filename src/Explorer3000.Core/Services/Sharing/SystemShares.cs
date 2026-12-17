using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Udział systemowy SMB (Windows: <c>New-SmbShare</c> przez okno administratora; Linux: Samba <c>net usershare</c>).
/// Port 445 należy do systemu, więc to nie jest serwer w procesie: udział działa także po zamknięciu programu,
/// do zatrzymania. Implementację ustawia aplikacja (<see cref="ShareManager.System"/>). Metody wołane poza wątkiem UI.
/// </summary>
public interface ISystemShares
{
    /// <summary>Ograniczenia systemu przy zapisie (np. Windows bez gościa) - komunikat albo null.</summary>
    string? Validate(SharedFolder share);

    /// <summary>Kto i jak się loguje (do okna udostępnienia i szczegółów).</summary>
    string LoginHelp(SharedFolder share);

    /// <summary>Tworzy (albo odtwarza) udział. Błąd = <see cref="ShareException"/> ze zrozumiałym opisem.</summary>
    void Start(SharedFolder share);

    /// <summary>Usuwa udział programu (cudzego o tej samej nazwie nie rusza).</summary>
    void Stop(SharedFolder share);

    /// <summary>Czy udział tego udostępnienia istnieje w systemie (np. z poprzedniego uruchomienia).</summary>
    bool IsActive(SharedFolder share);

    /// <summary>Adresy dla innych komputerów, np. <c>\\PC\Projekty</c>, <c>smb://192.168.1.10/Projekty</c>.</summary>
    IReadOnlyList<string> Addresses(SharedFolder share, IReadOnlyList<LanAddress> lan);
}

/// <summary>Wspólne zasady udziałów SMB (nazwa, opis rozpoznający udziały programu).</summary>
public static class SmbNames
{
    /// <summary>Opis udziału w systemie - po nim program poznaje swoje udziały (cudzych o tej samej nazwie nie usuwa).</summary>
    public static string Comment(SharedFolder s) => "Explorer3000 " + s.Id;

    public static bool IsOurs(string? comment) => comment != null && comment.StartsWith("Explorer3000", StringComparison.Ordinal);

    /// <summary>
    /// Hasło konta Samby zapamiętane przez kreator logowania (Linux) - w magazynie haseł obok haseł udostępnień,
    /// tylko po to, żeby dało się je pokazać i skopiować; Samba trzyma własne.
    /// </summary>
    public static string SambaPasswordTarget(string user) => SharedFolder.SecretPrefix + "samba/" + user;

    /// <summary>Hasło Samby bieżącego konta: cel w magazynie (eksport, hasło główne).</summary>
    public static string CurrentSambaPasswordTarget => SambaPasswordTarget(Environment.UserName);

    /// <summary>Nazwa logowania do udziałów: ustawiona w kreatorze albo nazwa konta.</summary>
    public static string LoginName(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? Environment.UserName : configured.Trim();

    /// <summary>
    /// Nazwa logowania (Samba „username map”): małe litery, cyfry, „.”, „_”, „-”, zaczyna się literą, do 32 znaków.
    /// Null = w porządku.
    /// </summary>
    public static string? LoginNameError(string name, int maxLength = 32)
    {
        if (name.Length == 0) return L.T("Wpisz nazwę logowania.");
        if (name.Length > maxLength || !char.IsAsciiLetterLower(name[0])
            || name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_' or '-')))
            return L.T($"Nazwa logowania: małe litery bez polskich znaków, cyfry, kropka, „_” i „-”, na początku litera, najwyżej {maxLength} znaki.");
        return null;
    }

    /// <summary>Windows: proponowana nazwa osobnego konta do udziałów.</summary>
    public const string DefaultShareAccount = "udzialy";

    /// <summary>Opis osobnego konta w Windows - po nim program poznaje swoje konto (cudzego nie zmienia).</summary>
    public const string ShareAccountDescription = "Explorer3000: konto do udziałów SMB"; // i18n: bez tłumaczenia

    /// <summary>Adresy udziału dla instrukcji: \\IP\nazwa (Windows) i smb://IP/nazwa (Mac, Linux, telefon).</summary>
    public static (string Unc, string Url) ConnectAddresses(string shareName, string? ip)
    {
        var host = ip ?? L.T("adres-komputera");
        return ($@"\\{host}\{shareName}", $"smb://{host}/{Uri.EscapeDataString(shareName)}");
    }

    /// <summary>Jak połączyć się z udziałem z innych urządzeń (koniec kreatora logowania).</summary>
    public static string ConnectInstructions(string shareName, string? ip, string user)
    {
        var (unc, url) = ConnectAddresses(shareName, ip);
        return string.Join("\n\n",
            L.T($"Windows: wpisz {unc} w pasku adresu Eksploratora plików albo Explorer3000. W oknie logowania podaj użytkownika {user} i hasło (zaznacz „Zapamiętaj poświadczenia”)."),
            L.T($"Mac: Finder → Idź → Połącz z serwerem… → {url}, potem „Zarejestrowany użytkownik”."),
            L.T($"Linux i telefon (np. aplikacja plików z obsługą SMB): {url}, użytkownik {user}."));
    }

    /// <summary>Dane logowania do skopiowania i wysłania komuś.</summary>
    public static string CredentialsText(string shareName, string? ip, string user, string password)
    {
        var (unc, url) = ConnectAddresses(shareName, ip);
        return L.T($"Adres: {unc} (Windows) albo {url}\nUżytkownik: {user}\nHasło: {password}");
    }

    /// <summary>Nazwa udziału: bez znaków niedozwolonych w SMB, do 80 znaków.</summary>
    public static string? NameError(string name)
    {
        if (name.Length > 80) return L.T("Nazwa udziału SMB może mieć najwyżej 80 znaków.");
        const string bad = "\\/[]:|<>+=;,*?\"%";
        if (name.Any(c => bad.Contains(c) || char.IsControl(c)) || name.EndsWith('$'))
            return L.T("Nazwa udziału SMB nie może zawierać znaków \\ / [ ] : | < > + = ; , * ? \" % ani kończyć się na $.");
        return null;
    }
}
