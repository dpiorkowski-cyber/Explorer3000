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
