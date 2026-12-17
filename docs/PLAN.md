# Plan: faza 1.4 – udostępnianie folderów w sieci lokalnej

Stan (2026-12-17): kroki 0-5 zrobione przez agenta na gałęzi `feat/v1.4`; czekają testy ręczne właściciela (Windows i Mint, telefon, telewizor), potem wydanie 1.4.0. Szczegóły i lista testów: `HANDOFF.md`.

## Cel

Z poziomu Explorer3000 udostępnić folder innym urządzeniom w sieci lokalnej: komputerom (FTPS, SMB) i telefonom / telewizorom (strona HTTPS w przeglądarce). Prosto, bezpiecznie domyślnie, na Windows i Linuksie.

## Decyzje właściciela (2026-12-17)

1. Protokoły i kolejność: **FTPS → SMB → HTTPS (przeglądarka)**.
2. **SFTP pomijamy** (brak sprawdzonego serwera SSH do wbudowania w .NET, systemowy OpenSSH Server to usługa z uprawnieniami administratora; mała korzyść, duże ryzyko).
3. Wbudowane serwery (FTPS, HTTPS) działają **tylko, gdy działa Explorer3000** (w trybie pracy w tle też, z ikoną przy zegarze). Zamknięcie programu je zatrzymuje. Udziały SMB są systemowe i działają do zatrzymania.
4. **Strona HTTPS dla telefonów i telewizorów** wchodzi do fazy.

## Jak działa poszczególny protokół

| | Sposób | Windows | Linux |
|---|---|---|---|
| FTPS | wbudowany serwer w procesie (biblioteka .NET, do potwierdzenia w kroku 0) | bez administratora; reguła zapory raz, z pytaniem o administratora | bez roota; przy aktywnym `ufw` gotowa komenda |
| SMB | udostępnianie systemowe (port 445 należy do systemu), jak w Nemo | `New-SmbShare` z oknem UAC; logowanie kontem Windows tego komputera | `net usershare` bez roota (pakiet `samba`, grupa `sambashare`) |
| HTTPS | wbudowany prosty serwer: lista plików, pobieranie, opcjonalnie wysyłanie | jak FTPS | jak FTPS |

## Dla użytkownika

- Prawy klik na folderze → **„Udostępnij w sieci…”**, albo „+” w nowej sekcji paska bocznego **„Udostępnione”**.
- Okno udostępnienia: protokół, **tylko odczyt** (domyślnie) albo odczyt i zapis, logowanie (użytkownik + losowe mocne hasło w Menedżerze poświadczeń / pęku kluczy, albo gość tylko do odczytu), port (FTPS domyślnie 2121), „uruchamiaj razem z Explorer3000” (domyślnie wyłączone).
- Po starcie: gotowe adresy z przyciskiem kopiowania (`ftps://192.168.1.10:2121`, `\\PC\Projekty`, `https://192.168.1.10:8443`), odcisk certyfikatu do porównania, dla HTTPS **kod QR** do zeskanowania telefonem.
- Sekcja „Udostępnione”: lista z kropką stanu, włącz / wyłącz, liczba połączonych; menu: dziennik połączeń, zatrzymaj, edytuj, usuń.
- Nasz klient (Hosty) łączy się z tym od razu – także sposób na testy Mint ↔ Windows.

## Bezpieczeństwo (domyślne)

- Nic nie startuje samo bez wyraźnego ustawienia.
- Tylko sieć lokalna: wbudowane serwery odrzucają adresy spoza 192.168/16, 10/8, 172.16/12, link-local, IPv6 ULA. Windows: nie startuje przy profilu sieci „Publiczna” (wyjaśnienie, jak zmienić).
- Domyślnie tylko odczyt; gość nigdy nie zapisuje.
- Brak wyjścia poza folder (`..`, dowiązania, ścieżki bezwzględne – sprawdzane po stronie serwera).
- Opóźnienie po złym haśle, czasowa blokada adresu, dziennik połączeń i nieudanych prób.
- FTPS: TLS obowiązkowy, zwykłe FTP wyłączone. HTTPS: bez zwykłego HTTP.
- Certyfikat samopodpisany generowany raz (.NET `CertificateRequest`), klucz chroniony (DPAPI / plik 600). Przeglądarka telefonu pokaże ostrzeżenie o certyfikacie – okno wyjaśnia, że to normalne, i pokazuje odcisk.
- HTTPS: logowanie hasłem albo jednorazowym kluczem z kodu QR (losowy, ważny do zatrzymania udostępnienia); sesja w ciasteczku `Secure; HttpOnly; SameSite=Strict`.
- Zapora: Windows – reguła dla programu tylko w profilu „Prywatna”; Linux – komenda `ufw` do skopiowania.

