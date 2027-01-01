using System.Net.Sockets;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public class SystemMessagesTests
{
    [Theory]
    [InlineData("Nie udało się odczytać archiwum umowy.zip: Cannot determine compressed stream type. Supported Archive Formats: Zip, Rar, 7Zip, GZip, Tar", "Nie udało się odczytać archiwum umowy.zip: To nie jest archiwum, które program umie otworzyć (zip, 7z, rar, tar, gz), albo plik jest uszkodzony.")]
    [InlineData("Access to the path '/root/a b.txt' is denied.", "Brak uprawnień, ten plik albo folder jest chroniony lub należy do innego użytkownika: /root/a b.txt")]
    [InlineData("Access to the path is denied.", "Brak uprawnień, ten plik albo folder jest chroniony lub należy do innego użytkownika.")]
    [InlineData("Permission denied : '/mnt/dysk/x'", "Brak uprawnień, ten plik albo folder jest chroniony lub należy do innego użytkownika: /mnt/dysk/x")]
    [InlineData("Could not find a part of the path '/tmp/jan's/x'.", "Nie ma takiego folderu: /tmp/jan's/x")]
    [InlineData("Could not find file '/tmp/a.txt'.", "Nie ma takiego pliku: /tmp/a.txt")]
    [InlineData("No space left on device : '/mnt/dysk/film.mkv'", "Na dysku zabrakło miejsca: /mnt/dysk/film.mkv")]
    [InlineData("There is not enough space on the disk. : '/mnt/dysk/film.mkv'", "Na dysku zabrakło miejsca: /mnt/dysk/film.mkv")]
    [InlineData("The process cannot access the file '/tmp/a' because it is being used by another process.", "Plik jest otwarty w innym programie, zamknij go tam i spróbuj ponownie: /tmp/a")]
    [InlineData("The file '/tmp/a' already exists.", "Plik albo folder o tej nazwie już istnieje: /tmp/a")]
    [InlineData("Permission denied (publickey,password).", "Serwer nie przyjął klucza ani hasła.")]
    [InlineData("Connection refused (192.168.1.10:22)", "Serwer odrzucił połączenie, usługa na nim nie działa albo ma inny port: 192.168.1.10:22")]
    [InlineData("Name or service not known (nas.lan:443)", "Nie znaleziono serwera o tej nazwie: nas.lan:443")]
    [InlineData("Response status code does not indicate success: 503 (Service Unavailable).", "Serwer odpowiedział błędem 503.")]
    [InlineData("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.", "Serwer nie odpowiedział na czas.")]
    [InlineData("An error occurred trying to start process 'rsync' with working directory '/home/jan'. No such file or directory", "Nie udało się uruchomić „rsync”: tego programu nie ma w systemie.")]
    [InlineData("a.txt: Input/output error", "a.txt: Błąd odczytu albo zapisu, dysk może być uszkodzony albo odłączony.")]
    [InlineData("Dwa: Permission denied : '/a'\nTrzy: File exists : '/b'", "Dwa: Brak uprawnień, ten plik albo folder jest chroniony lub należy do innego użytkownika: /a\nTrzy: Plik albo folder o tej nazwie już istnieje: /b")]
    [InlineData("Nie ma takiego wpisu", "Nie ma takiego wpisu")]
    public void Explain_SaysItInPlainPolish(string system, string expected) => Assert.Equal(expected, SystemMessages.Explain(system));

    /// <summary>Teksty bierzemy z prawdziwych wyjątków: gdy .NET zmieni treść, test to pokaże.</summary>
    [Fact]
    public void Explain_KnowsWhatDotNetReallySays()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-komunikaty-").FullName;
        try
        {
            var file = Path.Combine(dir, "a.txt");
            File.WriteAllText(file, "a");
            Said(() => File.ReadAllText(Path.Combine(dir, "b.txt")));
            Said(() => File.ReadAllText(Path.Combine(dir, "nie ma", "b.txt")));
            Said(() => Directory.CreateDirectory(file));
            Said(() => File.Open(file, FileMode.CreateNew));
            Said(() => Directory.Delete(dir));
            Said(() => File.WriteAllText(Path.Combine(dir, new string('x', 300)), "a"));
            Said(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("nie-ma-takiego-programu") { UseShellExecute = false }));
            using var closed = new TcpListener(System.Net.IPAddress.Loopback, 0);
            closed.Start();
            var port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
            closed.Stop();
            Said(() => new TcpClient().Connect("127.0.0.1", port));
        }
        finally { Directory.Delete(dir, recursive: true); }

        static void Said(Action action)
        {
            var ex = Assert.ThrowsAny<Exception>(action);
            Assert.NotEqual(ex.Message, SystemMessages.Explain(ex));
        }
    }
}
