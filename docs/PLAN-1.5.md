# Plan: faza 1.5 – archiwa, miniatury, WebDAV, wyszukiwanie, skróty, udostępnianie

Gałąź `feat/v1.5`, wersja 1.5.0, jedno wydanie na końcu (po drodze `v1.5.0-experimental.N`).
Android równolegle na `feat/android` (osobna sesja, `docs/HANDOFF-android.md`) – nie w tym planie.

## Zakres (decyzja właściciela 2026-12-17)

1. Archiwa jak foldery.
2. Widok miniatur.
3. Szukanie w treści plików i szukanie duplikatów.
4. Skróty w stylu Total Commandera (opcja).
5. WebDAV – klient (nowy rodzaj hosta).
6. WebDAV – serwer (w udostępnianiu HTTPS: folder jako dysk sieciowy).
7. Udostępnianie: „skrzynka” (tylko wysyłanie), jednorazowy link z terminem, telewizor.

Poza zakresem (backlog): zaległe testy z 1.2, konto GitHub dla agenta, podpis instalatora (SignPath).

## Kroki (jedna seria, po każdym: build obu systemów, testy, HANDOFF, commit lokalny)

0. **Próby w konsoli poza repo** (jak krok 0 w 1.4): SharpCompress (odczyt zip / 7z / rar / tar.gz / tar.xz / tar.bz2, zapis zip i tar.gz, zip z hasłem), mały serwer WebDAV na Kestrelu kontra „Mapuj dysk sieciowy” w Windows (certyfikat z tego komputera, limit 50 MB klienta WebClient) i `davs://` w gvfs (WSL), miniatury: Windows `IShellItemImageFactory`, Linux bufor `~/.cache/thumbnails` (freedesktop) i własne dla obrazów.
1. **Archiwa** – Core: odczyt archiwum jako drzewa (SharpCompress), ścieżka `C:\a\b.zip\folder\plik` (jak w Total Commanderze), wypakowanie do folderu tymczasowego przy otwieraniu pliku, kopiowanie / przeciąganie z archiwum = wypakowanie (z postępem i konfliktami jak zwykłe kopiowanie), „Spakuj…” i „Wypakuj tutaj / do folderu…” w menu. Oba systemy.
2. **Miniatury** – przełącznik widoku lista / miniatury w nagłówku panelu, rozmiar suwakiem i Ctrl+kółko, zapamiętany dla folderu (jak sortowanie). Miniatury w tle z pamięcią podręczną.
3. **Szukanie w treści** – w istniejącym wyszukiwaniu opcja „w treści” (podfoldery, tylko pliki tekstowe, limit rozmiaru, pomijanie binarnych). **Duplikaty** – okno jak analiza zajętości: rozmiar → skrót początku → pełny SHA-256, grupy, zaznaczanie według reguły, usuwanie do Kosza.
4. **Skróty Total Commandera** – opcja w „Ustawieniach programu”: F3 podgląd, F4 edycja, F5 kopiuj do drugiego panelu, F6 przenieś, Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń; odświeżanie wtedy Ctrl+R.
5. **Klient WebDAV** – sposób połączenia hosta `https://` / `davs://` (Nextcloud, Synology, Hetzner…): przeglądanie, kopiowanie, edycja, synchronizacja – jak SFTP / FTPS (`IRemote`). Certyfikat potwierdzany odciskiem jak przy FTPS.
6. **Serwer WebDAV** – w udostępnieniu HTTPS (ten sam port, hasło, prawa, blokada adresu). Okno szczegółów: adres do „Mapuj dysk sieciowy” / `davs://` i instrukcja; po stronie Explorer3000 na innym komputerze – „Podłącz jako dysk” (zaufanie certyfikatowi po odcisku).
7. **Skrzynka, link, telewizor** – rodzaj dostępu „tylko wysyłanie” na stronie HTTPS; jednorazowy link do pliku / folderu z terminem i limitem pobrań (prawy klik → „Udostępnij link…”); logowanie telewizora krótkim kodem.
8. **Pomoc, README, testy, wydanie testowe** – pomoc i tłumaczenia, README PL / EN, testy w konsoli (archiwa, WebDAV klient ↔ serwer, link, skrzynka), paczka testów na Minta, `v1.5.0-experimental.1` na „ok”.