## Kroki

0. **Próba (konsola, bez UI) – zrobione, wyniki niżej, kod w `docs/krok0-ftps/`:** serwer FTPS na .NET 8 ([FubarDev.FtpServer](https://www.nuget.org/packages/FubarDev.FtpServer) 3.1.2 z 2021 – licencja, TLS, tryb pasywny, polskie znaki, wyjście poza folder); klienci: nasz, FileZilla, Mint. Serwer HTTPS: własny na `TcpListener` + `SslStream` (bez `HttpListener` – na Windows wymaga rezerwacji adresu przez administratora) albo Kestrel (rozmiar programu) – decyzja po próbie. Kod QR: biblioteka MIT albo własny generator. Wynik: wybór bibliotek.
1. **Core – zrobione:** wyniki kroku 0 przenieść do Core (`JailFs`, `TlsGuard` z testami), model `SharedFolder` w configu (bez haseł), menedżer serwerów (start / stop / stan / dziennik), filtr sieci lokalnej, certyfikat, adresy IP komputera, wspólna logika okna.
2. **FTPS – zrobione:** UI na obu systemach (okno, sekcja w pasku, menu folderu, zapora). Testy właściciela.
3. **SMB – zrobione:** Windows `New-SmbShare` / `Remove-SmbShare` przez UAC, uprawnienia udziału, profil sieci, „Udostępnianie plików i drukarek”; Linux `net usershare`, wykrycie braków (samba, grupa) z instrukcją. Testy właściciela.
4. **HTTPS – zrobione (Kestrel, QRCoder):** strona (lista, pobieranie, pobieranie folderu jako zip, opcjonalnie wysyłanie przy zapisie), logowanie, kod QR, wygląd na telefonie. Testy właściciela (telefon, telewizor).
5. Pomoc, README, tłumaczenia – zrobione; wydanie 1.4.0 po testach właściciela.

## Wyniki kroku 0 (2026-12-17, Windows, próba w konsoli poza repo)

Kod próby: [docs/krok0-ftps/](krok0-ftps/) (`dotnet run -- speed` – trzy przebiegi: bez nakładek, z nakładkami, tylko odczyt; `dotnet run -- serve` – sam serwer na 40 s dla innych klientów). Nie jest częścią rozwiązania (.sln) ani CI.

### FTPS: FubarDev.FtpServer 3.1.2 – bierzemy, z dwiema własnymi nakładkami

- Licencja **MIT** (nuspec). Ostatnie wydanie 2021, ale działa na .NET 8 bez zmian. Pakiety: `FubarDev.FtpServer`, `FubarDev.FtpServer.FileSystem.DotNet` (+ `Microsoft.Extensions.DependencyInjection`, `Logging`).
- Ma: jawne FTPS (`AUTH TLS`, `PROT P`), niejawne FTPS (`AuthTlsOptions.ImplicitFtps`), zakres portów pasywnych (`SimplePasvOptions`), własne logowanie (`IMembershipProvider`), UTF-8.
- **Dziury w samej bibliotece, potwierdzone próbą:**
  1. Bez TLS wpuszcza logowanie i przesyłanie danych bez szyfrowania (nie ma opcji „TLS obowiązkowy”).
  2. **Wyjście poza folder:** ścieżki `C:`, `C:\`, `/C:\` pokazują katalog roboczy programu (składanie ścieżki z nazwą zawierającą dysk). `..`, `%2e%2e`, ścieżki bezwzględne, `\\host\c$` są blokowane poprawnie.
- **Nasze nakładki (gotowe w próbie):**
  - `TlsGuard` (`IFtpCommandMiddleware`): bez `AUTH TLS` odpowiada 530 na USER/PASS, bez `PROT P` 521 na LIST/NLST/MLSD/RETR/STOR/STOU/APPE.
  - `JailFs` (`IUnixFileSystem` nad `DotNetFileSystem`, przez własną `IFileSystemClassFactory`): odrzuca nazwy z `/ \ : \0`, `.` i `..`, sprawdza, czy pełna ścieżka zostaje w folderze, ukrywa dowiązania i junction, w trybie tylko do odczytu blokuje wszystkie zapisy (wysyłanie, usuwanie, tworzenie folderu, zmiana nazwy, zmiana daty).
- Wynik z nakładkami: **0 błędów** w 30 sprawdzeniach na przebieg (złe hasło, bez TLS, dane bez szyfrowania, polskie nazwy w liście / pobieraniu / wysyłaniu / zmianie nazwy, 13 prób ucieczki po plikach, 8 po listach, tylko odczyt). Bez nakładek: 5 błędów.
- Klienci: FluentFTP (nasz) i `curl` z Windows (`--ssl-reqd`): lista, polskie nazwy, wysyłanie OK, bez TLS 530. **FileZilla i Mint – przy testach właściciela w kroku 2.**
- Szybkość lokalnie przez TLS: ok. 200–350 MB/s wysyłanie, ok. 300 MB/s pobieranie (sieć będzie wąskim gardłem).
- Uwaga do kroku 2: certyfikat na Windows musi być załadowany z PFX (`X509KeyStorageFlags.Exportable`), inaczej `SslStream` nie ma klucza.

### HTTPS: Kestrel

- Kestrel (`FrameworkReference Microsoft.AspNetCore.App`, `WebApplication.CreateSlimBuilder`): **+27,5 MB** do pojedynczego pliku (64,4 → 91,9 MB w pustym programie; Explorer3000 dziś 153 MB, czyli ok. +18%). WPF nie pozwala przycinać, więc tego nie zmniejszymy.
- Działa bez administratora (w przeciwieństwie do `HttpListener`), HTTPS z naszym certyfikatem, UTF-8, **zakresy (206 Partial Content)** – przewijanie filmów na telewizorze za darmo (`Results.File(..., enableRangeProcessing: true)`).
- Własny serwer na `TcpListener` + `SslStream` nie dokłada nic (64,4 MB), ale parser HTTP, zakresy, keep-alive i wysyłanie plików (multipart) pisane ręcznie to większe ryzyko błędów bezpieczeństwa niż 27 MB. **Rekomendacja: Kestrel.**

### Kod QR: QRCoder 1.9.0

- Licencja **MIT**, **+0,7 MB**. `PngByteQRCode` i `SvgQRCode` nie używają System.Drawing, więc działa też na Linuksie. Adres z kluczem (`https://192.168.1.23:8443/?k=…`) to kod 37×37, czytelny.

### Decyzje właściciela po kroku 0 (2026-12-17)

1. HTTPS: **Kestrel** (+27,5 MB).
2. Zapora Windows: **reguła w instalatorze** (tylko profil „Prywatna”, dla portów programu, usuwana przy odinstalowaniu). Instalator 1.4 dodaje ją też przy aktualizacji ze starszej wersji (aktualizacja to pełna instalacja); starsze wersje nie mają udostępniania, więc reguły nie potrzebują. Zapas w programie: przy starcie udostępniania sprawdza, czy reguła jest; jeśli nie (wersja przenośna, ktoś ją usunął), proponuje „Dodaj regułę zapory” z oknem UAC; odmowa nie blokuje startu, tylko okno ostrzega, że inne urządzenia mogą się nie połączyć. Linux: przy aktywnym `ufw` gotowa komenda do skopiowania.
3. (krok 1) Hasła udostępnień i hasło certyfikatu **tam, gdzie hasła hostów**: przy haśle głównym w zaszyfrowanej bazie. Start przy zablokowanej bazie pyta o odblokowanie (autostart raz dla wszystkich); „uruchamiaj razem z programem” zostaje ustawieniem każdego udostępnienia. **Eksport bazy hostów ma objąć udostępnienia** (definicje i hasła), żeby był pełny - razem z oknem udostępniania.