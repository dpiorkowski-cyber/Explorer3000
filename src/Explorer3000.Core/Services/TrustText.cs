namespace Explorer3000.Services;

/// <summary>Teksty okna „Czy to na pewno Twój serwer?”, te same w obu systemach.</summary>
public static class TrustText
{
    public static string Server(HostKeyQuestion q) =>
        L.T($"Łączysz się z {q.Where} pierwszy raz, więc program nie ma jak tego sprawdzić. Gdy zaufasz, zapamięta serwer i zapyta tylko wtedy, gdy coś się zmieni.");

    public static string ServerHelp(HostKeyQuestion q) =>
        L.T("Zaloguj się na serwer inną drogą (np. przy jego klawiaturze) i wpisz tam:") + "\nssh-keygen -lf /etc/ssh/" + KeyFile(q.Algorithm) + "\n" +
        L.T($"Odcisk ma być taki sam jak tutaj (rodzaj klucza: {q.Algorithm}).") + "\n\n" +
        (q.KnownHostsFile != null ? L.T($"Po zaufaniu klucz trafi do programu i do pliku {q.KnownHostsFile}, więc terminal też go rozpozna.")
            : L.T("Po zaufaniu klucz trafi do programu."));

    /// <summary>Plik, w którym serwer OpenSSH trzyma klucz tego rodzaju.</summary>
    static string KeyFile(string algorithm) => algorithm.Contains("ed25519", StringComparison.Ordinal) ? "ssh_host_ed25519_key.pub"
        : algorithm.Contains("ecdsa", StringComparison.Ordinal) ? "ssh_host_ecdsa_key.pub" : "ssh_host_rsa_key.pub";

    public static string Certificate(CertificateQuestion q) =>
        L.T($"Łączysz się z {q.Connection.Host}:{q.Connection.Port} pierwszy raz, a system nie potrafi potwierdzić, czyj to serwer. Gdy zaufasz, program zapamięta certyfikat i zablokuje połączenie, gdyby ktoś podstawił inny.");

    public static string CertificateProblem(CertificateQuestion q) => L.T($"Dlaczego pyta: {q.Problem}.");

    public static string CertificateHelp(CertificateQuestion q) =>
        L.T("Zaloguj się na serwer i wpisz tam (w TrueNAS odcisk jest w Credentials → Certificates):") + "\nopenssl x509 -noout -fingerprint -sha256 -in certyfikat.pem\n" +
        L.T("Odcisk ma być taki sam jak tutaj.") + "\n\n" +
        L.T($"Certyfikat wystawiono dla: {q.Subject}\nWystawca: {q.Issuer}\nWażny: {q.NotBefore:d} - {q.NotAfter:d}");

    public static string GioHelp(GioQuestion q) =>
        L.T("Zaloguj się na serwer i wpisz tam (w TrueNAS odcisk jest w Credentials → Certificates):") + "\nopenssl x509 -noout -fingerprint -sha1 -in certyfikat.pem\n" +
        L.T("Odcisk ma być taki sam jak tutaj.") + "\n\n" + L.T("Pytanie systemu (gio):") + "\n" + q.Message.Replace("\t", "    ");
}