## Decyzje (właściciel 2026-12-17: D2 zmienione, reszta według rekomendacji)

- **D2 (decyzja): „Spakuj…” zip i tar.gz na obu systemach; do tego integracja z 7-Zip na obu systemach** (gdy zainstalowany: Windows `7z.exe` z Program Files / PATH, Linux `7z` / `7zz` z pakietu `7zip` / `p7zip-full`): tworzenie 7z i wypakowywanie formatów, których SharpCompress nie czyta. Bez 7-Zip pozycje 7z są ukryte albo z podpowiedzią instalacji.
- Pozostałe D1, D3-D15 - jak rekomendacja poniżej.

### Rekomendacje (przyjęte)

- **D1. Edycja archiwów:** tylko odczyt + wypakowanie + tworzenie nowych (rekomendacja), czy także dodawanie / usuwanie plików wewnątrz istniejącego archiwum (zip; 7z i rar i tak tylko do odczytu).
- **D2. Formaty „Spakuj…”:** zip na obu systemach, tar.gz dodatkowo na Linuksie (rekomendacja); 7z wymagałby osobnego programu 7-Zip.
- **D3. Archiwa na serwerze (SFTP / WebDAV):** wejście pobiera archiwum do folderu tymczasowego (rekomendacja: tak, z pytaniem powyżej 200 MB).
- **D4. Biblioteka archiwów:** SharpCompress (MIT, zip / 7z / rar / tar / gz / xz / bz2) – rekomendacja.
- **D5. Miniatury – domyślny widok:** lista wszędzie, miniatury włączane ręcznie i zapamiętywane dla folderu (rekomendacja); alternatywa: miniatury automatycznie w folderach, gdzie większość to zdjęcia.
- **D6. Miniatury na serwerach:** domyślnie wyłączone (pobieranie każdego pliku), włączane ręcznie dla folderu (rekomendacja).
- **D7. Duplikaty – reguła zaznaczania:** zostaw najstarszy (oryginał), zaznacz kopie (rekomendacja); do wyboru też „zostaw najnowszy” i „zostaw w wybranym folderze”. Usuwanie tylko do Kosza.
- **D8. Szukanie w treści – zasięg:** dyski lokalne i udziały sieciowe; serwery (SFTP / FTP / WebDAV) bez szukania w treści (rekomendacja – wymagałoby pobrania wszystkiego).
- **D9. Skróty Total Commandera:** domyślnie wyłączone (rekomendacja). „Drugi panel” przy więcej niż dwóch panelach = ostatnio aktywny inny panel (rekomendacja).
- **D10. Klient WebDAV – implementacja:** własna na HttpClient (PROPFIND / GET / PUT / MOVE / COPY / DELETE / MKCOL; bez nowej zależności) – rekomendacja.
- **D11. Serwer WebDAV – zapis:** według praw udostępnienia (tylko odczyt / zapis), gość nigdy nie zapisuje, blokady plików (LOCK) udawane, jak robią to proste serwery – rekomendacja.
- **D12. Skrzynka:** tylko strona HTTPS (i WebDAV bez listowania) – FTPS bez zmian (rekomendacja). Wysłane pliki nie nadpisują istniejących (dopisek „(2)”).
- **D13. Jednorazowy link:** domyślnie ważny 24 h, limit pobrań 1, do wyboru 1 h / 24 h / 7 dni i bez limitu; działa bez hasła (sekret jest w linku), tylko w sieci lokalnej, lista aktywnych linków z „Unieważnij” (rekomendacja).
- **D14. Telewizor:** logowanie 6-cyfrowym kodem pokazywanym w oknie szczegółów (ważny 10 minut, jednorazowy) zamiast wpisywania hasła pilotem (rekomendacja).
- **D15. Wydania testowe:** jedno `experimental` po całej serii (zgodnie z prośbą: „wszystkie kroki w jednej serii”) – rekomendacja; alternatywa: experimental po każdym kroku.

