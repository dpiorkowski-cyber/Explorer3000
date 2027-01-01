<p align="center"><img src="Assets/icon-512.png" width="128" alt="Explorer3000"></p>

# Explorer3000

**Polski** | [English](README.md)

Eksplorator plików dla Windows i Linuxa zbudowany wokół **obszarów roboczych**. Każdy obszar to zakładka na górnym pasku z własnym układem paneli, np. „Pobrane | Do wrzucenia | Backup” obok siebie. Jedno kliknięcie przełącza cały zestaw folderów. Nie ma drzewa po lewej, nie ma okienek otwierających się raz w karcie, a raz w nowym oknie.

Do tego panel ulubionych plików i skryptów oraz wbudowana synchronizacja folderów (lustrzana, obustronna, scalanie, uaktualnij) z harmonogramem, czyli prosty zamiennik FreeFileSync z importem jego zadań.

![Explorer3000: miniatury zdjęć, lista plików i archiwum otwarte jak folder](docs/images/screenshot.png)

## Funkcje

- **Obszary robocze na pasku zakładek.** Każdy obszar pamięta, gdzie byłeś w każdym panelu, także po zamknięciu aplikacji. Przycisk ⌂ wraca do folderu domowego panelu.
- **12 szablonów układu** (1 panel, 2/3/4/6 kolumn, 2 rzędy, 2x2, 3x2, 2x3, 3x3, 1 duży + 2, 2 + 1 duży) wybieranych z miniaturek albo skrótem Ctrl+Shift+← / →. Granice paneli przesuwasz myszką. Przy zmianie na mniejszy układ odłożone panele wracają ze swoimi folderami, gdy układ znów się powiększy.
- **Pasek boczny:** zwijane sekcje Ten komputer (z dyskami, także pendrive'ami po podłączeniu), folder użytkownika (AppData, Pobrane, Pulpit, Dokumenty, Obrazy, Muzyka, Wideo), **Chmura** (OneDrive, Google Drive, iCloud, Proton Drive), **Sieć** (zmapowane dyski i udziały `\\serwer\udział`, „+” mapuje dysk), **Hosty** i **Przypięte**. Kliknięcie otwiera folder w aktywnym panelu. Pliki można upuszczać prosto na foldery z paska. Folder przypinasz prawym klikiem albo przeciągając go na sekcję „Przypięte”, a kolejność zmieniasz przeciąganiem. Przypięte, ulubione i zadania synchronizacji układasz w **grupy i podgrupy** (przeciąganie, „Przenieś do grupy ▸”, zwiń / rozwiń wszystkie).
- **Hosty:** zapisane serwery z kilkoma sposobami połączenia: pliki przez **SFTP, FTPS, FTP i WebDAV** (Nextcloud, Synology, Hetzner Storage Box; przeglądanie jak zwykły folder, kopiowanie w obie strony z postępem i przerywaniem, edycja plików z odesłaniem na serwer), **terminal SSH** (Windows Terminal / terminal pulpitu), pulpit zdalny **RDP**, **VNC**, strona **WWW** i własne programy (np. PuTTY, WinSCP, Remmina). Import z `~/.ssh/config`, PuTTY i Remminy. **SFTP loguje się jak ssh i Dolphin**: domyślne logowanie „Automatycznie” czyta `~/.ssh/config` (wpisany alias, np. `moj-serwer`, uzupełnia adres, port, użytkownika i klucz), bierze klucze z **agenta SSH** (`SSH_AUTH_SOCK`, np. `ssh-agent.socket` z systemd albo KWallet; klucz z hasłem bez pytania), potem klucze z `~/.ssh`, a na końcu hasło konta. Do wyboru też samo „Agent SSH”, „Klucz z pliku” (hasło do klucza pytane przy połączeniu, zapisywane tylko na życzenie w pęku kluczy) i „Hasło”. Klucz serwera sprawdzany w `~/.ssh/known_hosts` (ten sam co w terminalu): nieznany trzeba potwierdzić odciskiem SHA256 i trafia wtedy do `known_hosts`, zmieniony pokazuje ostrzeżenie ze starym i nowym odciskiem i wymaga wyraźnej zgody. Certyfikat FTPS potwierdza się przy pierwszym połączeniu. Okno **Klucze SSH**: nowy klucz ed25519, import, instalacja klucza na wielu serwerach naraz. Hasła tylko w Menedżerze poświadczeń Windows / pęku kluczy (Secret Service), a opcjonalnie w bazie hostów zaszyfrowanej **hasłem głównym** (z blokadą po bezczynności, eksportem i szyfrowanymi kopiami). Połączenie ustawione na zły protokół dla portu (np. FTPS na porcie SFTP) jest rozpoznawane, zanim pójdzie jakiekolwiek hasło, z poprawką „Zmień na SFTP i połącz”; „Wykryj” w oknie sposobu połączenia sam ustawia protokół. Działają też serwery FTPS, które wymagają wznowienia sesji TLS na połączeniu danych (np. FileZilla Server): program sam przełącza się dla nich na GnuTLS. Pasek stanu pokazuje, na jakie konto się zalogowano, a panele serwera odświeżają się same (co 30 s przy aktywnym oknie i po każdej synchronizacji).
- **Udostępnianie folderów w sieci lokalnej** (prawy klik na folderze → „Udostępnij w sieci…”, sekcja **Udostępnione** na pasku bocznym): **FTPS** dla komputerów (FileZilla, WinSCP, Explorer3000, menedżer plików Linuksa), **SMB** jako udział systemowy (Windows: `New-SmbShare` z oknem administratora, logowanie kontem Windows albo **osobnym kontem do udziałów** zakładanym jednym kliknięciem, z podglądem blokady konta i „Odblokuj”; Linux: Samba `net usershare` bez roota, jak w Nemo, z kreatorem logowania i własną nazwą logowania zamiast nazwy konta) i **strona HTTPS dla telefonów i telewizorów** z **kodem QR** (skan loguje telefon bez wpisywania hasła; filmy z przewijaniem, zdjęcia, folder jako zip, wysyłanie plików, sortowanie po nazwie, dacie i rozmiarze; na telewizorze zamiast hasła jednorazowy **6-cyfrowy kod** ważny 10 minut). To samo udostępnienie HTTPS da się podłączyć jak **dysk sieciowy WebDAV** (`davs://` na Linuksie, „Mapuj dysk sieciowy” na Windows po zaufaniu certyfikatowi tego komputera). Folder **tylko do wysyłania** („skrzynka”): inni wrzucają pliki, ale nie widzą zawartości. **Jednorazowe linki** do pliku albo folderu (prawy klik → „Udostępnij link…”): ważne 1 godzinę, 24 godziny albo 7 dni, jedno pobranie albo bez limitu, z kodem QR. Bezpiecznie domyślnie: tylko sieć lokalna, tylko szyfrowane połączenia (certyfikat tego komputera z odciskiem do porównania), domyślnie tylko odczyt, gość nigdy nie zapisuje, losowe hasło w magazynie haseł, blokada adresu po 5 złych hasłach, dziennik połączeń. FTPS i HTTPS działają, dopóki działa program (opcjonalnie start razem z nim); udziały SMB do zatrzymania. Zapora: reguła dla sieci prywatnych w instalatorze Windows, na Linuksie gotowa komenda `ufw` albo `firewall-cmd`.
- **Archiwa jak foldery:** zip, 7z, rar, tar, tar.gz, tar.xz i tar.bz2 otwierają się w panelu jak folder (z 7-Zip także iso, cab, wim i inne), także z hasłem i archiwum w archiwum. Tylko do odczytu: kopiowanie i przeciąganie z archiwum wypakowuje pliki. „Spakuj…” do zip, tar.gz albo (z 7-Zip) 7z, na wszystkich rdzeniach, z wyborem kompresji i z hasłem (AES-256, przez 7-Zip), oraz „Wypakuj do folderu”. Pakowanie i wypakowywanie idą w oknie operacji, tak jak kopiowanie, a filmy i zdjęcia trafiają do archiwum bez zbędnej kompresji. Skróty do innych plików (dowiązania symboliczne) można dodać jednym zaznaczeniem.
- **Widok miniatur** (przycisk w nagłówku panelu, zapamiętany dla folderu): siatka ze zdjęciami, PDF-ami i filmami, rozmiar 64-256 px suwakiem albo Ctrl+kółkiem. Na serwerze miniatury obrazów na życzenie dla folderu.
- **Ulubione pliki** (gwiazdka przy prawej krawędzi górnego paska, Ctrl+Shift+B): zwijany panel po prawej ze skryptami i dokumentami otwieranymi jednym kliknięciem. Plik dodajesz prawym klikiem (Dodaj do ulubionych), skrótem Ctrl+D albo przeciągając go na panel. Domyślnie to tylko link do oryginału. Z opcją „Zachowaj kopię” aplikacja trzyma kopię w `Ulubione` w folderze konfiguracji, odświeża ją po zmianie pliku i otwiera ją, gdy oryginał zniknie (znaczek „kopia”). Skrypty (`.bat`, `.cmd`, `.ps1`, a na Linuxie pliki wykonywalne z `#!`) uruchamiają się w oknie konsoli, które zostaje otwarte. Programy uruchamiają się bez niego. Można to zmienić dla każdego pliku.
- **Synchronizacja folderów** (dolna, zwijana część panelu ulubionych, oddzielona przesuwaną belką): uproszczony FreeFileSync. Zadanie to jedna lub więcej par folderów i rodzaj: **lustrzana** (prawy folder staje się kopią lewego), **obustronna** (zmiany i usunięcia z obu stron, przy zmianie po obu stronach wygrywa nowszy), **scalanie** (brakujące pliki w obie strony, wygrywa nowszy, nic nie jest usuwane) albo **uaktualnij** (tylko nowe i nowsze pliki, nic nie jest usuwane). Każda strona pary może być **folderem na serwerze** (SFTP, FTPS, FTP z Hostów), we wszystkich rodzajach: pliki usuwane i nadpisywane na serwerze trafiają tam do `.explorer3000-kosz/<data>/` w folderze pary (czyszczony po 30 dniach), więc na serwerze nic nie znika na dobre. Foldery wybierasz we własnym oknie Explorer3000 (ten sam pasek boczny, serwery, szukanie, nowy folder), a ⇄ zamienia lewy folder z prawym. Kliknięcie w zadanie otwiera edycję, a ▶ pokazuje podgląd (ile skopiuje, nadpisze i usunie) i synchronizuje z postępem. Kolejność zmieniasz przeciąganiem. Usunięte i nadpisane pliki trafiają do Kosza (na Windows przy wyłączonym Koszu dysku albo pliku większym niż jego limit znikają na stałe: podgląd mówi, ile ich jest). Wykluczenia i filtr **„uwzględnij”** (np. tylko `*.jpg`) w składni FreeFileSync. Zamiast Kosza można włączyć **wersjonowanie**: usunięte i nadpisane pliki trafiają do folderu wersji z datą w nazwie (domyślnie `.explorer3000-wersje` w folderze pary, czyszczony po zadanej liczbie dni; we wskazanym folderze każde zadanie ma własny podfolder). Prawy klik na folderze → **Dodaj do synchronizacji** tworzy kopię do domyślnego katalogu (dwa takie katalogi ustawiasz w „Więcej” w nagłówku sekcji). „+” → **Importuj z FreeFileSync** przenosi istniejące zadania (`.ffs_gui`, `.ffs_batch`). Opcjonalny **harmonogram** z dowolną liczbą terminów (codziennie, co tydzień, co X godzin / minut, przy logowaniu) dopisuje zadanie do Harmonogramu zadań Windows (folder `\Explorer3000\`) albo do timerów systemd użytkownika / autostartu na Linuksie; termin przegapiony przy wyłączonym komputerze wykona się raz po włączeniu. Wtedy uruchamia się bez okna (`Explorer3000 --sync <id>`), a o błędach informuje powiadomieniem; para z serwerem używa zapamiętanego hasła, a bez niego jest wstrzymywana z wyjaśnieniem. Zadania z harmonogramu uruchamiają zawsze zainstalowany program (nowsza wersja testowa przejmuje je, dopóki jest nowsza). Zabezpieczenia: para jest pomijana, gdy folder źródłowy nie istnieje albo jedna strona jest nagle pusta (np. odłączony dysk). Jeśli pusta strona jest zamierzona, okno podglądu ma przycisk „Synchronizuj mimo to”, a harmonogram zawsze taką parę pomija. Folder z wykluczoną zawartością nie jest usuwany w całości. Gdy kosz systemu odmówi (np. dysk bez prawa zapisu w katalogu głównym), usunięte i nadpisane pliki trafiają do `.explorer3000-kosz/<data>/` w folderze pary (czyszczony po 30 dniach). Na pendrive'ach FAT/exFAT różnica czasu o pełną godzinę (zmiana czasu, inna strefa) nie jest zmianą. **Panel synchronizacji** (w „Więcej”) pokazuje zadania z harmonogramem, ostatni wynik i najbliższe uruchomienie, z „Synchronizuj zaznaczone”.
- **Podgląd, postęp i historia synchronizacji:** podgląd zmian to lista jak w eksploratorze, z podsumowaniem zwykłymi zdaniami, filtrem (kopiowanie, aktualizacja, usuwanie, konflikty) i sortowaniem. Postęp pokazuje dane i elementy osobno, z wykresami prędkości, czasem do końca oraz ścieżkami „Z:” i „Do:”. Duże pliki kopiują się z pominięciem pamięci podręcznej systemu, więc kopia na wolny dysk USB idzie równo i nie przycina komputera. Okno synchronizacji nie blokuje programu. Po zakończeniu „Pokaż raport” daje podsumowanie, a pełny raport z dziennikiem zdarzeń otwiera się w Markdownie. „Więcej” w nagłówku sekcji otwiera **historię synchronizacji**: wszystkie uruchomienia (także z harmonogramu) ze statusem, czasem, liczbą plików i rozmiarem, z sortowaniem i odnośnikami do podsumowania i raportu, filtrami okresu (dzisiaj, 7 dni, 30 dni) i wyniku (udane, nieudane) oraz stronami po 100 wierszy.
- **Kopie zapasowe:** okno zadania synchronizacji ma listę **Zadanie**: synchronizacja folderów albo kopia – **repozytorium restic** (Windows i Linux), **migawki btrfs (snapper)** i **maszyna wirtualna libvirt** (Linux). Kopie używają tego samego harmonogramu, historii, raportu i **poleceń przed i po** (program z argumentami i limitem czasu; błąd „przed” wstrzymuje przebieg, „po” dostaje wynik w `E3K_RESULT`; hasła podawaj przez plik albo zmienną środowiska, nie w argumentach). Stare kopie: 7 dziennych / 4 tygodniowe / 6 miesięcznych. restic: hasło repozytorium w magazynie haseł systemu, do restic przez zmienną środowiska, brak repozytorium = utworzenie, „Przywróć z kopii…” w menu zadania. btrfs: najnowsza migawka snappera trafia na dysk kopii (`btrfs send` / `receive`, przyrostowo), a zadanie folderowe może **czytać źródło z migawki btrfs** (spójna kopia z jednej chwili). Operacje na migawkach robi mały **pomocnik roota** z akcją polkit, instalowany świadomie: `sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user <login> --source / --target <folder>` (skrypt do przejrzenia; działa tylko w miejscach z `/etc/explorer3000/root-helper.conf`). libvirt: kopiowana jest tylko wyłączona maszyna (XML, dyski plikowe z zachowaniem dziur, NVRAM). Folder pary może być też **remote rclone** (`rclone:nazwa:ścieżka`, ☁ przy polu) bez montowania; zadania z **danymi wrażliwymi** idą do chmury tylko przez remote `crypt`. **Raport zadań** w Panelu synchronizacji: wszystkie zadania z ustawieniami i ostatnim wynikiem (`zadania.md`).
- **Pomoc** (⚙ → Pomoc): opis najważniejszych funkcji i skróty klawiszowe.
- **Ten komputer:** widok dysków z wolnym miejscem i paskiem zajętości. „Folder wyżej” z `C:\` prowadzi właśnie tutaj.
- **Lista ze szczegółami:** foldery na górze, domyślnie najnowsze pliki pierwsze. Kliknięcie w nagłówek zmienia sortowanie i zapamiętuje je dla tego folderu we wszystkich panelach. Domyślne sortowanie pozostałych folderów wybierasz przyciskiem ⇅ na górnym pasku.
- **Przeciąganie między panelami:** w obrębie jednego dysku albo jednego serwera przenosi (**Ctrl = kopiuj**, **Ctrl+Shift = utwórz skrót**), na inny dysk, udział sieciowy albo serwer kopiuje (**Shift = przenieś**), jak w Eksploratorze Windows. Przy kursorze widać etykietę „Przenieś do: …” / „Kopiuj do: …”. Upuszczenie na folder z listy wrzuca do tego folderu. Działa też z Explorerem i innymi programami.
- **Konflikty nazw w jednym oknie** dla całej operacji: Zastąp / Pomiń / Zachowaj oba / **Zastąp tylko starsze**. Przy przeciąganiu folderu do istniejącego folderu zawartość jest scalana.
- **Okno postępu kopiowania i przenoszenia** jak przy synchronizacji: dane i elementy z prędkością, czasem do końca, plikiem „Z / Do” i „Przerwij” (przerwany plik nie zostaje ucięty, zastępowany zostaje nietknięty). Kiedy się pokazuje (od X MB albo N plików, zawsze, nigdy) i czy zamyka się samo - ⚙ → Ustawienia programu → Okna i menu → Okno postępu kopiowania.
- **Cofanie i ponawianie (Ctrl+Z / Ctrl+Y):** przeniesienie, kopiowanie, usunięcie i zmiana nazwy, do 20 operacji wstecz. Po każdej operacji jest dymek „Cofnij”. Na Windows Ctrl+Z przywraca usunięte także z Kosza. Wycięte pliki (Ctrl+X) są wyszarzone do wklejenia.
- **Zmiana nazwy wielu plików** (F2 na kilku zaznaczonych): wzorzec z numeracją, znajdź / zamień, podgląd przed zmianą. Gdy nowa nazwa jest zajęta przez inny plik (przeglądarka zapisała „pc (1).txt”, bo „pc.txt” już było), kolumna Uwagi pokazuje, który jest starszy, i daje **„zastąp starszy plik”**: starszy idzie do Kosza, nowszy zostaje pod czystą nazwą (Ctrl+Z cofa całość). Przy zmianie nazwy jednego pliku program pyta o to samo.
- **Okienko podglądu** (Alt+P): obraz, tekst, zawartość folderu, miniatura i informacje o pliku.
- **Porównanie folderów** (⇄ na górnym pasku albo dwa zaznaczone foldery): rozmiar i data, na życzenie zawartość, z filtrami.
- **Analiza zajętości** (ikona wykresu na górnym pasku): drzewo od największego, największe pliki i typy, skanowanie wielowątkowe; pomija dowiązania, inne systemy plików i foldery chmury. **Raport do czatu AI** („Raport do czatu AI…” w oknie analizy): tekst do wklejenia w Claude albo inny model językowy - drzewo folderów, największe i dawno nieużywane pliki, rozpoznane node_modules, cache, pliki tymczasowe i kopie, na życzenie duplikaty; z podglądem, limitem długości i anonimizacją nazw, nigdzie nie wysyłany. **Duplikaty** (prawy klik → Znajdź duplikaty…): pliki o identycznej treści (SHA-256) w grupach z miejscem do odzyskania, usuwanie zaznaczonych kopii do Kosza (z każdej grupy zawsze zostaje jedna). **Rozmiary folderów** w liście: Widok → Rozmiary folderów.
- **Widok** (oko na górnym pasku): pliki ukryte (Ctrl+H), rozszerzenia nazw, okienko podglądu. Obok przycisk **Zawsze na wierzchu**.
- **Okna otwierania i zapisu innych programów:** na Windows obok systemowego okna „Otwórz / Zapisz” pojawia się pasek z folderami z paska bocznego, przypiętymi i otwartymi w Explorer3000 - klik przenosi okno do folderu. Na Linuksie Explorer3000 może zastąpić okno wyboru pliku (portal XDG: Chrome, Vivaldi, Firefox, Flatpak) albo dodać taki sam pasek do okien GTK i Qt (X11).
- **Okno pierwszego uruchomienia:** motyw, okna otwierania i zapisu, domyślny eksplorator, praca w tle, aktualizacje i okno postępu w jednym miejscu (później: ⚙ → Kreator pierwszego uruchomienia).
- **Usuwanie:** Delete idzie do Kosza bez pytania, z paskiem „Cofnij” (na Windows Ctrl+Z działa przez 60 s). Shift+Delete usuwa trwale z potwierdzeniem. Na dyskach bez Kosza (sieciowe, pendrive'y) aplikacja zawsze pyta.
- **Konfigurowalne menu kontekstowe:** nasze akcje, wybrane pozycje z natywnego menu Windows (7-Zip, VS Code, „Otwórz za pomocą”…), własne akcje (dowolny program z parametrami `{path}`, `{paths}`, `{dir}`…) i podmenu „Akcje analityka”. Reszta menu Windows jest zawsze w „Wszystkie opcje Windows ▸”, a często używane pozycje aplikacja sama proponuje przenieść wyżej. Edytor menu z importem i eksportem (⚙ → Ustawienia programu → Edytuj menu kontekstowe albo „Dostosuj to menu…”).
- **Widok analityka** (Ctrl+Shift+A): SHA-256/SHA-1/MD5, podpis cyfrowy (także katalogowy plików systemowych), Mark-of-the-Web ze strefą i domeną, ADS, firma, wersja, **oryginalna nazwa z podświetleniem niezgodności**, entropia, atrybuty, data utworzenia. Kolumny wybierasz prawym klikiem na nagłówku. Liczone w tle tylko dla widocznych plików, z niskim priorytetem i bez zapytań do internetu.
- **Wyszukiwanie** (Ctrl+F albo zacznij pisać): filtr w folderze, szukanie w podfolderach, **w treści plików** (wyniki z numerem linii i fragmentem), a z uruchomionym [Everything](https://www.voidtools.com) natychmiastowe szukanie na całym komputerze.
- **Skróty w stylu Total Commandera** (opcja w ⚙ → Ustawienia programu → Klawiatura, domyślnie wyłączona): F3 podgląd, F4 edycja, F5 / F6 kopiuj / przenieś do drugiego panelu, Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń; odświeżanie wtedy Ctrl+R.
- **Polecane programy** (⚙): Everything, 7-Zip, Notepad++, Sysinternals, HxD, PowerToys, Obsidian, VS Code - z wykrywaniem i instalacją przez winget.
- **Domyślny eksplorator** (⚙ albo checkbox w instalatorze): foldery z pulpitu i innych programów oraz Win+E otwierają się w Explorer3000, w tymczasowej zakładce „Otwarte”, która nie rusza Twoich obszarów. Skrót „Przywróć Eksplorator Windows” w menu Start działa nawet wtedy, gdy aplikacja by się nie uruchamiała, a deinstalacja przywraca Explorera automatycznie. **Pokaż w folderze** z Chrome, Edge, Firefoksa czy Vivaldi otwiera wtedy folder w Explorer3000 z zaznaczonym pobranym plikiem (na Linuksie też, przez `org.freedesktop.FileManager1`).
- **Brak uprawnień:** folder, którego nie można otworzyć, pokazuje „Brak uprawnień do tego folderu.” zamiast pustej listy.
- **Język:** polski albo angielski, domyślnie jak w systemie (⚙ → Ustawienia programu → Wygląd → Język / Language albo w kreatorze pierwszego uruchomienia; zmiana po ponownym uruchomieniu).
- **Motywy kolorów** (⚙ → Ustawienia programu): domyślny i siedem innych, każdy w wersji ciemnej i jasnej albo jak w systemie. „Zmień kolory…” podmienia każdy z 46 kolorów i zapisuje własny motyw, z eksportem i importem do pliku. Kolory może też podawać plik `style.css`, np. z matugena albo pywala. W tle okna można ustawić własny obrazek, jeden na całe okno albo powtarzany w kafelkach. Wersja na Linuxa wygląda tak samo jak na Windows (te same ikony Fluent i kolory).
- **Operacje na plikach** (Ctrl+J): jedno okno z kolejką, wstrzymywaniem i dokończeniem po zamknięciu albo awarii; Ctrl+Z działa też po ponownym uruchomieniu. Na Linuksie klony na btrfs i XFS, pliki rzadkie i atrybuty idą z plikiem, „Zrób to jako administrator” i „Bezpiecznie odłącz”. Listy sum SHA256SUMS do sprawdzania, czy nic się nie zmieniło.
- **Porządki na starym dysku** (prawy klik na folderze): raport z propozycjami (masz to już gdzie indziej, śmieci, dawno nieużywane filmy i duże pliki, co jest tylko tutaj), decyzje z podglądem, plan przed wykonaniem i kwarantanna zamiast trwałego usuwania. **Wcześniejsze wersje** pliku z kopii restic, synchronizacji i (Linux) migawek btrfs. Na Linuksie **kopie aplikacji z Podmana** i obrazy dysków otwierane jak foldery.
- **Paleta poleceń** (Ctrl+Shift+P), własne skróty, zaznaczanie po wzorcu, **szybki podgląd** pod Spacją (Markdown, kod w kolorach), filtry `typ:` `rozmiar:` `data:`, szukanie w dokumentach i zapisane wyszukiwania, **widok kolumnowy**, gałąź i stan plików **git**. Na Linuksie etykiety i komentarze jak w Dolphinie.
- **Wspólne ustawienia** kilku komputerów przez zaszyfrowany plik w folderze (chmura, udział) i **widok na telewizor** (duże kafelki, pokaz zdjęć, sterowanie strzałkami).

## Skróty

| Skrót | Akcja |
|---|---|
| Enter / dwuklik | Otwórz |
| Backspace, Alt+↑ | W górę |
| Alt+←, boczny przycisk myszy | Wstecz |
| Ctrl+C / Ctrl+X / Ctrl+V | Kopiuj / wytnij / wklej (zgodne z Explorerem) |
| Ctrl+Shift+C | Kopiuj ścieżkę jako tekst |
| Ctrl+M, Ctrl+Shift+M | Utwórz skrót obok / wklej skrót do skopiowanych plików |
| Delete / Shift+Delete | Do Kosza / trwale |
| Ctrl+Z | Cofnij ostatnią operację (przeniesienie, kopiowanie, usunięcie, zmiana nazwy) |
| Ctrl+Y, Ctrl+Shift+Z | Ponów cofniętą operację |
| F2 | Zmień nazwę (na kilku zaznaczonych: zmiana nazwy wielu plików) |
| Ctrl+H | Pokaż / ukryj pliki ukryte |
| Alt+P | Okienko podglądu |
| Ctrl+Shift+N | Nowy folder |
| F5 | Odśwież (przy skrótach Total Commandera: Ctrl+R) |
| Ctrl+kółko, Ctrl +/- | Rozmiar miniatur |
| Ctrl+1…9, Ctrl+Tab | Przełącz obszar roboczy |
| Ctrl+Shift+← / → | Poprzedni / następny układ paneli |
| Ctrl+B | Pokaż / ukryj pasek boczny |
| Ctrl+Shift+B | Pokaż / ukryj ulubione pliki |
| Ctrl+D | Dodaj zaznaczone pliki do ulubionych |
| Ctrl+F lub zacznij pisać | Szukaj (Esc zamyka) |
| Ctrl+Shift+A | Widok analityka |
| Ctrl+Shift+P | Paleta poleceń |
| Spacja | Szybki podgląd |
| Ctrl+J | Operacje na plikach |
| Ctrl+S, Ctrl+Shift+I | Zaznacz po wzorcu, odwróć zaznaczenie |
| F9 | Policz sumy kontrolne i podpis dla zaznaczonych (także dużych plików) |
| Shift+prawy klik | Menu z rozszerzonymi opcjami Windows |

Zakładki obszarów: **dwuklik** zmienia nazwę, **prawy klik** otwiera opcje (edycja układu i folderów domowych, duplikowanie, usuwanie), **przeciąganie** zmienia kolejność. Gdy przytrzymasz przeciągany plik nad zakładką, obszar się przełączy.

## Instalacja

Pobierz `Explorer3000-Setup-<wersja>.exe` z zakładki [Releases](https://github.com/dpiorkowski-cyber/Explorer3000/releases) i uruchom. Nie trzeba nic doinstalowywać ani mieć uprawnień administratora. Jest też wersja przenośna (zip) do uruchamiania bez instalacji.

Instalator nie jest podpisany certyfikatem, więc Windows SmartScreen może pokazać „System Windows ochronił ten komputer”. Kliknij **Więcej informacji → Uruchom mimo to**.

Ustawienia i obszary robocze zostają po odinstalowaniu, więc po ponownej instalacji wszystko jest na miejscu.

### Aktualizacje

Explorer3000 raz na dobę, przy uruchomieniu, sprawdza najnowsze wydanie w Releases. Gdy jest nowsza wersja, pokazuje pasek z przyciskami **Zainstaluj**, **Przy zamknięciu**, **Co nowego**, **Pomiń tę wersję** i **Później**. **Zainstaluj** pobiera instalator, sprawdza jego sumę SHA-256 z danymi GitHuba, instaluje go po cichu i uruchamia nową wersję. **Przy zamknięciu** pobiera aktualizację od razu, a instaluje ją dopiero po zamknięciu programu (bez przerywania pracy; nie przy wylogowaniu). Wersja przenośna tylko otwiera stronę wydania.

Po pierwszym uruchomieniu nowszej wersji program pokazuje **Co nowego** - notatki tego wydania w swoim języku (także w ⚙ → Aktualizacje → **Co nowego w tej wersji…**).

Ręczne sprawdzenie i wyłączenie automatycznego: ⚙ → **Aktualizacje**. Tam też **Pobierz wersję testową…** (wydania `vX.Y.Z-experimental.N`, potem kolejne testowe przychodzą same) i **Wróć na oficjalne wydanie…** (z kopią konfiguracji przed obniżeniem wersji).

Wersje testowe są w prywatnym repozytorium. Program pyta więc o jego adres i token GitHuba tylko do odczytu, trzyma token w magazynie haseł systemu (Menedżer poświadczeń Windows, KWallet, GNOME Keyring) i wysyła go tylko do `api.github.com`. Bez dostępu do tego repozytorium nic tu nie trzeba ustawiać: wydania oficjalne są publiczne i przychodzą bez logowania.

**Zgłoszenie błędu:** ⚙ → „Zgłoś błąd…” układa zgłoszenie z Twoim opisem, wersją programu i systemu oraz ostatnimi błędami i otwiera je w przeglądarce na GitHubie. Nazwy plików, użytkownika, serwerów i adresy są zamienione na numery, a cały tekst widać przed wysłaniem. Błędy zapisują się w `bledy.log` w folderze konfiguracji, bez haseł i tokenów.

## Linux

Wersja na Linuxa (Avalonia) ma te same obszary robocze, 12 układów, pasek boczny z przypiętymi i hostami, panel ulubionych plików, synchronizację folderów (harmonogram przez timery systemd użytkownika, a bez systemd przez `crontab`; opcjonalnie także po wylogowaniu), przeciąganie z Ctrl = kopiuj, konflikty nazw, Kosz z cofaniem, podgląd, porównanie, analizę zajętości i widok analityka. Różnice względem Windows:

- **Kosz** zgodny ze standardem freedesktop (ten sam co w Dolphinie, Nautilusie i Nemo): pliki z innych dysków trafiają do kosza na tym samym dysku, a pliki usunięte w innym menedżerze widać w Explorer3000. **„Kosz” w panelu bocznym** pokazuje zawartość wszystkich koszy z oryginalnym miejscem i datą usunięcia: Przywróć (przy zajętej nazwie „plik (2)”), Usuń trwale (Delete), Opróżnij kosz; pliki upuszczone na Kosz trafiają do kosza. Adres `trash:/` w pasku też otwiera kosz.
- **Otwórz za pomocą** (prawy klik): programy dla typu pliku z domyślnym na górze i „Inny program…” z wyszukiwaniem i „Zawsze otwieraj pliki tego typu tym programem” (zapis w `~/.config/mimeapps.list`, ten sam, który czytają Dolphin, Nautilus i `xdg-open`). Program domyślny dla typu ustawia się też bez otwierania pliku: „Wybierz program domyślny dla plików .md…” w tym podmenu albo „Otwiera: … [Zmień…]” we Właściwościach (jak w Windows). Okno otwartego programu wychodzi na wierzch, także gdy program już działał (KDE Plasma). Gdy system nie ma programu dla pliku, pojawia się to okno zamiast ciszy. Na pulpitach bez własnego narzędzia otwierania (Hyprland, Sway, i3) program wybiera aplikację sam według tej samej specyfikacji co KDE i GNOME, więc `.md` trafia do programu dla Markdown, a nie do edytora tekstu.
- **Pochodzenie pliku** zamiast Mark-of-the-Web: atrybuty `user.xdg.origin.url` / `user.xdg.referrer.url`, które zapisują Chrome i Firefox. Prawy klik → Akcje analityka → Atrybuty rozszerzone pokazuje wszystkie xattr.
- **Szukanie na całym komputerze** przez `plocate` (zamiast Everything), gdy jest zainstalowany.
- **Domyślny menedżer plików** (⚙) ustawia `inode/directory` przez `xdg-mime` i pamięta poprzedni (np. `nemo.desktop`). Przywrócisz go z ⚙, z akcji „Przywróć poprzedni menedżer plików” na ikonie w menu albo poleceniem `explorer3000 --przywroc-menedzer`.
- **Super+E** (⚙, KDE Plasma, Cinnamon i GNOME) otwiera Explorer3000. Włącza się razem z domyślnym menedżerem plików. Dolphin (KDE) albo skrót „Folder domowy” (Cinnamon, GNOME) oddaje Super+E i dostaje je z powrotem po wyłączeniu.
- **Dyski USB:** po podłączeniu dysku albo pendrive'a przychodzi powiadomienie z przyciskiem „Zamontuj i otwórz” (wyłączysz je w ⚙ → Ustawienia programu). Zaszyfrowany dysk (LUKS), którego klucz jest w `/etc/crypttab`, otwiera się bez pytania o hasło, a bez klucza hasło podaje się w terminalu.
- **Praca w tle** (⚙): start razem z pulpitem (`~/.config/autostart`), ikona w zasobniku, zamknięcie okna je chowa, a „Zakończ” w menu ikony zamyka program. W GNOME ikona wymaga rozszerzenia AppIndicator.
- **Aktualizacje** (⚙ → Aktualizacje): wersja z `.deb` pobiera nowy pakiet, sprawdza SHA-256 i instaluje go przez `pkexec apt`. Wersja z tar.gz pobiera nowe archiwum, sprawdza SHA-256 i podmienia folder programu na miejscu (bez hasła, jeśli folder jest zapisywalny; folder należący do roota, np. `/opt` rozpakowany przez sudo, jest podmieniany tak samo po podaniu hasła w `pkexec`). Pakiet pacmana (`explorer3000-bin`, z PKGBUILD z Releases) pobiera archiwum tar.gz, sprawdza SHA-256, buduje pakiet lokalnie przez `makepkg` (potrzebne `base-devel`) i instaluje go przez `pkexec pacman -U`. Wersja z RPM pobiera plik `.rpm`, sprawdza SHA-256 i instaluje go przez `pkexec dnf install` (Fedora, RHEL i pochodne) albo `pkexec zypper install` (openSUSE). Każdy sposób instalacji tak samo dostaje wersje testowe i powrót na wydanie pełne.
- **Chmura na pasku:** dyski zamontowane przez rclone (Google Drive, Proton Drive, iCloud Drive, OneDrive…) i konta z „Kont online” (gvfs) pokazują się w sekcji Chmura. Jak je podłączyć, krok po kroku: [docs/linux-chmura.md](docs/linux-chmura.md) (to samo w programie: Chmura → „Jak podłączyć chmurę…”).
- **Sieć:** udziały SMB przez gvfs („+” → Połącz z serwerem, np. `smb://nas/dane`).
- **Okna otwierania i zapisu** (⚙ → Ustawienia programu → Okna i menu → Okna otwierania i zapisu): Explorer3000 jako okno wyboru pliku przez `xdg-desktop-portal` (programy korzystające z portalu XDG) i pasek folderów przy oknach GTK / Qt innych programów (X11).
- **Właściwości** pliku i folderu z uprawnieniami (właściciel / grupa / pozostali, zapis ósemkowy).
- **Otwórz jako administrator** (menu folderu albo przycisk pod komunikatem „Brak uprawnień…”): nowe okno jako root przez `pkexec`, jak w Nemo, oznaczone czerwonym paskiem.
- Własne akcje mogą działać w terminalu albo z `pkexec` (jako root).
- **Schowek plików wspólny z innymi programami:** Ctrl+C / Ctrl+X / Ctrl+V działa w obie strony z Nemo, Nautilusem, Caja, Thunarem i Dolphinem (formaty `x-special/gnome-copied-files` i `text/uri-list`). Do terminala i edytora trafiają ścieżki jako tekst.
- **Przeciąganie między programami** (X11): pliki przeciągasz z Explorer3000 do Nemo, przeglądarki (np. jako załącznik) czy edytora, a z Nemo do Explorer3000.
- **Polecane programy** (⚙): plocate, 7-Zip, attr, ExifTool, GHex, Meld, VS Code, Obsidian, z wykrywaniem i instalacją z repozytorium dystrybucji (apt, pacman, dnf albo zypper przez `pkexec`) albo z Flathuba.
- Na razie bez natywnego menu kontekstowego systemu (Nemo, Nautilus i Dolphin mają każdy własne akcje).

### Instalacja na Linuxie

Wszystkie pliki są w [Releases](https://github.com/dpiorkowski-cyber/Explorer3000/releases) (64-bit x86). Poniższe polecenia same pobierają najnowsze pełne wydanie i działają w bash, zsh i fish. Po instalacji Explorer3000 jest w menu aplikacji, a w terminalu uruchamia go `explorer3000`. Aktualizacje program instaluje potem sam (⚙ → Aktualizacje), tym samym sposobem, którym został zainstalowany.

**Linux Mint, Ubuntu, Debian, Pop!_OS, Zorin, elementary** (pakiet `.deb`):

```bash
curl -L -o /tmp/explorer3000.deb "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*_amd64\.deb' | head -1)"
sudo apt install /tmp/explorer3000.deb
```

Można też pobrać plik `explorer3000_<wersja>_amd64.deb` i zainstalować go dwuklikiem.

**Fedora, RHEL, AlmaLinux, Rocky Linux** (pakiet `.rpm`):

```bash
curl -L -o /tmp/explorer3000.rpm "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*\.x86_64\.rpm' | head -1)"
sudo dnf install /tmp/explorer3000.rpm
```

**openSUSE Tumbleweed i Leap** (ten sam `.rpm`; pakiet nie jest podpisany, stąd `--allow-unsigned-rpm`):

```bash
curl -L -o /tmp/explorer3000.rpm "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*\.x86_64\.rpm' | head -1)"
sudo zypper install --allow-unsigned-rpm /tmp/explorer3000.rpm
```

**Arch, CachyOS, EndeavourOS, Manjaro** (pakiet `explorer3000-bin` budowany z PKGBUILD z wydania; w AUR jeszcze go nie ma):

```bash
sudo pacman -S --needed base-devel
mkdir -p /tmp/explorer3000 && cd /tmp/explorer3000
curl -L "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*explorer3000-bin-aur-[^"]*\.tar\.gz' | head -1)" | tar -xz
cd aur && makepkg -si
```

`makepkg` sam pobiera program i sprawdza jego sumę SHA-256, a `-si` instaluje pakiet razem z zależnościami.

**Inne dystrybucje** (archiwum `.tar.gz`, bez uprawnień roota, do `~/.local`):

```bash
mkdir -p ~/.local/opt ~/.local/bin ~/.local/share/applications
curl -L "$(curl -s https://api.github.com/repos/dpiorkowski-cyber/Explorer3000/releases/latest | grep -o 'https://[^"]*linux-x64\.tar\.gz' | head -1)" | tar -xz -C ~/.local/opt
ln -sf ~/.local/opt/explorer3000/explorer3000 ~/.local/bin/explorer3000
sed -e "s|/opt/explorer3000/explorer3000|$HOME/.local/opt/explorer3000/explorer3000|" -e "s|^Icon=.*|Icon=$HOME/.local/opt/explorer3000/explorer3000.png|" ~/.local/opt/explorer3000/explorer3000.desktop > ~/.local/share/applications/explorer3000.desktop
```

Archiwum wymaga bibliotek z systemu: ICU, OpenSSL 3, fontconfig z dowolną czcionką (np. DejaVu), libX11, libICE, libSM i libsecret. Na większości pulpitów już są.

**Wersje testowe** (`-experimental`) nie są „najnowszym wydaniem” w GitHubie, więc powyższe polecenia ich nie pobierają. Są w prywatnym repozytorium; mając do niego dostęp, przejdziesz na nie z programu: ⚙ → Aktualizacje → **Pobierz wersję testową…**.

**Odinstalowanie:** `sudo apt remove explorer3000` (Debian / Ubuntu / Mint), `sudo dnf remove explorer3000` (Fedora / RHEL), `sudo zypper remove explorer3000` (openSUSE), `sudo pacman -R explorer3000-bin` (Arch), a dla archiwum: `rm -r ~/.local/opt/explorer3000 ~/.local/bin/explorer3000 ~/.local/share/applications/explorer3000.desktop`. Ustawienia zostają w `~/.config/Explorer3000`.

Konfiguracja: `~/.config/Explorer3000/config.json`. `explorer3000 --diag` wypisuje ścieżki i dyski, które widzi aplikacja.

## Budowanie

Wymagany [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```
src/Explorer3000.Core/     wspólny rdzeń: modele, konfiguracja, operacje na plikach, analiza
src/Explorer3000.Windows/  aplikacja WPF (Windows 10/11)
src/Explorer3000.Linux/    aplikacja Avalonia (Linux)
packaging/                 skrypty .deb, .rpm, tar.gz i PKGBUILD
```

```powershell
dotnet run --project src/Explorer3000.Windows      # Windows
```

```bash
dotnet run --project src/Explorer3000.Linux        # Linux
packaging/linux/build-linux.sh 1.4.0               # .deb + tar.gz + PKGBUILD do dist/
```

Instalator lokalnie (wymaga też [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```powershell
.\build-installer.ps1 -Version 1.4.0
```

Wynik trafia do `dist\`.

## Wydawanie wersji

Wypchnij tag z numerem wersji:

```powershell
git tag v1.4.0
git push origin v1.4.0
```

GitHub Actions zbuduje instalator i wersję przenośną dla Windows oraz .deb, .rpm, tar.gz i PKGBUILD dla Linuxa i opublikuje je w Releases. Publikacja w AUR i Fedora COPR jest przygotowana, ale jeszcze niewłączona ([docs/packaging.md](docs/packaging.md)). Workflow **Build** sprawdza pakiety przy każdym wydaniu, można go też uruchomić ręcznie.

## Konfiguracja

`%APPDATA%\Explorer3000\config.json` to czytelny JSON z obszarami, układami i folderami. Łatwo go zbackupować albo przenieść na inny komputer. Folder otworzysz z menu ⚙. W podfolderze `Sync` są stan synchronizacji obustronnej, wynik ostatniego uruchomienia i log każdego zadania (`<id>.md`, Markdown, najnowsze uruchomienie na górze). Historia wszystkich uruchomień jest w `Sync/history.jsonl`, a pełne raporty w `Sync/Reports` (najnowsze 300).

Pełna kopia `.e3kbak` (okno „Baza hostów” → eksport, także automatyczne kopie) zawiera cały program: hosty z hasłami, klucze SSH, `config.json` i hasła udostępnień. Certyfikat udostępniania leży w podfolderze `udostepnianie` (`certyfikat.pfx`, hasło w magazynie haseł); po jego usunięciu program utworzy nowy z nowym odciskiem.

## Stack

C# / .NET 10. Windows: WPF + [WPF-UI](https://github.com/lepoco/wpfui) (MIT). Linux: [Avalonia](https://avaloniaui.net) 12 (MIT).

## Licencja

MIT, zobacz [LICENSE](LICENSE).
