# HANDOFF: dalsze prace (stan na 2026-12-11, faza 1.2 w toku)

## W toku: faza 1.2 (gałąź `feat/v1.2`, jedno wydanie 1.2.0 na końcu)

Cel: dyski sieciowe (SMB), SSH/SFTP i FTP przeglądane jak zwykłe foldery, lokalizacje zdalne w synchronizacji.

Decyzje właściciela:

- Usuwanie zdalne: ręczne w panelu jest trwałe (po potwierdzeniu). Synchronizacja przenosi pliki do `.explorer3000-kosz/<data>/` na serwerze i czyści je po X dniach. Tak samo dla dysków sieciowych.
- Hasła tylko w Menedżerze poświadczeń Windows albo Secret Service (GNOME Keyring), nigdy w `config.json`. Odcisk klucza hosta trzeba potwierdzić przy pierwszym połączeniu. Zmieniony klucz blokuje połączenie z ostrzeżeniem.
- Biblioteki: SSH.NET i FluentFTP (obie MIT). Zwykłe FTP pokazuje ostrzeżenie.
- Docelowy serwer: TrueNAS (SMB i SFTP). Testy na serwerach w WSL Ubuntu (openssh-server, vsftpd).

Krok 1 (zrobiony, czeka na test ręczny):

- Pasek boczny ma zwijane sekcje: „Ten komputer”, folder użytkownika, „Chmura” (iCloud, OneDrive, Proton Drive, Google Drive z rejestru), „Sieć” i „WSL i kontenery”. „Przypięte” jest zawsze na dole, z belką i zwijaniem, jak „Synchronizacja” w panelu po prawej.
- „Sieć” na Windows:
  - zmapowane dyski (rozłączone są przygaszone, kliknięcie łączy ponownie);
  - lokalizacje `\\serwer` i `\\serwer\udział`;
  - mapowanie dysku systemowym oknem;
  - lista udziałów serwera przez NetShareEnum;
  - logowanie oknem systemowym przy odmowie dostępu.
- „Sieć” na Linuksie: gvfs (`gio mount`) z oknem „Połącz z serwerem” i „Odłącz”. W wątku UI nie ma `Directory.Exists` na gvfs.
- Przycisk „Zawsze na wierzchu” (`AlwaysOnTop`) na lewo od domyślnego sortowania.
- Panel Synchronizacja:
  - grupy jako zwijane listy (`SyncJob.Group`, `SyncGroups`, `SyncGroupsCollapsed`); zadanie trafia do grupy przez menu „Przenieś do grupy” albo przeciągnięcie na nagłówek lub zadanie z grupy;
  - zadania z harmonogramem mają zegar w kolorze akcentu i kropkowane podkreślenie;
  - nowy „Panel synchronizacji” (ikona kalendarza na lewo od historii) pokazuje zadania z harmonogramem, ostatni wynik i najbliższe uruchomienie (`SyncPlanRow`, `SyncSchedule.NextRun`).
- Testy Core: harmonogram i grupy 16/16.

Poprawki po testach 1.2a–1.2e (wszystkie zaliczone):

- Kolejność elementów w sekcjach paska (`SidebarOrder`): na Windows przeciąganie i menu, na Linuksie menu „Przesuń wyżej / niżej”.
- Wyłączony Google Drive pokazuje się jako „(offline)”. Kliknięcie uruchamia GoogleDriveFS.exe (ścieżka z wpisu deinstalacji).
- Grupy synchronizacji są na górze listy i przesuwa się je przeciąganiem nagłówka. Menu grupy ma „Synchronizuj wszystkie zadania z grupy”.
- Kolejka zadań (`RunBatch`): zadania idą po kolei bez podglądu, a okna bez błędów zamykają się same (`SyncRunDialog.Finished`, `AutoCloseOnSuccess`).
- Panel synchronizacji:
  - pola wyboru;
  - przyciski „Synchronizuj wszystko” i „Synchronizuj zaznaczone”;
  - „+” jak w panelu;
  - podświetlenie wiersza (style `E3GridRowStyle` i `E3GridCellStyle` w App.xaml, także w historii).
- „Zawsze na wierzchu” obejmuje też okna programu bez właściciela.
- Linux, sekcja „Chmura”:
  - wykrywa mounty `fuse.rclone`, google-drive-ocamlfuse, onedriver oraz gvfs `google-drive` i `onedrive`;
  - wiersz „Jak podłączyć chmurę…” otwiera poradnik `docs/linux-chmura.md`, wbudowany w program jako zasób.
- Fioletowy przycisk ▶ na nagłówku grupy uruchamia wszystkie jej zadania. Kolejka czeka, aż samozamykające się okno się zamknie (wcześniej otwierały się wszystkie naraz).
- Zielony „+” w panelu synchronizacji.
- Ręczne uruchomienie bez zmian też zapisuje status (`RecordUpToDateAsync`). Podgląd anulowany i analiza zatrzymana przez zabezpieczenie nie zapisują.
- Panel synchronizacji ma kolumny „Ostatnio ręcznie” i „Ostatnio automatycznie” (`SyncStatus.Next`). Dla starszych statusów brakującą datę bierze z historii.

Funkcje eksploratora (testy 1.2f–1.2j zaliczone):

- Przycisk „Widok” (oko): pliki ukryte (Ctrl+H, przygaszone; chronione systemowe zostają schowane) i rozszerzenia nazw.
- Zmiana nazw wielu plików (`BatchRename`, okno przy F2 na kilku zaznaczonych) i cofanie zmiany nazwy (`Renamer`).
- Ctrl+Y / Ctrl+Shift+Z ponawia cofniętą zmianę nazwy, usunięcie, przeniesienie i kopiowanie (`Transfer.Redo`).
- Windows: Ctrl+Z przywraca usunięte także z Kosza (`RecycleBin`, pliki `$I`/`$R`), gdy partia nie czeka już w `.e3000-kosz`.
- Nagłówek „Miejsca” nad sekcjami paska bocznego.
- Zmiana nazwy w miejscu: nowy folder, „Nowy → …” z menu Windows (porównanie zawartości folderu przed i po), F2. Linux ma też „Nowy dokument tekstowy”.