### Decyzje po serii (właściciel 2026-12-17, wszystkie poza D21 i D24 według rekomendacji)

- **D16. Klient WebDAV po zwykłym HTTP z Basic:** dopuszczony tylko dla adresów w sieci lokalnej (192.168.x, 10.x, 172.16-31.x, 169.254.x, *.local, nazwa bez kropki), z ostrzeżeniem jak przy zwykłym FTP; adresy z internetu - dalej odmowa.
- **D17. Duplikaty i pliki ukryte:** w oknie duplikatów pole „Uwzględnij pliki ukryte”, domyślnie wyłączone, niezależne od „Pokaż ukryte”.
- **D18. Twarde dowiązania (Windows):** rozpoznawane po identyfikatorze pliku NTFS; kilka nazw tego samego pliku = jeden plik, nie duplikat.
- **D19. Szukanie „W treści plików”:** na żywo od 3 znaków, po pauzie ok. 0,8 s; Enter startuje od razu.
- **D20. Skrzynka:** tylko z hasłem (bez zmian).
- **D21 (decyzja, nie rekomendacja): sekret jednorazowego linku w magazynie haseł** (Menedżer poświadczeń / Secret Service, a przy haśle głównym zaszyfrowana baza) - link da się skopiować także po ponownym uruchomieniu. W config dalej tylko skrót.
- **D22. Certyfikat dla dysku WebDAV na Windows:** bez zmian w certyfikacie (ma nazwę komputera i nazwa.local); adres i instrukcja dla Windows zawsze z nazwą komputera, nie z IP.
- **D23. Limit 50 MB klienta WebDAV w Windows:** opis w oknie szczegółów + podpowiedź: na Windows lepiej dodać udostępnienie jako host WebDAV w Explorer3000 (bez limitu) albo użyć FTPS / SMB.
- **D24 (decyzja, nie rekomendacja): „Podłącz jako dysk” w 1.5** - z menu hosta WebDAV: Linux `gio mount davs://`, Windows dysk sieciowy (WebClient) po zaufaniu certyfikatowi (okno systemu).

## Wyniki kroku 0 (2026-12-17)

### Archiwa: SharpCompress 1.0.0 – bierzemy
- `ArchiveFactory` (dostęp swobodny): zip (także ZipCrypto i AES-256 z hasłem), 7z (solid, z hasłem i szyfrowanymi nagłówkami), tar, rar (odczyt). Polskie nazwy OK.
- tar.gz / tar.xz / tar.bz2: `ArchiveFactory` widzi tylko warstwę gzip (jeden wpis) albo nie rozpoznaje xz / bz2 – trzeba `ReaderFactory` (strumieniowo, wszystkie trzy działają). Listowanie = jedno przejście; wypakowanie pliku = przejście do niego.
- Zapis: zip (Deflate) i tar.gz przez `WriterFactory` z UTF-8 – oba czytane z powrotem poprawnie.
- 7-Zip: Windows `C:\Program Files\7-Zip\7z.exe` jest u właściciela; WSL bez 7z (do testów: pakiet `7zip` / `p7zip-full`).

### Podział pracy (właściciel: „możesz odpalić tyle agentów ile chcesz”)
- Agent „webdav-klient” (worktree): krok 5.
- Agent „udostepnianie” (worktree): kroki 6 i 7 (serwer WebDAV, skrzynka, link, telewizor).
- Agent „duplikaty” (worktree): krok 3 (szukanie w treści i duplikaty).
- Sesja główna: kroki 1, 2, 4 (archiwa, miniatury, skróty – te same pliki paneli), potem scalenie gałęzi agentów i krok 8.

## Seria 2: CachyOS (decyzje właściciela 2026-12-19)

Właściciel przeszedł na CachyOS (KDE Plasma 6) - Linux ma pierwszeństwo. Źródła: briefy w `~/OD_MASTERA` (kopie zapasowe, panel skryptów w terminalu, SFTP przez system, lista z testów na CachyOS). **Wszystko wchodzi do 1.5** (gałąź `feat/v1.5`, wydanie 1.5.0 na końcu, po drodze `experimental.N`).

