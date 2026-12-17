# Plan: faza 1.4 – udostępnianie folderów w sieci lokalnej

Stan: zaplanowane 2026-12-17, start po wydaniu 1.3.0. Gałąź `feat/v1.4` od `main` po scaleniu 1.3.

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

0. **Próba (konsola, bez UI):** serwer FTPS na .NET 8 ([FubarDev.FtpServer](https://www.nuget.org/packages/FubarDev.FtpServer) 3.1.2 z 2021 – licencja, TLS, tryb pasywny, polskie znaki, wyjście poza folder); klienci: nasz, FileZilla, Mint. Serwer HTTPS: własny na `TcpListener` + `SslStream` (bez `HttpListener` – na Windows wymaga rezerwacji adresu przez administratora) albo Kestrel (rozmiar programu) – decyzja po próbie. Kod QR: biblioteka MIT albo własny generator. Wynik: wybór bibliotek.
1. **Core:** model `SharedFolder` w configu (bez haseł), menedżer serwerów (start / stop / stan / dziennik), filtr sieci lokalnej, certyfikat, adresy IP komputera, wspólna logika okna.
2. **FTPS:** UI na obu systemach (okno, sekcja w pasku, menu folderu, zapora). Testy właściciela.
3. **SMB:** Windows `New-SmbShare` / `Remove-SmbShare` przez UAC, uprawnienia udziału, profil sieci, „Udostępnianie plików i drukarek”; Linux `net usershare`, wykrycie braków (samba, grupa) z instrukcją. Testy właściciela.
4. **HTTPS:** strona (lista, pobieranie, pobieranie folderu jako zip, opcjonalnie wysyłanie przy zapisie), logowanie, kod QR, wygląd na telefonie. Testy właściciela (telefon, telewizor).
5. Pomoc, README, tłumaczenia, wydanie 1.4.0.