- Okienko podglądu (Alt+P, Widok → Okienko podglądu): obraz, tekst do 256 KB, folder z liczbą elementów, inne pliki jako miniatura systemowa (Windows `ShellThumbnail`, Linux miniatury freedesktop z `~/.cache/thumbnails`), pod spodem informacje. Logika w Core `Preview`. Test 1.2l zaliczony na Windows.
- Linux: okno „Właściwości” (`PropertiesWindow`) z uprawnieniami (właściciel / grupa / pozostali × r/w/x, zapis ósemkowy, `File.SetUnixFileMode`), właścicielem i grupą przez `stat`, rozmiarem folderu liczonym w tle.

Backlog testów na Linuksie (tylko zbudowane): okienko podglądu, okno „Właściwości” z uprawnieniami, wszystkie funkcje z tej listy.

- Porównanie folderów (`FolderCompare` w Core, Windows `FolderCompareDialog`, Linux `FolderCompareWindow`): rozmiar i data (tolerancja 2 s), na życzenie zawartość, filtry i sortowanie. Wejścia: dwa zaznaczone w jednym panelu, element zaznaczony tu z zaznaczonym w drugim panelu, przycisk ⇄ na górnym pasku (dwa panele od razu, więcej: aktywny z poprzednio aktywnym; ▾ obok: miniatura układu, klik w dwa kafelki). Test 1.2p zaliczony na Windows.
- Windows: panel przy systemowych oknach otwierania i zapisu (`Services/FileDialogBar.cs`). Hak WinEvent poza procesem (bez wstrzykiwania), rozpoznanie okna `#32770` z widokiem folderu i polem nazwy (id 1148 / 1001 / 1152; ponawiane przez 5 s, bo kontrolki powstają po fokusie). Kolumny: sekcje paska bocznego (`Sidebar.PlaceGroups`), Przypięte, „Otwarte w Explorer3000”; odświeżane po powrocie do okna i co sekundę. Klik: ścieżka w pole nazwy + IDOK, potem przywrócona wpisana nazwa. Okno bez aktywacji (`WS_EX_NOACTIVATE`). Wyłączane w ⚙ (`FileDialogBar`). Test 1.2p zaliczony.

- Analiza zajętości (Core `DiskUsage` / `DiskUsageView`, Windows `DiskUsageDialog`, Linux `DiskUsageWindow`): skan wielowątkowy (2-6 wątków, `FileSystemEnumerable` bez otwierania plików), drzewo od największego, procent folderu nadrzędnego na pasku, największe pliki i typy, ścieżka od dysku (ponad folder startu: nowa analiza, też Backspace). Pomija dowiązania, punkty montowania i foldery chmury (OneDrive - decyzja właściciela). Przycisk na górnym pasku (ścieżka z podpowiedziami, panele, dyski).
- Widok → Rozmiary folderów (`FolderSizes`, `FileItem.FolderSize`): liczone w tle po kolei, pamięć 2 min, F5 od nowa. Test 1.2r zaliczony na Windows.
- Klik w wiersze paneli (`Click.On` / `Look.OnClick`): tylko wciśnięcie i puszczenie na tym samym elemencie.

- SFTP (krok 2), test 1.2v na Windows zaliczony przez właściciela (logowanie hasłem do WSL, kopiowanie w obie strony, edycja pliku z odesłaniem):
  - Core: `RemotePath` (adresy `sftp://user@host:port/ścieżka`), `Remote` (sesja SSH.NET na połączenie, hasła przez `ISecretStore`, nieznany klucz hosta sprawdzany osobnym połączeniem bez logowania przed pytaniem o hasło - pytanie w trakcie wymiany kluczy przekraczało limit 20 s; zmieniony klucz blokuje połączenie), `RemoteTransfer` (wysyłanie, pobieranie przez `.e3k-part`, między serwerami, przeniesienie w obrębie serwera = zmiana nazwy, zachowany czas modyfikacji). Połączenia w `AppConfig.RemoteConnections` bez haseł.
  - Hasła: Windows `CredentialStore` (Menedżer poświadczeń), Linux `SecretToolStore` (`secret-tool`, pakiet libsecret-tools).
  - Pasek boczny → Sieć: połączenia, „Połączenie SFTP…”, menu (edytuj, rozłącz, zapomnij hasło, zapomnij klucz serwera, usuń). Panel: lista, w górę, F2, Delete (trwale), nowy folder, własne menu kontekstowe; bez analizy, rozmiarów folderów, podglądu, porównania.
  - Schowek Windows: adresy jako tekst przez Win32 (`Operations.SetClipboardText`; `Clipboard.SetText` z WPF przegrywał z programami czytającymi schowek), lista w aplikacji ważna, dopóki schowek się nie zmienił. Linux: własny format `application/x-explorer3000-remote`.
  - Przeciąganie z serwera albo na serwer domyślnie kopiuje (Shift przenosi). Pliki otwierane przez kopię w folderze tymczasowym; po zapisie pytanie „na wierzchu” o odesłanie.
  - Brakuje: menu poświadczeń z importem i eksportem kluczy SSH, przerywania długich transferów (postęp tylko na pasku stanu), cofania Ctrl+Z dla serwera.

Linux: wszystkie funkcje z tej listy (z SFTP włącznie) czekają na test na Mincie.

**Przed wydaniem 1.2.0 (prośba właściciela):** zaktualizować README o nowe funkcje fazy 1.2 (podgląd, pasek przy oknach otwierania/zapisu, porównanie ⇄, analiza zajętości, rozmiary folderów, SFTP, …).

Testy z osobną konfiguracją: zmienna `EXPLORER3000_CONFIG_DIR` (folder z config.json). Taka instancja ma też własną nazwę pojedynczej instancji, więc nie łączy się z działającą aplikacją. Uwaga: `APPDATA` nic nie daje, bo .NET pyta Windows o folder AppData bezpośrednio.