### Kroki
0. **Testy w repo** - `tests/Explorer3000.Core.Tests` (xUnit, w CI). Testy silników z 1.4 / 1.5 były w scratchpadzie poza repo i przepadły.
A. **Poprawki z testów na CachyOS** (Linux, część też Windows): strzałka „Dalej” (oba systemy, przycisk myszy „wstecz/dalej”, Alt+→); podwolumeny btrfs nie jako dyski, ikony punktów montowania; uruchamianie AppImage / programów / skryptów z listy (bit wykonywania, ELF, `#!`); wypakowanie tar.gz / tar.zst (bez dwukrotnego kopiowania przez `/tmp`, bity wykonywania, dowiązania, zapas `bsdtar`); „Edytuj” (domyślny edytor tekstu) i edytor dla rozszerzeń; kolumna uprawnień z właścicielem / grupą i sortowaniem; motyw kursora z KDE; Super+E w KDE; panel skryptów (terminal z pauzą i kodem wyjścia, argumenty, okno odłączone od programu, „Zatrzymaj”).
B. **„Ten komputer” jak w Windows i Chmura:** wszystkie partycje (`lsblk`), montowanie `udisksctl`, **na stałe = wpis w fstab przez pkexec** (D25); Chmura: **lista `rclone listremotes`, klik = `rclone mount --daemon` do `~/Chmura/<nazwa>`** (D26), foldery bisync jako skróty.
C. **Kopie zapasowe (MVP z briefu, rozbudowa `SyncJob`, bez nowego formatu):** tożsamość celu (znacznik `.explorer3000-target` + UUID / punkt montowania; zakaz tworzenia korzenia celu), bezpiecznik usunięć (%), podgląd obowiązkowy przed pierwszym przebiegiem z harmonogramu, retencja wersji 7/4/6 i rozmiar, weryfikacja SHA-256 (próbka / pełna), „ostatni sukces” i stan „nieaktualna” z powiadomieniem, status „wstrzymano (zabezpieczenie)”, dysk zewnętrzny (udisks2), okno „Wersje” z przywracaniem, wpis do `journalctl --user`.
D. **sshfs „Podłącz jako dysk” dla hostów SFTP i Taildrop** (D27 do decyzji: źródło zaufanego klucza hosta).
E. **Kopie - etap 2:** cel chmurowy rclone (`crypt`), migawka btrfs jako źródło, send/receive, VM libvirt, haki przed / po.

### Decyzje
- **D25:** montowanie na stałe przez wpis w `/etc/fstab` (UUID, `nofail,x-systemd.automount`), podgląd wiersza, kopia fstab, pkexec.
- **D26:** rclone - lista zdalnych + montowanie na klik.
- **D27 (potwierdzone 2026-12-19):** sshfs - profile z `~/.ssh/config` przez systemowy `known_hosts`, hosty z bazy programu przez zapamiętany odcisk wpisany do prywatnego `known_hosts` (zawsze `StrictHostKeyChecking=yes`).
- **D28:** dysk kopii wewnątrz PC: btrfs w LUKS (odblokowanie systemowe; program nie zna hasła). Dysk zewnętrzny na kopie: dziś NTFS (właściciel może zmienić) - kopia na NTFS nie zachowuje praw Uniksa i dowiązań, program ma to pokazać w podglądzie.
- **D29:** lista źródeł Rumiana - właściciel ustawi ręcznie (bez gotowego zestawu w programie).
- **D30:** cel chmurowy: zamontowane dyski rclone to zwykłe foldery celu (bez osobnej obsługi); restic jako opcja w etapie E.
- **D31:** istniejące timery systemowe (`etc-backup`, `rclone-*`) pokazywane w osobnej kategorii, tylko podgląd (stan, ostatni przebieg, dziennik) - bez przejmowania.

### Krok E - decyzje (właściciel 2026-12-19)
- **D32 - chmura, oba sposoby do wyboru w zadaniu:** (a) zamontowany folder rclone jako zwykły cel (jak D30); (b) **remote rclone jako cel** (`rclone:<remote>:<ścieżka>`, program woła rclone: `lsjson`, `copyto`, `deletefile`, `moveto` do archiwum zmian; limity `--tpslimit` / `--checkers` w zadaniu, domyślnie 4 / 3; środowisko - np. `RCLONE_PASSWORD_COMMAND` - przekazywane dalej). Zadanie „wrażliwe” przyjmuje tylko remote typu `crypt` (w obu sposobach: dla montowania sprawdzane źródło montowania).
- **D33 - operacje roota:** wąski pomocnik ze stałą listą operacji (utwórz / usuń migawkę tylko do odczytu, `btrfs send` / `receive` do celów z listy) + akcja polkit instalowana raz (pakiet albo skrypt do przejrzenia); reguła polkit dla użytkownika, żeby harmonogram działał bez hasła. Pomocnik sam sprawdza argumenty, bez powłoki z danymi użytkownika.
- **D34 - restic w 1.5:** repozytorium restic jako rodzaj celu: `init`, `backup --json`, `snapshots --json`, `forget --prune` według retencji zadania (7/4/6), `check`, przywracanie; hasło repo w Secret Service / Menedżerze poświadczeń, w zadaniu tylko nazwa klucza.
- **D35 - polecenia przed i po kopii:** skrypt / program „przed” i „po” (argumenty bez powłoki, limit czasu); błąd albo przekroczony czas „przed” = przebieg wstrzymany, „po” dostaje wynik w zmiennej środowiskowej i uruchamia się zawsze, gdy „przed” się udało.
- **D36 - libvirt:** kopia dysków VM (qcow2 / raw, z zachowaniem rzadkości) i `virsh dumpxml`, tylko przy wyłączonej VM (`virsh domstate` = `shut off`), `qemu:///system` albo `qemu:///session`; raport Markdown wszystkich zadań.

### Krok E - kolejność (po każdym: testy, HANDOFF, commit lokalny)
1. **E1** polecenia przed / po (Core, oba systemy). - zrobione.
2. **E2** raport zadań do Markdown. - zrobione.
3. **E3** remote rclone jako cel (`RcloneSide`) + „wrażliwe” → tylko `crypt`, oba sposoby w oknie zadania. - zrobione.
4. **E4** pomocnik roota + polkit (Linux) - pliki do instalacji, skrypt do przejrzenia. - zrobione.
5. **E5** migawka btrfs jako źródło + wysyłka migawek snappera (`send` przyrostowo / `receive`, retencja). - zrobione.
6. **E6** kopia maszyn libvirt. - zrobione.
7. **E7** restic jako rodzaj celu. - zrobione.
8. **E8** pomoc, README, `experimental.2`. - pomoc i README zrobione; tag `experimental.2` na „ok” właściciela.

Testy w VM: libvirt (`qemu:///session`, bez roota), qemu-img, restic - do doinstalowania skryptem do przejrzenia (`~/OD_MASTERA/vm-testy`).

### Postęp (gałąź `feat/v1.5`, lokalnie)
- **0:** zrobione (projekt testów, krok w CI; odzyskane stare testy silników leżą w `~/OD_MASTERA/odzysk-testow` - do przeniesienia).
- **A:** zrobione poza Super+E w KDE (wymaga `kglobalaccel` - osobno) i sortowaniem kolumn „Uprawnienia” / „Właściciel”. Wypakowanie tar systemowym `tar` nie ma „Cofnij”.
- **B:** zrobione. Niezamontowane partycje w pasku i w „Ten komputer” (klik = `udisksctl mount`, LUKS odblokowywany w terminalu), „Odmontuj”, „Zamontuj na stałe…” (pkexec, stały skrypt z argumentami, kopia fstab, `findmnt --verify`). rclone: wiersz na połączenie, klik montuje (`--vfs-cache-mode full`), „Odłącz” (`fusermount3 -u`, za zgodą `-uz`), foldery bisync z plików stanu w `~/.cache/rclone/bisync`. Bez „montuj przy starcie” dla rclone.
- **C:** w toku (bezpieczniki celu i usunięć).