W toku na osobnej gałęzi (agent): Linux - Explorer3000 jako okno otwierania i zapisu przez `xdg-desktop-portal` (backend FileChooser) i pasek folderów na X11 dla programów bez portalu.

Następne kroki:

- Krok 2 (reszta): menu poświadczeń z importem i eksportem kluczy SSH; przerywanie transferów.
- Krok 3: FTP i FTPS.
- Krok 4: synchronizacja z lokalizacjami zdalnymi.

## Stan

- **v1.1.0** (2026-12-11, gałąź `feat/v1.1`): punkty 1-9 z sekcji „v1.1” niżej. Wszystkie testy ręczne na Windows zaliczone przez właściciela. Wersja podbita w `.csproj`, `app.manifest`, `build-linux.sh`, `build.yml` i README. Linux tylko zbudowany, test na Mincie przy okazji.

- **v0.8.0 wydane** (2026-12-10), tak samo v0.7.0 i v0.6.0 tego dnia. Wszystkie testy ręczne v0.8.0 zaliczone przez właściciela.
- **v1.0.0: synchronizacja folderów** (PR #21 `feat/sync`, opis niżej) i podbicie wersji (PR `chore/v1.0.0`). Testy ręczne interfejsu na Windows zaliczone przez właściciela. Kolejność: #20, #21, `chore/v1.0.0`, potem tag `v1.0.0` (robi właściciel).
- **v1.0.1: poprawki** (gałąź `release/v1.0.1`): dyski z BitLockerem i zaznaczanie prostokątem (punkty 1 i 5 niżej). Dysk z BitLockerem przetestował właściciel na wewnętrznym dysku SATA (`manage-bde -lock X: -ForceDismount`). Po scaleniu tag `v1.0.1` (robi właściciel).
- Windows i Linux mają te same funkcje. Wyjątki wynikają z platformy: Windows ma instalator i winget, a Linux ma `.deb`, tar.gz i AUR.
- Wydanie 1.0.1 (2026-12-10): pierwszy tag miał postać `v.1.0.1`. Build padł na wersji `.1.0.1`, release był pusty, a program nie widział aktualizacji. Release i tag zostały usunięte, a `v1.0.1` wypchnięty na `main` (ff27f31). Od 1.1 `release.yml` ma zadanie `check`: tag musi pasować do `v1.2.3` i zgadzać się z `<Version>` w obu projektach, inaczej nic się nie buduje. `Updates.TryParseVersion` toleruje `v.1.2.3`.
- Zadanie Windows w `release.yml` padło raz (przy v0.6.0) na błędzie 500 GitHuba przy wysyłaniu plików. Pomogło `gh run rerun <id> --failed`.
- Struktura:
  - `src/Explorer3000.Core`: wspólne modele, konfiguracja, SingleInstance, Transfer (z cofaniem), `Updates`, `FavoritesStore`, `SortPrefs` (sortowanie domyślne i zapamiętane dla folderów) i `Services/Sync` (silnik synchronizacji, filtr wykluczeń, import FFS, uruchamianie zadań).
  - `src/Explorer3000.Windows`: aplikacja WPF.
  - `src/Explorer3000.Linux`: aplikacja Avalonia 12. Avalonia 11 na X11 nie miała XDND (przeciągania między programami), dlatego jest 12. Przeciąganie startuje od `PointerPressedEventArgs` (zapamiętanego przy wciśnięciu), a dane to `DataTransfer` z `DataFormat`. Analizatory Avalonii 12 wymagają nowszego kompilatora niż SDK 8 (ostrzeżenie CS9057). Nie używamy XAML, więc nie ma to wpływu.
  - `packaging/`: pliki dla `.deb`, `tar.gz` i AUR.
- Projekt nie ma testów automatycznych. Sprawdzamy build obu aplikacji, logikę Core w jednorazowym programie testowym i robimy testy ręczne.

## Zrobione po v0.6.0: poprawki z testów (PR #10 Windows, PR #12 Linux, wchodzą do v0.7.0)

1. **Ctrl+Z** cofa przeniesienie, kopiowanie i usunięcie (stos do 20 operacji, `Transfer.Undo` w Core). Po każdym przeniesieniu i kopiowaniu jest dymek „Cofnij”. Cofnięcie przeniesienia nie nadpisuje pliku, który pojawił się w starym miejscu. Cofnięcie kopiowania nie usuwa kopii, która zastąpiła istniejący plik.
2. **Ctrl+X** wyszarza wycięte pliki (`FileItem.IsCut`). Wyszarzenie znika po wklejeniu i po zmianie schowka w innym programie (sprawdzane przy aktywacji okna).
3. **Przeciąganie na folder** podświetla folder docelowy na liście (`FileItem.IsDropTarget`).
4. **Panel ulubionych:**
   - znacznik „kopia” z obrysem, gdy kopia zapasowa jest włączona, i wypełniony, gdy oryginał zniknął,
   - zmiana kolejności przeciąganiem (tylko własny format danych, nigdy `FileDrop`),
   - poprawka gubionego pierwszego kliknięcia po powrocie do okna: `Refresh` przy aktywacji przebudowywał wiersze w trakcie kliknięcia, teraz przebudowuje tylko przy zmianie.
5. **Sortowanie:**
   - przycisk na górnym pasku (na lewo od gwiazdki) z domyślnym sortowaniem, bez wyboru data od najnowszych,
   - klik w nagłówek zapamiętuje sortowanie dla folderu, we wszystkich panelach i obszarach (`AppConfig.FolderSorts`),
   - opcja „Domyślne sortowanie w tym folderze” w menu nagłówka,
   - aktywny nagłówek w kolorze akcentu, pogrubiony, ze strzałką ▲/▼ (`SortHeaderTemplate`, nie `ColumnHeaderStyle`, bo ten gubi styl motywu WPF-UI).

Sprawdzone: build Windows i Linux, logika Core 15/15 (cofanie przeniesień, kopii i scaleń folderów, `SortPrefs`, zgodność starej konfiguracji). W interfejsie przez UI Automation: przycisk sortowania, strzałka i kolor nagłówka, zapamiętanie sortowania po kliknięciu w nagłówek, obrysowany znacznik „kopia”.

Testy ręczne zaliczone przez właściciela (2026-12-10): Ctrl+X z wyszarzeniem, przeniesienie z dymkiem „Cofnij” i Ctrl+Z, cofnięcie kopiowania, podświetlenie folderu przy przeciąganiu, przeciąganie w panelu ulubionych, pojedyncze kliknięcie w `.md` i `.json` po powrocie z innego programu, domyślne i zapamiętane sortowanie.

Zaliczone też wszystkie zaległe testy 0.6.0: panel ulubionych na Windows (Ctrl+D, przeciąganie na panel, szerokość, odpinanie), Win+E oraz cała lista na Linux Mint (aktualizacja z `.deb`, `tar.gz`, zasobnik, autostart, Super+E, `--w-tle`, kreska przy „Nazwa”, panel ulubionych).

## W toku: v1.1 (gałąź `feat/v1.1`), plan właściciela z 2026-12-10

1. **Dyski zablokowane BitLockerem** (zrobione, test ręczny zaliczony, wydane w 1.0.1): `Services/DriveList.cs` pokazuje niegotowy dysk lokalny/wymienny, gdy właściwość powłoki `System.Volume.BitLockerProtection` = 6 (bez administratora). Kliknięcie otwiera systemowe „Odblokuj dysk” (czynność `unlock-bde`). Odblokowanie nie wysyła `WM_DEVICECHANGE`, więc `MainWindow` co 3 s porównuje gotowość lokalnych dysków (ok. 0,3 ms) i odświeża pasek i „Ten komputer”.
2. **Podgląd synchronizacji jak lista w eksploratorze** (zrobione, czeka na test ręczny; właściciel dorzucił podsumowanie po ludzku i filtr):
   - Core `SyncPreview`: `Rows` (wiersze `SyncPreviewRow`: akcja, nazwa, folder, rozmiar, data, cel, uwaga; błędy odczytu też jako wiersze), `Filters` i `Count` do filtra, `Describe`: zdania po polsku z odmianą (`Pl`: 1 plik, 2-4 pliki, 5+/12-14 plików), np. „Do „X” trafią 3 nowe pliki (12 MB), powstaną 2 nowe foldery.”, „Z „X” znikną 2 elementy (…, w tym 1 folder z całą zawartością), bo nie ma ich w „Y”. Trafią do Kosza.”, „Najwięcej zmian w: Projekty (41), Zdjęcia (13).”
   - `SyncAction.Modified`: data ze źródła kopii albo z usuwanego elementu, dopisywana po zaplanowaniu pary.
   - UI: `SyncPreviewPanel` (Windows `Controls/`, Linux `Ui/`): podsumowanie, przyciski filtra z liczbami (Wszystko, Kopiowanie, Aktualizacja, Usuwanie, Nowe foldery, Konflikty, Błędy odczytu; puste ukryte), lista z wirtualizacją (bez limitu 2000), sortowanie nagłówkiem (akcja według ważności, rozmiar po bajtach, data po dacie), kolor akcji, podpowiedź z pełną ścieżką, dwuklik pokazuje element w Eksploratorze / otwiera folder. Okno synchronizacji szersze (980 / 1000).
   - Uwaga WPF: własny `RowStyle` w DataGrid tworzonym w kodzie gubi styl wiersza WPF-UI (biały tekst na białym tle), dlatego podpowiedź jest ustawiana w `LoadingRow`.
   - Sprawdzone: test Core 66/66 (odmiana, wiersze, filtry, daty, zdania podsumowania, „bez zmian”), 71/71. Panel Windows wyrenderowany na prawdziwym planie, także z filtrem „Usuwanie”. Linux tylko zbudowany.
3. **Postęp jak w FreeFileSync** (zrobione, czeka na test ręczny): `SyncProgressPanel` (Windows `Controls/`, Linux `Ui/`) pokazuje osobno dane i elementy. Każde ma bieżącą prędkość, „X z Y”, pasek i wykres prędkości w czasie (`SpeedGraph`). Pod spodem czas i „Pozostało: ok. …”. Na końcu średnie prędkości i łączny czas. Obliczenia w Core `SyncSpeedMeter`: próbka co 0,5 s, prędkość z ostatnich 5 s, czas do końca z bajtów albo (gdy nic nie jest kopiowane) z elementów, od 2 s. Historia do 120 punktów, starsza połowa uśredniana parami, więc wykres obejmuje cały przebieg. Panel Windows wyrenderowany z symulowanym postępem i obejrzany, Linux tylko zbudowany.
4. **Raport po synchronizacji** (zrobione, czeka na test ręczny):
   - `SyncEngine.Execute` zapisuje dziennik `SyncResult.Log` (`SyncLogItem`: godzina, czynność, ścieżka, rozmiar, błąd), jak „Dziennik” w FFS.
   - `SyncReport.Markdown` buduje raport: nagłówek z datą i wynikiem, tabela podsumowania, pary, dziennik (błędy najpierw).
   - Log zadania to `<id>.md`, najnowsze uruchomienie na górze, przycinany całymi uruchomieniami do ~1 MB, do 1000 wpisów dziennika na uruchomienie. Stary `<id>.log` przy pierwszym zapisie trafia na koniec jako blok kodu „Wcześniejszy log (sprzed wersji 1.1)” i jest usuwany.
   - Podgląd w programie (bez zewnętrznej przeglądarki Markdownu): `MarkdownLite` w Core parsuje podzbiór Markdownu (nagłówki, akapity, listy, tabele, kod), a rysuje go Windows `Dialogs/ReportDialog.cs` (FlowDocument) i Linux `Ui/ReportWindow.cs` (SelectableTextBlock). Przyciski: „Kopiuj Markdown” i „Pokaż plik” (Windows, zaznacza w Eksploratorze) albo „Otwórz plik” (Linux, xdg-open).
   - Wejścia: „Pokaż raport” w oknie synchronizacji po zakończeniu, „Pokaż log” w menu zadania.
   - Sprawdzone: test Core 33/33 (parser, dziennik z prawdziwego wykonania, raport, log z migracją i przycinaniem) i dotychczasowy 71/71. Okno Windows wyrenderowane poza ekranem do PNG i obejrzane. Okno Linux tylko zbudowane.
5. **Zaznaczanie prostokątem** (zgłoszone w trakcie, zrobione, wydane w 1.0.1): przytrzymanie LPM i przeciągnięcie. Wcześniej przeciągnięcie zawsze zaczynało przenoszenie plików. Teraz prostokąt startuje w pustym miejscu pod listą albo na niezaznaczonym wierszu poza kolumną „Nazwa”. Z nazwy albo z zaznaczonego wiersza dalej przeciąga się pliki. Z Ctrl prostokąt dokłada do zaznaczenia, a przy krawędzi lista sama się przewija. Wiersze wyznacza indeks i stała wysokość wiersza, więc działa też dla wierszy poza ekranem (wirtualizacja). Windows: `Controls/FilePane.Marquee.cs`, nakładka `MarqueeRect` w XAML i `FileGrid.SetSelection` (zmienia tylko różnice). Linux: `Ui/FilePane.Marquee.cs` (pozycja liczona od widocznego wiersza, przewijanie przez `ScrollIntoView`).

6. **Postęp analizy** (zgłoszone w trakcie, przy kopii 500 GB z SSD na USB HDD analiza trwała długo bez żadnej informacji; zrobione, czeka na test ręczny):
   - Na bieżąco: ile plików i GB policzono po każdej stronie, skanowany folder, czas. `SyncEngine.Plan(..., IProgress<SyncScanProgress>)`, raport co ~200 ms.
   - Obie strony skanowane **równolegle, gdy leżą na różnych dyskach** (`MountOf`: najdłuższy pasujący korzeń z `DriveInfo`, działa też na Linuksie). Na tym samym dysku po kolei. Dotyczy też ponownego skanu przy zapisie stanu obustronnej.
   - `<id>.scan.json` (`SyncRunner.ScanStats`): ile plików miała ostatnia pełna analiza i ile trwała. Przy następnej pasek analizy pokazuje procent (najwyżej 99%) i czas do końca.
   - Decyzja: pamięć ostatniego skanu nie pozwala pominąć czytania. Zmiana zawartości pliku nie zmienia daty folderu, więc bez przejścia folderów nie wiadomo, co się zmieniło. Rozmiar i data przychodzą z samego listowania folderu, bez osobnego odczytu na plik. Pewny skrót to tylko dziennik zmian NTFS (USN), ale wymaga administratora i nie działa na exFAT/FAT (typowe dyski USB), więc odpada.
   - Sprawdzone: test Core 51/51 (postęp, liczniki przez pary, statystyki, szacunek, anulowanie), 71/71, skan równoległy na dysku `subst` (300 plików, poprawny plan i wykonanie).

Testy ręczne punktów 2, 3, 4 i 6 na Windows (właściciel, 2026-12-11): zaliczone, z uwagami poprawionymi w punkcie 7.

7. **Poprawki po testach 1.1** (zrobione, czeka na test ręczny):
   - Okno synchronizacji nie blokuje programu: `Show` zamiast `ShowDialog`, własny przycisk na pasku zadań, bez właściciela. Drugie ▶ przy tym samym zadaniu wysuwa otwarte okno (`_running` w `FavoritesPanel.Sync`). Okna raportu i logu też nie blokują.
   - Okno raportu pokazuje tylko nagłówek, podsumowanie i pary (`SyncReport.WithoutJournal`, także dla logu z wieloma uruchomieniami; stary log sprzed 1.1 jest pomijany). Pod spodem zdanie `JournalNote` z liczbą pominiętych wpisów. Powód: dziennik z dziesiątkami tysięcy wierszy sprawiał, że przewijanie miało kilka sekund opóźnienia.
   - Przyciski „Otwórz w Markdown” (domyślny program dla `.md`; bez pliku zapisuje kopię w `%TEMP%\Explorer3000`) i „Pokaż plik raportu”. Ten drugi i dwuklik w podglądzie pokazują element w Explorer3000 (`MainWindow.Reveal`), a nie w Eksploratorze Windows.
   - Podgląd: sortowana kolumna oznaczona jak w liście plików. Windows: `SortHeaderTemplate` przeniesiony do `App.xaml`. Linux: `Ui/GridSort.cs`. Sortowanie widoku ustawiane po podpięciu `ItemsSource`, bo DataGrid je przy tym czyści.
8. **Historia synchronizacji** (prośba właściciela, zrobione, czeka na test ręczny):
   - Ikona zegara na lewo od ⚙ w nagłówku sekcji „Synchronizacja” (Linux: „≡”) otwiera jedno okno historii (`SyncHistoryDialog` / `SyncHistoryWindow`).
   - Kolumny: zadanie, status (z „· harmonogram”), czas wykonania (domyślnie od najnowszych), czas trwania, pliki (skopiowane, zaktualizowane, usunięte), rozmiar, odnośniki „Pokaż” (okno podsumowania) i „Markdown” (pełny raport). Sortowanie po każdej kolumnie, dwuklik = podsumowanie, przycisk „Folder raportów”.
   - Core `SyncHistory`: `SyncRunner.Record` dopisuje wiersz do `<config>/Sync/history.jsonl` (tylko dopisanie z ponowieniem, bo pisze też proces `--sync`) i zapisuje pełny raport do `Sync/Reports/<data> <zadanie>.md` (do 100 000 wpisów dziennika). Przycinanie: 1000 wpisów historii, raportów najwyżej 300 i 200 MB. Okno odświeża się po nowym wpisie w tym procesie i przy aktywacji (harmonogram). Usunięcie zadania nie kasuje jego historii.
   - Historia zaczyna się od 1.1. Wcześniejsze uruchomienia są tylko w logach zadań.
   - Sprawdzone: test Core 17/17 (raport bez dziennika, log z dwoma uruchomieniami i starym logiem, odmiana, nazwy plików, `Record` → historia i raport, uszkodzony wiersz, przycinanie po liczbie i rozmiarze). Build Windows i Linux.

Punkty 7 i 8 przetestowane przez właściciela na Windows (2026-12-11): zaliczone.

9. **Druga runda uwag** (zrobione, czeka na test ręczny):
   - Podgląd: domyślnie sortowany po dacie modyfikacji, od najnowszych (Windows i Linux).
   - W trakcie kopiowania dwie linie: „Z: źródło” i „Do: cel” (`SyncProgress.Target`, `Describe()`).
   - Kopiowanie „falami” i przycinanie systemu (100% dysku systemowego) przy kopii dużych plików na dysk USB. Przyczyna: zwykły zapis przez pamięć podręczną systemu przy szybkim źródle i wolnym celu. Dane czekające na zapis zapełniają pamięć, system wstrzymuje zapis (okresy 0 B/s), a inne programy trafiają do pliku stronicowania. Poprawka: pliki od 64 MB na Windows idą przez `CopyFileEx` z `COPY_FILE_NO_BUFFERING` (`UnbufferedCopy`, jak Eksplorator i `robocopy /J`). Gdy system odmówi (np. plik otwarty do zapisu przez inny program), zostaje zwykła kopia. Zwykła kopia (Linux i zapasowa ścieżka) robi `Flush(true)` co 64 MB.
   - Sprawdzone: test na prawdziwych plikach 13/13 (200 MB przez `CopyFileEx`, 202 kroki postępu, te same bajty, czas modyfikacji i atrybut ukryty zachowane, przerwanie bez plików tymczasowych, plik otwarty do zapisu kopiowany zwykłą drogą, dwie linie opisu). Na dysku USB do sprawdzenia przez właściciela: równa prędkość i brak przycięć.

Test ręczny punktów 7 i 8:

1. ▶ przy dużym zadaniu, w trakcie analizy i kopiowania klikaj w programie: działa normalnie, okno synchronizacji jest na pasku zadań. Drugie ▶ przy tym samym zadaniu pokazuje to samo okno.
2. Podgląd: „Akcja ▲” w kolorze akcentu, po kliknięciu w „Rozmiar” strzałka przechodzi tam. Dwuklik na wierszu pokazuje element w Explorer3000.
3. Po synchronizacji „Pokaż raport”: tylko nagłówek, tabela i pary, zdanie o pełnym raporcie, płynne przewijanie. „Otwórz w Markdown” otwiera `.md` w domyślnym programie, a „Pokaż plik raportu” zaznacza go w Explorer3000.
4. Ikona historii (na lewo od ⚙): lista od najnowszych, sortowanie nagłówkami, „Pokaż” i „Markdown”, dwuklik, „Folder raportów”. Zadanie z harmonogramu pojawia się po powrocie do okna (wymaga zainstalowanej 1.1, bo harmonogram uruchamia program z Program Files).

Test ręczny punktu 1 (zaliczony): zablokuj dysk (zewnętrzny albo wewnętrzny przez `manage-bde -lock X: -ForceDismount`) → widać „Dysk zablokowany (X:)” z kłódką → kliknięcie → okno BitLockera → po odblokowaniu dysk sam zmienia się na zwykły (bez restartu).

Test ręczny punktu 5: w folderze z kilkoma plikami przeciągnij od pustego miejsca pod listą w górę → zaznaczają się przecięte wiersze. Przeciągnij od kolumny „Data” niezaznaczonego pliku → prostokąt. Przeciągnij za nazwę → przenoszenie plików jak dotąd. Długa lista: przeciągnij poza dolną krawędź → lista przewija się i zaznacza dalej. Z Ctrl → dokłada do zaznaczenia.

## Synchronizacja folderów (uproszczony FreeFileSync), v1.0.0

Właściciel używał FreeFileSync tylko do listy zadań uruchamianych jednym kliknięciem. Teraz robi to Explorer3000. Decyzje właściciela: lista na dole panelu ulubionych, przy zmianie po obu stronach wygrywa nowszy (starszy do kosza), import z FFS od razu.

- **Core (`Services/Sync`):**
  - `SyncEngine`: skan obu stron, plan i wykonanie. Porównanie jak FFS „czas i rozmiar”, z tolerancją 2 s. Kopia idzie najpierw do `*.e3sync.tmp` obok celu, potem stara wersja trafia partiami do kosza (`ISyncTrash`) i nowa ją zastępuje. Czas modyfikacji jest zachowany. Dowiązania i junctiony są pomijane, pliki chmurowe (reparse bez celu) kopiowane.
  - Obustronna pamięta stan po ostatniej synchronizacji w `<config>/Sync/<id>-<hash par>.state.json`. Zmiana wygrywa z usunięciem. Bez stanu (pierwszy raz) wygrywa nowszy.
  - Zabezpieczenia (para pomijana z błędem): folder źródłowy nie istnieje, foldery leżą jeden w drugim, w lustrzanej źródło jest puste, a cel nie, w obustronnej jedna strona nagle pusta, a w stanie były pliki. Folder z wykluczoną zawartością nie jest usuwany w całości.
  - `SyncFilter`: wykluczenia w składni FFS (`\Folder\`, `*\thumbs.db`, `*.tmp`, `\` i `/` traktowane tak samo).
  - `FfsImport`: `.ffs_gui` i `.ffs_batch`, rozpoznaje lustrzaną (`Differences` wszystko w prawo), obustronną i „Uaktualnij” (`Changes`). Ostrzega, gdy kilka par pisze do tego samego folderu (tak jest w zadaniu „LLM” właściciela).
  - `SyncRunner`: blokada zadania (plik `.lock`, to samo zadanie nie biegnie dwa razy), status ostatniego uruchomienia (`.status.json`, osobno od config.json, żeby harmonogram nie nadpisywał konfiguracji) i log (`.log`, przycinany do ~1 MB).
- **Windows:** sekcja „Synchronizacja” w `FavoritesPanel.Sync.cs`. ▶ otwiera `SyncRunDialog` (analiza → podgląd → postęp → podsumowanie). „+” daje nowe zadanie (`SyncJobDialog`) albo import FFS. Harmonogram (`SyncScheduler`) działa przez COM `Schedule.Service`, bo `schtasks` wypisuje nazwy w OEM i psuje polskie znaki. Wpisy są w `\Explorer3000\`, z `InteractiveToken`, bez administratora, ze `StartWhenAvailable` (nadrabia przegapione). `--sync <id>` uruchamia się bez okna, z ikoną przy zegarze (menu „Przerwij”), a błąd pokazuje dymek.
- **Linux:** to samo w Avalonii (`FavoritesPanel.Sync.cs`, `SyncWindows.cs`). Harmonogram: `crontab` z wierszami `# explorer3000-sync:<id>` i `DBUS_SESSION_BUS_ADDRESS` dla powiadomień, a „przy logowaniu” to plik `~/.config/autostart/explorer3000-sync-<id>.desktop`. Błąd daje `notify-send`.

**Druga runda (po pierwszych testach ręcznych właściciela):**

- Panel: „Ulubione” (z ozdobną zieloną belką nad nagłówkiem) i „Synchronizacja” to dwa okienka rozdzielone zieloną belką (podział w `SyncPaneRatio`, domyślnie pół na pół). Nagłówek „Ulubione” stoi na górze przy przewijaniu. Kliknięcie w „Synchronizacja” zwija sekcję do samego nagłówka na dole (`SyncCollapsed`).
- Zadanie: kliknięcie otwiera edycję, ▶ po prawej uruchamia (jak skrypty w ulubionych), kolejność zmienia się przeciąganiem.
- ⚙ w nagłówku sekcji: dwa domyślne katalogi kopii (`SyncTargets`). Prawy klik na folderze → „Dodaj do synchronizacji…” (na Windows wbudowana pozycja `addSync` w edytorze menu) otwiera kreator: lustrzana, folder po lewej, `<katalog 1>\<nazwa folderu>` po prawej. W kreatorze przyciski „Kopia do:” dla obu katalogów.
- Harmonogram: dowolnie wiele terminów na zadanie (`Schedules`, stare pojedyncze `Schedule` przechodzi samo), doszło „co X godzin / minut” (5, 10, 15, 30 min, 1, 2, 3, 4, 6, 12 h). Windows: jedno zadanie z wyzwalaczem na każdy termin. Linux: wiersz crontab na każdy termin.
- Błąd z testów (obustronna po usunięciu pliku w B pokazywała „zsynchronizowane”): to było zabezpieczenie „jedna strona nagle pusta” z mylącym tytułem. Teraz tytuł mówi „Wstrzymano”, na pomarańczowo, a przycisk „Synchronizuj mimo to” analizuje jeszcze raz bez tego zabezpieczenia (po potwierdzeniu, z podglądem). Harmonogram dalej zawsze pomija taką parę.
- Górny pasek, od prawej: ★ (ulubione i synchronizacja), układ paneli, ⚙, sortowanie. (Próba z ⚙ w belce tytułu została wycofana na życzenie właściciela. Gdyby wracać do pomysłu: pasek tytułu WPF-UI 3.0.5 zgłasza cały swój obszar jako belkę, więc trzeba własnego hooka `WM_NCHITTEST` dodanego po `ContentRendered`.)
- Nowy rodzaj **Scalanie ⇉** (`SyncMode.Merge`): obustronna bez stanu, więc nic nie wygląda na usunięte. Brakujące pliki idą w obie strony, przy różnicy wygrywa nowszy, nic nie jest usuwane. Nie potrzebuje zabezpieczenia „pusta strona”. Import FFS: „Differences” z kopiowaniem w obie strony i „Changes” z wyłączonym usuwaniem dają scalanie.
- ⚙ → „Pomoc - jak korzystać…”: okno z tematami (treść wspólna w `Core/Services/HelpContent.cs`) i tabelą skrótów.
- Ulubione: „kopia” stoi w jednej kolumnie także w wierszach bez ▶.

Sprawdzone automatycznie:

- logika Core 71/71 (scalanie, filtr, lustrzana, uaktualnij, obustronna w trzech przebiegach, zabezpieczenia i ich obejście, scenariusz właściciela z usunięciem w B, migracja `Schedule` → `Schedules`, opisy terminów, `NewJobFor`, import wszystkich 10 zadań FFS właściciela),
- Windows: rejestracja zadania z czterema wyzwalaczami (codziennie, co 15 min, co tydzień, przy logowaniu) i polską nazwą, bez administratora, i jego usunięcie; `--sync` na zbudowanym programie (kopia, Kosz z poprawną lokalizacją, status, log),
- Linux w WSL: crontab z kilkoma wierszami na zadanie (`0 12 * * *`, `*/15 * * * *`, `0 * * * *`, `0 */6 * * *`, `30 7 * * 5`), zmiana i usunięcie tylko swoich wierszy (pusty crontab znika), autostart i `--sync`.

**Testy ręczne interfejsu** (Windows zaliczone przez właściciela 2026-12-10, Linux Mint do sprawdzenia przy okazji):

1. Panel: belka zmienia podział i zapamiętuje go, „Synchronizacja” się zwija i rozwija, „Ulubione” zostaje na górze przy przewijaniu długiej listy, „kopia” w jednej kolumnie.
2. Zadanie: kliknięcie = edycja, ▶ = podgląd → Synchronizuj → podsumowanie, przeciąganie zmienia kolejność.
3. ⚙ sekcji → dwa katalogi; prawy klik na folderze → Dodaj do synchronizacji → po prawej `<katalog>\<folder>`; przycisk „Kopia do:” drugiego katalogu.
4. Obustronna: usuń plik w B → ▶ → „Wstrzymano” (na pomarańczowo) → „Synchronizuj mimo to” → podgląd usunięcia w A → wykonanie.
5. Harmonogram: „codziennie 12:00” + „co 15 minut” → `taskschd.msc` → Explorer3000 → jedno zadanie z dwoma wyzwalaczami; usunięcie terminów usuwa wpis.
6. Górny pasek: ★ przy prawej krawędzi, ⚙ między układem paneli a sortowaniem, ⚙ → Pomoc.
7. Scalanie: plik usunięty po jednej stronie wraca z drugiej, nowszy wygrywa.
8. Linux Mint: to samo, plus `crontab -l`.
Wszystkie cztery rodzaje sprawdzone też w obu kierunkach na prawdziwych folderach (`C:\DEV\test-*` i Ubuntu w WSL), 99/99 na każdym systemie. Właściciel zdecydował, że z synchronizacją projekt wychodzi jako 1.0.0 (zamiast 0.9.0).

## Pomysły na przyszłość (niezaplanowane, do decyzji właściciela)

1. Synchronizacja, jeśli okaże się potrzebne: wersjonowanie zamiast kosza (folder z datą), timer `systemd --user` zamiast crona (nadrabia przegapione uruchomienia), filtr „uwzględnij” z FFS.

## Zrobione w v0.7.0 i v0.8.0 (wszystko przetestowane ręcznie)

1. **Port PR #10 na Linuksa: PR #12, scalony. Przetestowany ręcznie na Mincie 22.3, wszystko działa.**
   - Ctrl+Z: stos cofania w `Ops` (kosz, przeniesienie, kopiowanie, do 20 operacji) i dymek „Cofnij” po każdym przeniesieniu i kopiowaniu. Kosz freedesktop nie ma limitu czasu, więc każde usunięcie na stosie da się cofnąć.
   - Wyszarzenie wyciętych plików (styl wiersza: `Opacity` ↔ `FileItem.IsCut`). Schowek plików jest wewnętrzny, więc przy aktywacji okna `Ops.CheckClipboard` sprawdza tekst w schowku systemu. Gdy ktoś skopiował coś innego, wyszarzenie i schowek plików znikają.
   - Podświetlenie folderu przy przeciąganiu (styl wiersza: `Background` ↔ `FileItem.IsDropTarget`). Widać je.
   - Ulubione: znacznik „kopia” z obrysem, przeciąganie wierszy (format `application/x-explorer3000-favorite-index`, działa pod X11), `Refresh` przebudowuje tylko przy zmianie. Zdarzenia przeciągania w Avalonii tylko się wynurzają, więc procedury tunelowe na nich nigdy się nie wywołają.
   - Sortowanie: przycisk „⇅ Najnowsze ▾”, `SortPrefs` przy nawigacji i kliknięciu w nagłówek, „Domyślne sortowanie w tym folderze” w menu nagłówka. Aktywny nagłówek jest w kolorze akcentu, a strzałka jest osobnym elementem, żeby wąska kolumna nie ucinała jej.
2. **Wydanie v0.7.0** (Windows i Linux razem): wersja w `.csproj`, `build-linux.sh` i `build.yml` jest już podbita (PR `chore/v0.7.0`). Po scaleniu tag `v0.7.0` robi właściciel repo.
3. Kosmetyka: wąskie panele (np. 3x3 z otwartymi ulubionymi). Zrobione w `fix/narrow-pane-header`: `FitHeader` w `FilePane` (Windows i Linux) najpierw skraca „Dyski ▾” do „▾” (tylko Windows), potem chowa odśwież, dom i szukaj, aż pole ścieżki ma ≥ 110 px. Linux sprawdzony na zrzutach (panele 320 i 200 px), Windows tylko w CI.
4. **Aktualizacje tar.gz i AUR** (`feat/linux-tarball-update`): `LinuxUpdates.DetectMethod` rozpoznaje sposób instalacji (`dpkg -S` → deb, `pacman -Qo` → AUR, układ folderu z `LICENSE` i `explorer3000.desktop` → tar.gz). Tar.gz pobiera archiwum, sprawdza SHA-256, rozpakowuje do `.explorer3000-update` obok folderu programu (`TarFile` odrzuca ścieżki z `../`), podmienia folder przez `.explorer3000-old` z wycofaniem przy błędzie i restartuje się z tego samego miejsca. Folder tylko do odczytu i AUR dostają podpowiedź zamiast przycisku „Zainstaluj”. Sprawdzone: program testowy na prawdziwym archiwum 0.7.0, uszkodzonym i złośliwym (11/11), oraz ręcznie 0.6.9 → 0.7.0 z tar.gz.
5. **Wydanie v0.8.0** (PR `chore/v0.8.0`): Linux dostaje wspólny schowek z innymi menedżerami plików (#15), Avalonię 12 z przeciąganiem między programami (#16), okno polecanych programów (#17) i aktualizację tar.gz (#18). Wersja w `.csproj`, `build-linux.sh` i `build.yml` podbita. Wydane, testy ręczne zaliczone (aktualizacja na Windows i Linux, schowek z innymi menedżerami plików, przeciąganie między programami, polecane programy, wąskie panele na Windows). Systemowe menu kontekstowe na Linuksie odrzucone przez właściciela.

## Zasady pracy

- Każda funkcja na osobnej gałęzi z PR do `main`. Scalanie i tagowanie wydań (`vX.Y.Z` uruchamia `release.yml`) robi właściciel repo.
- Przed scaleniem sprawdzić, że PR ma bazę `main` (`gh pr view --json baseRefName`). PR utworzony na bazie innego PR scali się do jego gałęzi, a nie do `main`.
- Commit i push dopiero po sprawdzeniu, że poprawka działa.
- Przed testami zrobić kopię konfiguracji użytkownika (`%APPDATA%\Explorer3000\config.json` albo `~/.config/Explorer3000/config.json`), a po testach ją przywrócić. Nie wysyłać globalnych klawiszy i nie zabierać fokusu, gdy użytkownik pracuje.
- Diagnostyka na Linuksie: `explorer3000 --diag`.
