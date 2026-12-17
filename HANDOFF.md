# HANDOFF: dalsze prace (stan na 2026-12-17: wydane 1.3.0, faza 1.4 - udostępnianie folderów w sieci lokalnej)

## W toku: faza 1.4 (gałąź `feat/v1.4` od `main` po 1.3.0, jedno wydanie 1.4.0 na końcu)

- Plan, decyzje i wyniki próby: [docs/PLAN.md](docs/PLAN.md). Kolejność FTPS → SMB → HTTPS (strona dla telefonów z kodem QR); SFTP odrzucone; wbudowane serwery działają tylko przy działającym programie.
- `<Version>` w obu projektach, `app.manifest`, `build-linux.sh` i `build.yml` = 1.4.0 (tagi testowe: `v1.4.0-experimental.N`).
- Gałąź utworzona z `origin/main` (`b36ede2`) + przeniesione commity, których nie było w PR #27: PlaceholderText w oknie wyboru folderu (Linux), HANDOFF, plan 1.4, krok 0. Gałąź **nie śledzi** `origin/main` (pierwszy push: `git push -u origin feat/v1.4`).
- Krok 0 (próba) - zrobiony: FubarDev.FtpServer 3.1.2 + nakładki `TlsGuard` / `JailFs` (kod w `docs/krok0-ftps/`), Kestrel do HTTPS, QRCoder 1.9.0. Decyzje: Kestrel; reguła zapory w instalatorze, zapas w programie.
- **Krok 1 (Core) - część FTPS zrobiona (2026-12-17):** `Models/SharedFolder.cs` (`AppConfig.SharedFolders`, bez haseł; protokół, tylko odczyt domyślnie, logowanie hasłem / gość, port 0 = domyślny 2121 / 8443, „uruchamiaj razem z programem” domyślnie wyłączone; gość nigdy nie zapisuje - `Writable`). `Services/Sharing/`: `LanFilter` (10/8, 172.16/12, 192.168/16, link-local, ULA, loopback; CGNAT 100.64/10 celowo poza) i `LanAddresses` (IPv4 kart fizycznych, najpierw z bramą, bez WSL / Hyper-V / Docker / VPN), `ShareCertificate` (samopodpisany RSA 2048 na 5 lat, `udostepnianie/certyfikat.pfx` w folderze ustawień, hasło PFX w magazynie systemu `explorer3000/share/certificate`, plik 600 na Linuksie; odcisk SHA256 z dwukropkami), `ShareLog` (500 wpisów w pamięci), `LoginGuard` (opóźnienie 1-5 s, 5 złych w 10 min = blokada adresu na 15 min), `SharePasswords` (16 znaków bez mylących 0/O/1/l/I, porównanie w stałym czasie), `FtpsShareServer` (FubarDev + nakładki z kroku 0: `FtpsGuard` = sieć lokalna, TLS obowiązkowy, blokada, dziennik; `JailFileSystem` = folder, dowiązania, tylko odczyt, nie da się usunąć samego udostępnienia; zajęty port sprawdzany przed startem; ostrzeżenia biblioteki do dziennika, `EXPLORER3000_SHARE_TRACE=1` = wszystko na stderr; porty pasywne 50000-50100), `ShareManager` (start / stop / stan / dziennik / hasła / autostart / adresy). **Decyzja właściciela (2026-12-17): hasła udostępnień tam, gdzie hasła hostów** (`ShareManager.Secrets` = `Remote.Secrets`): bez hasła głównego magazyn systemu, z hasłem głównym zaszyfrowana baza (także hasło certyfikatu). Start udostępnienia przy zablokowanej bazie = okno odblokowania (`VaultSecretStore.EnsureUnlocked`, odczyt w `Task.Run`, bo w wątku UI okno się nie pokaże); anulowanie = stan „Nie działa” z powodem „Baza haseł jest zablokowana…”, certyfikat nie jest wtedy wymieniany. Autostart pyta raz dla wszystkich udostępnień. Włączenie hasła głównego przenosi też hasła udostępnień i certyfikatu (`HostsVault.KnownTargets(db, extra, shares)`). „Zapisane hasła” pomija `explorer3000/share/…` (w magazynie systemu i w bazie).
  - **Pełny eksport = kopia całego programu (decyzja właściciela 2026-12-17, zrobione):** „Eksportuj pełną kopię” (i automatyczne kopie z harmonogramu) zawiera teraz też `config.json` (`HostsBundleContent.Config`, bez tymczasowych obszarów - `ConfigService.Serialize`) oraz hasła udostępnień i certyfikatu. Import pełnej kopii z ustawieniami po zaimportowaniu hostów pyta „Przywrócić ustawienia programu?” (liczby obszarów / zadań / udostępnień); tak = obecny plik zostaje jako `config.json.przed-przywroceniem`, nowy zapisany, `ConfigService.Frozen` (zamknięcie nie nadpisze go starym stanem z pamięci), ponowne uruchomienie programu. Stare kopie bez ustawień importują się jak dotąd. Test agenta: 83/83 (kopia ma config i hasło udostępnienia, po zaszyfrowaniu i odszyfrowaniu te same udostępnienia bez tymczasowych obszarów, przywrócenie hasła i pliku z kopią poprzedniego, zapis wstrzymany, stara kopia bez ustawień). **Test ręczny:** eksport → import na drugim profilu (`EXPLORER3000_CONFIG_DIR`) → restart z obszarami i zadaniami z kopii.
  - Znalezione przy teście w WSL: biblioteka przy każdym połączeniu tworzy `CultureInfo("en")` (domyślny katalog tłumaczeń) - przy niezmiennej kulturze (bez libicu) każde połączenie padało bez powitania. Własny `PlainCatalogLoader`. Program na Linuksa ma ICU (zależność .deb), ale tak jest pewniej.
  - Testy agenta (konsola `sharetest` poza repo, z odwołaniem do Core i do frameworka ASP.NET Core - biblioteka FTP działa obok przyszłego Kestrela): **69/69 na Windows i 69/69 w WSL (Linux)**, potem z hasłem głównym **78/78 na Windows** (przeniesienie haseł przy włączaniu, zablokowana baza + anulowanie, ten sam certyfikat, autostart pyta raz, start po odblokowaniu i logowanie hasłem z bazy, „Zapisane hasła” bez udostępnień) - filtr sieci, adresy, blokada z udawanym zegarem, hasła, certyfikat (zaszyfrowany PFX, ten sam odcisk z pliku), start, zajęty port, bez TLS 530, dane bez TLS 521, złe hasło 530, nazwa bez wielkości liter, polskie nazwy, junction / dowiązanie do folderu nadrzędnego ukryte i nieprzechodnie, ucieczki (`..`, `C:`, `\`, ścieżki bezwzględne), blokada po 5 złych hasłach (421), dziennik, gość (lista, pobieranie, brak zapisu / usuwania / zmiany nazwy), brak hasła, brak folderu, normalizacja configu, JSON bez pól wyliczanych.
  - Dalej w kroku 1 / 2: interfejs (okno udostępnienia, sekcja „Udostępnione” w pasku, menu folderu), wywołanie `ShareManager.StartAutoAsync` przy starcie i `StopAllAsync` przy zamknięciu, reguła zapory w instalatorze (Inno) i zapas w programie, profil sieci Publiczna na Windows.
- **Poprawka paska obszarów (prośba właściciela 2026-12-17, Windows; Linux tak samo):** przy wielu obszarach pasek przewijania nachodził na nazwy, a ostatnia zakładka dochodziła do „Analizy zajętości”. Teraz: bez paska przewijania, kółko myszy przewija w poziomie, strzałki ‹ › tylko przy nadmiarze i tylko w stronę, w którą da się przewinąć, „+” zawsze widoczny (przy kilku obszarach zaraz za zakładkami), odstęp 14 px przed ikonami i między › a „+”, aktywny obszar zawsze cały w widoku (też po zmianie rozmiaru okna). Windows sprawdzony zrzutem (12 obszarów z aktywnym ostatnim i środkowym, 3 obszary); Linux tylko zbudowany - **do testu na Mincie**. Przy okazji Linux: `PlaceholderText` zamiast przestarzałego `Watermark` w oknie „Przejdź do folderu”.
- `I18n check`: 0 problemów; „NIEUŻYWANE common.json: OK” było już przed fazą 1.4 (klucz zostawiony - może być używany jako kod statusu).

## Faza 1.3 (wydana jako 1.3.0)

- Gałąź z `main` po wydaniu 1.2.0; `<Version>` w obu projektach i domyślna wersja w `build-linux.sh` = 1.3.0 (tagi testowe: `v1.3.0-experimental.N`).
- Plan = backlog niżej („Backlog na wersję 1.3”): synchronizacja z lokalizacjami zdalnymi (krok 4 z 1.2), odłożone testy C/D/E (`bledy.log` na Linuksie wydany w 1.2.1).
- **2026-12-16: właściciel dorzucił do 1.3 (przed synchronizacją zdalną): wersja angielska i odstęp w oknie folderu.**
  - Odstęp wokół listy plików - zrobione (`bae54fc`, oba systemy): lista w obramowaniu z odstępem 8/2/8/16 px, obsługa myszy na obramowaniu, więc PPM w odstępie = menu bieżącego folderu, LPM = odznaczenie / prostokąt. Do testu ręcznego (Windows i Mint): PPM w odstępie przy pełnej liście, prostokąt zaczęty w odstępie, upuszczanie plików w odstępie, zmiana nazwy w miejscu.
  - Język (decyzje właściciela): zmiana po ponownym uruchomieniu; tłumaczymy wszystko (interfejs, komunikaty Core, pomoc, poradnik chmury, dzienniki, `bledy.log`); nazwy techniczne zostają (`.explorer3000-kosz`, `.e3k-part`, flagi wiersza poleceń). Domyślnie język systemu (polski tylko przy polskim systemie).
  - Mechanizm (zrobione): Core `Localization/L.cs` - `L.T("tekst")`, `L.T($"… {x} …")` (własny handler interpolacji: kluczem jest polski wzorzec z `{0}`, formaty `{0:N0}` zostają), `L.F`, `L.Pl(n, jeden, kilka, wiele)` (słownik: `"plik|pliki|plików": "file|files"`; stare `SyncPreview.Pl` / `DiskUsageView.Pl` wołają `L.Pl`). Słowniki: `src/Explorer3000.Core/Localization/en/*.json` (zasoby osadzone, jeden plik na obszar). `AppConfig.Language` = System / pl / en. Windows: `L.Init` przed i po wczytaniu konfiguracji, ⚙ → „Język / Language”, sekcja na górze kreatora, ponowne uruchomienie flagą `--po-restarcie <pid>` (nowy proces czeka na koniec starego), XAML `{l:T '…'}` (`Services/TExtension.cs`).
  - Narzędzie `tools/I18n` (Roslyn, poza programem): `wrap` (owija polskie napisy w `L.T`, skleja `"a" + "b"`, pomija const / atrybuty / case / porównania i je wypisuje), `review` (napisy bez polskich liter do decyzji), `missing <słownik> <pliki>` (dopisuje brakujące klucze), `check` (braki, puste, niezgodne `{0}`, nieużywane, nieowinięte; `// i18n: bez tłumaczenia` wyłącza napis). Uruchamianie: `dotnet run --project tools/I18n/I18n.csproj -- check`.
  - **Tłumaczenie zrobione (2026-12-16, 7 agentów na obszary, scalone do `feat/v1.3`):** Linux (`ConfigService.InitLanguage()` na starcie, także tryby bez okna, ⚙, kreator, restart); wszystkie napisy owinięte; słowniki `en/<obszar>.json` + `common.json` (205 wspólnych kluczy, jedno tłumaczenie na klucz) + `en/windows/` i `en/linux/` (This PC / Computer, Local Disk / Local drive, typy plików). Zasady i słowniczek: `src/Explorer3000.Core/Localization/GLOSSARY.md`. `check`: 2444 klucze, 0 problemów, 0 nieowiniętych. Poradnik chmury `docs/linux-cloud.en.md`. Instalator Inno dwujęzyczny wg języka systemu, `.desktop` z `[pl]`, opisy pakietów po angielsku. README.md po angielsku, polski w `README.pl.md` (decyzje właściciela).
  - Zmiany zachowania przy okazji (do przejrzenia w teście): liczebniki przez `L.Pl` (po polsku teraz „2 hosty”, „1 folder”); przycisk łączenia grup = „Połącz grupy”; skrót pomocy Alt+↑ = „Do folderu nadrzędnego”; status synchronizacji zapisywany kodem, raport rozpoznaje nagłówki w obu językach; „Ten komputer” wpisane w pasek adresu działa w obu językach. Zostają po polsku: nazwy zapisane przez użytkownika, folder `Ulubione`, zadanie w Harmonogramie zadań, „Otwórz za pomocą / Wyślij do / Nowy” (natywne menu Windows).
  - **Testy ręczne (właściciel, Windows i Mint):** odstęp (wyżej); kreator: wybór języka i restart; ⚙ → Język / Language → restart w nowym języku (pojedyncza instancja nie blokuje); angielskie teksty mieszczą się w oknach i menu (dłuższe od polskich rzadko, ale sprawdzić okna hostów, synchronizacji, kreator); pomoc i poradnik chmury po angielsku; instalator na angielskim systemie; po przełączeniu z powrotem na polski wszystko po polsku.
- Prośba właściciela (2026-12-16): „Pokaż w folderze” z przeglądarki otwiera Explorer3000 w dobrym folderze, ale bez zaznaczonego pliku. Windows: przeglądarka woła `SHOpenFolderAndSelectItems`, a nasz czasownik `Directory\shell` dostaje tylko folder (`%1`) - zaznaczenie ginie w systemie. Rozwiązanie wymaga rejestracji okna w `IShellWindows` (jak projekt regshellwindow / Directory Opus) - osobny krok z rozpoznaniem. Linux: usługa D-Bus `org.freedesktop.FileManager1.ShowItems` (przeglądarki jej używają) - prostsze, mamy już serwer D-Bus portalu. `OpenExternal` już umie zaznaczyć plik, gdy dostanie ścieżkę pliku. Decyzja: najpierw Windows, „tylko pewna metoda” (bez zgadywania pliku); **zrobione (Windows, scalone `013f784`)**: `Services/ShellWindowRegistration.cs` rejestruje okno w `IShellWindows` z folderem aktywnego panelu (tylko gdy Explorer3000 jest domyślnym eksploratorem, tylko foldery lokalne; przy zmianie folderu rejestracja od nowa, bo system czeka na nową rejestrację; po restarcie Eksploratora `TaskbarCreated`). System woła `IShellView::SelectItem` → `NavigateTo(selectName)`. Test bez okna przeszedł. **Testy ręczne:** Chrome/Edge/Firefox „Pokaż w folderze” przy: Explorer3000 zamknięty; otwarty na Pobranych; otwarty na innym folderze; praca w tle (okno schowane); po restarcie Eksploratora; Explorer3000 nie domyślny (ma otwierać Eksplorator Windows); „Otwórz lokalizację pliku” z menu Start. Test właściciela 2026-12-16: Vivaldi - plik nie był zaznaczony: przyczyna - przeglądarka podaje Pobrane jako PIDL znanego folderu (`FOLDERID_Downloads`), a my rejestrowaliśmy PIDL ze ścieżki (`Ten komputer\Pobrane`, {088E3905…}); `ILIsEqual` ich nie łączy, system po 20 s `E_ABORT`. Poprawione (`29525c1` + `0af24ca`): okno rejestruje się pod trzema postaciami PIDL folderu - SHParseDisplayName, znany folder i ILCreateFromPath (tak buduje folder Chromium: Ten komputer\C:\…). **Potwierdzone przez właściciela w Vivaldi (2026-12-16).** Diagnostyka: zmienna `EXPLORER3000_SHELL_TRACE=<plik>` (rejestracja, wywołania systemu, `open-external`, `select`). Linux zrobiony (`bab1509`): `Services/FileManagerBus.cs` - `org.freedesktop.FileManager1` (ShowItems/ShowFolders/ShowItemProperties) w głównym procesie, gdy Explorer3000 jest domyślnym menedżerem plików; nazwa w kolejce z `ReplaceExisting` (od Nemo przejmie, jeśli Nemo pozwala; inaczej po jego zamknięciu); plik aktywacji `~/.local/share/dbus-1/services/org.freedesktop.FileManager1.service` (`--filemanager1`, start jak w tle) zapisywany przy włączeniu, usuwany przy wyłączeniu. Sprawdzone w WSL (dbus-run-session + gdbus). **Test na Mincie:** „Pokaż w folderze” w Firefox/Chrome/Vivaldi przy działającym i zamkniętym Explorer3000; `gdbus call --session --dest org.freedesktop.FileManager1 --object-path /org/freedesktop/FileManager1 --method org.freedesktop.DBus.Peer.Ping` i `busctl --user status org.freedesktop.FileManager1` (kto ma nazwę - jeśli nemo-desktop, nasza czeka w kolejce).
- **Synchronizacja zdalna - zrobiona (2026-12-16, czeka na test ręczny):**
  - Core `Services/Sync/SyncSide.cs`: strona pary = `LocalSide` (dotychczasowy skan z dysku, także UNC i gvfs) albo `RemoteSide` (SFTP/FTP/FTPS przez `Remote`, adres `sftp://użytkownik@host:port/ścieżka`). `SyncEngine` planuje na wpisach jak dotąd; wykonanie: dysk → dysk bez zmian; serwer → dysk = pobranie do `.e3sync.tmp`, data ze źródła, podmiana jak dotąd; dysk → serwer = wysłanie pod `.e3sync.tmp`, stara wersja do kosza na serwerze, zmiana nazwy, data przez SetModified; serwer → serwer przez plik tymczasowy na dysku. Usunięcia na serwerze → `.explorer3000-kosz/<rrrr-mm-dd>/` (decyzja 2), czyszczenie dni starszych niż 30 przy użyciu kosza. Stan obustronnej: klucz z adresu kanonicznego; zapis po ponownym odczycie obu stron, błąd zapisu (np. zerwane połączenie) zostawia poprzedni stan i trafia do dziennika.
  - Decyzje podjęte przy wdrożeniu (do przejrzenia przez właściciela): (1) FTP bez MLSD lub MFMT (`Remote.PreservesTimesAsync`) → para porównuje tylko rozmiar (`SyncPairPlan.SizeOnly`); (2) harmonogram bez okna (`SyncRemoteUnattended`, oba `SyncHeadless`): połączenia z bazy hostów + config, hasła z magazynu systemu, bez pytań - niezaufany klucz / certyfikat albo brak hasła = para wstrzymana z wyjaśnieniem w logu i powiadomieniu; baza hostów z hasłem głównym jest z harmonogramu zablokowana; (3) błąd połączenia przy analizie = para wstrzymana („Nie udało się połączyć z serwerem (…)”), błędy pojedynczych plików w dzienniku; (4) na serwerze nic nie jest usuwane trwale, tylko przenoszone do kosza pary. Nazwy różniące się tylko wielkością liter na serwerze: na Windows druga pomijana z błędem odczytu.
  - UI (oba systemy): „…” przy polu pary → menu „Folder na dysku…” / „Serwer: <nazwa>” (wpisuje adres folderu startowego połączenia, ścieżkę dopisuje się w polu); walidacja w Core `SyncRunner.PairsError` (adresy serwera dozwolone, lewy folder sprawdzany tylko na dysku); „Dodaj do synchronizacji…” także na folderze serwera; „Pokaż lewy/prawy folder” i podgląd otwierają folder serwera w panelu; pomoc - nowa linia w sekcji Synchronizacja.
  - SMB: na Windows to ścieżka UNC, na Linuksie montowanie gvfs - działa jak folder lokalny (bez zmian).
  - Testy agenta (konsola poza repo, `synctest`): SFTP w WSL (openssh, użytkownik `e3ksync`) i pyftpdlib na localhost (FTP z MLSD/MFMT i bez) - 49/49: lustro dysk → SFTP (polskie znaki, spacje, wykluczenia, daty, drugi plan pusty), nadpisanie i usunięcie do kosza na serwerze, czyszczenie dnia sprzed 30 dni, druga stara wersja tego samego dnia „(2)”, SFTP → dysk, obustronna dysk ↔ SFTP (usunięcia w obie strony, stan), SFTP → SFTP, zagnieżdżenie na serwerze, serwer niedostępny, brak połączenia, brak folderu; harmonogram: niezaufany klucz, brak hasła, poprawny; FTP: tryb daty / tylko rozmiar, MFMT, kosz, pobieranie. Regresja dysk ↔ dysk zaliczona.
  - **Testy ręczne (właściciel, Windows i Mint, potem TrueNAS):** okno zadania - menu „…”, wybór serwera, dopisanie ścieżki, zapis; podgląd i synchronizacja z panelu w każdym rodzaju z serwerem po lewej i po prawej; pytanie o klucz / hasło przy pierwszym połączeniu z okna; zadanie z harmonogramu z zapamiętanym hasłem (działa) i bez (wstrzymane, powiadomienie, wpis w logu); „Dodaj do synchronizacji…” na folderze serwera; „Pokaż prawy folder” dla serwera; duży plik i „Przerwij”; FTPS z TrueNAS.
  - Wypchnięte jako `v1.3.0-experimental.3` (`5cc0fbd`); testy ręczne robią testerzy, właściciel potem na testowym TrueNAS. Od tego commita adres autora commitów w repo = noreply GitHuba (GitHub blokuje push z prywatnym adresem).
- **Historia synchronizacji: filtry i strony (prośba właściciela 2026-12-16, zrobione, czeka na test ręczny):** przy kilku zadaniach co 5 minut lista miała ponad 1000 wierszy. Nad listą dwa filtry: okres (cały / dzisiaj / 7 dni / 30 dni) i wynik (wszystkie / udane = „OK” / nieudane = błędy lub przerwane); 100 wierszy na stronę (od najnowszych), w stopce „‹ Strona 1 z N ›” i „Pokazano 1–100 z X (wszystkich: Y)”. Sortowanie kolumną działa w obrębie strony. Wspólna logika: Core `SyncHistoryFilter`. Historia trzyma teraz 30 000 wpisów (było 1000 - za mało na filtr 30 dni), raportów dalej 300 (starsze wiersze bez odnośnika); okno czyta plik tylko po zmianie (`SyncHistory.Stamp`). **Test ręczny (Windows i Mint):** filtry, przejście stron, nowe uruchomienie przy otwartym oknie, sortowanie kolumną.
- **Foldery bez uprawnień (zgłoszenie właściciela 2026-12-16, Mint, `/etc/sftpgo`):** folder wyglądał na pusty, a „Otwórz terminal tutaj” nic nie robił. Przyczyna: `EnumerationOptions.IgnoreInaccessible = true` przy wczytywaniu folderu (bez rekurencji) chowa brak dostępu do samego folderu (sprawdzone w WSL: 0 wpisów zamiast `UnauthorizedAccessException`). Poprawione na obu systemach (`8e6c16c`): komunikat „Brak uprawnień do tego folderu.”; Linux: terminal sprawdza prawo wejścia (`access X_OK`) i pokazuje powód, gdy się nie uda (`Dialogs.OpenTerminal`).
- **Okno administratora na Linuksie (decyzja właściciela 2026-12-16: „jak Nemo”, nowe okno jako root):** `Services/AdminMode.cs`. „Otwórz jako administrator” w menu folderu (panel i pasek boczny) i przycisk pod komunikatem o braku uprawnień → `pkexec <program> --administrator` (systemowe okno hasła). pkexec czyści środowisko, więc DISPLAY / XAUTHORITY (albo `~/.Xauthority`) / WAYLAND_DISPLAY / XDG_RUNTIME_DIR i folder konfiguracji użytkownika idą jako argumenty; proces roota ustawia je `setenv` (X11 czyta środowisko natywne). Root ma własną konfigurację `~root/.config/Explorer3000-administrator` z kopią `config.json` użytkownika przy każdym starcie (bez plików roota w katalogu użytkownika). W oknie roota: czerwony pasek „Tryb administratora…”, tytuł „Explorer3000 - administrator”; bez pojedynczej instancji, zasobnika, FileManager1, harmonogramu, kreatora i sprawdzania aktualizacji. Bez pliku polkit (pkexec pyta o uruchomienie programu ogólną akcją). Sprawdzone w WSL bez okna (`--diag`): root z flagą bierze swoją konfigurację, zwykły użytkownik z flagą - nie. **Test na Mincie:** `/etc/sftpgo` → komunikat + przycisk → hasło → okno roota w tym folderze; tworzenie pliku, edycja, usuwanie; anulowanie hasła (nic się nie dzieje); terminal w folderze bez uprawnień (komunikat); język i motyw jak u użytkownika; drugie okno administratora obok pierwszego.
- **Serwery: wykrywanie protokołu na porcie i pomoc przy błędach (prośba właściciela 2026-12-16; decyzja: „przy błędzie i w oknie”).** Powód: połączenie ustawione jako FTPS na porcie SFTPGo (2022, SFTP) po prostu „nie działało”. Core `Services/RemoteProbe.cs`: rozpoznaje usługę po powitaniu (SSH-2.0 = SFTP; 220 + FEAT z AUTH TLS = FTP/FTPS jawne; milczy, a po TLS 220 = FTPS niejawne; TLS bez FTP = np. HTTPS; zamknięty / brak odpowiedzi), bez logowania. (1) Przed pierwszym połączeniem (SFTP i FTP, zanim padnie pytanie o klucz, certyfikat i hasło) szybkie sprawdzenie powitania: pewnie inny protokół → `RemoteProtocolMismatchException`, port zamknięty → komunikat od razu; brak odpowiedzi rozstrzyga właściwe połączenie (dłuższy limit). Wynik pamiętany na czas działania programu (adres, port, protokół). (2) Po nieudanym połączeniu (błąd sieci / protokołu) pełne sprawdzenie z TLS i zrozumiały komunikat. (3) Panel: pod komunikatem przycisk „Zmień na SFTP i połącz” (`RemoteProbe.Apply`: protokół, czyści zaufany klucz / certyfikat, poprawia logowanie, zapis przez `ConnectionChanged`, otwiera ten sam folder pod nowym adresem). (4) Okno sposobu połączenia: „Wykryj” przy protokole (sprawdza port hosta i ustawia protokół). „Rodzaj” = „Pliki (SFTP, FTP, FTPS)” (wcześniej „Pliki (SFTP)” nad wybranym FTPS). Testy agenta (konsola, WSL sshd + pyftpdlib): SSH, FTP, zamknięty port, FTPS→SSH i SFTP→FTP bez pytań o hasło, zamknięty port bez pytań, poprawny FTP dochodzi do pytania o hasło, Apply - 9/9; regresja `synctest` 49/49.
- **SFTP: logowanie hasłem także przez keyboard-interactive (zgłoszenie właściciela: konto test-ro w SFTPGo, „ssh” w terminalu działa, program odrzuca hasło).** Program wysyłał hasło tylko metodą `password`; serwer, który jej nie przyjmuje (SFTPGo pozwala ją wyłączyć dla użytkownika), odrzucał logowanie, a klient ssh przechodził przez `keyboard-interactive`. Teraz obie (odpowiedź hasłem na pytanie o hasło). Sprawdzone w WSL: sshd z `PasswordAuthentication no` dla użytkownika testowego - logowanie po jednym pytaniu. **Do potwierdzenia przez właściciela na test-ro.**
- Menu folderu serwera: „Dodaj do synchronizacji…” (`665db31`). Pasek stanu panelu z folderem serwera: „Zalogowano jako użytkownik@host (SFTP)” (prośba właściciela: kilka kont na jednym serwerze).
- **Własne okno wyboru folderu i zamiana stron pary (prośba właściciela 2026-12-16; decyzje: „Dysk i serwery”, „Wszędzie”).** W oknie zadania synchronizacji strzałka między folderami to przycisk ⇄ (zamienia lewy i prawy). Systemowe okno wyboru folderu (Eksplorator / portal) zastąpione własnym: Core `Services/FolderPicker.cs` (miejsca, podfoldery lokalne i zdalne, folder nadrzędny, ścieżka wpisana ręcznie, nowy folder), Windows `Dialogs/FolderPickerDialog.cs`, Linux `Ui/FolderPickerWindow.cs`. Po lewej Ten komputer i dyski / punkty montowania, folder domowy, Pulpit, Dokumenty, Pobrane, przypięte, a w synchronizacji także serwery z Hostów (łączy się przy wejściu, może zapytać o hasło); po prawej podfoldery (dwuklik / Enter wchodzi, Backspace w górę); „Wybierz” bierze zaznaczony podfolder albo bieżący. W synchronizacji zastępuje menu „Folder na dysku… / Serwer: …”. Użyte też w: domyślnych katalogach kopii, folderze kopii bazy hostów, edytorze menu (Windows) i folderze domowym obszaru (Windows). Test logiki w konsoli 25/25. **Test ręczny (Windows i Mint):** każde z miejsc, wejście na serwer, nowy folder lokalnie i na serwerze, wpisanie ścieżki, folder bez uprawnień, ⇄.
- **Test właściciela 2026-12-17 (Windows, build lokalny z `aae258a`):** zaliczone - wykrywanie protokołu („Wykryj”), keyboard-interactive (test-ro), pasek stanu i „Dodaj do synchronizacji…”, synchronizacja z serwerem, historia z filtrami, ⇄. Poprawki po teście (czekają na ponowny test):
  - Okno wyboru folderu ma wyglądać jak główne okno: po lewej teraz **ten sam `Sidebar`** co w głównym oknie (konstruktor `Sidebar(cfg, picker: true, hosts: allowRemote)`, oba systemy): rozwijane sekcje, kolejność, Przypięte, Hosty z polem „Szukaj hosta…”; w trybie okna wyboru bez menu kontekstowych (tunelowy prawy klik, pole tekstowe zostaje), klik w host = jego pliki (host bez plików wyszarzony), zdarzenia globalne odpinane przy zamknięciu (`Detach`). Po prawej karta jak panel plików (`DialogBase.Card` / `Look.Framed`) z folderami i szarymi plikami z rozmiarem (`FolderPicker.ListAsync(includeFiles)`), nad nią „Szukaj w tym folderze…” (`FolderPicker.Matches`), do 3000 wierszy. Zwinięcie sekcji w oknie zapisuje config przy zamknięciu. `FolderPicker.Places` nie jest już używane przez okna.
  - Komunikat „albo użyj przycisku poniżej” w oknie z paska bocznego (tam nie ma przycisku): treść wyjątku bez wzmianki o przycisku; pasek boczny pyta „Zmienić protokół na SFTP w ustawieniach hosta i połączyć?” (Windows Tak/Nie, Linux „Zmień na SFTP i połącz”) i po zgodzie `RemoteProbe.Apply` + połączenie.
  - Okno hosta: lista „Sposoby połączenia” w karcie (ramka i tło jak panele) i wyższa (184 px = 4 sposoby).
  - Ponowny test 1-4 zaliczony (Windows).
- **Zgłoszenie 2026-12-17: „synchronizacja z harmonogramu nie zadziałała, a raport mówi OK”.** Zadziałała (00:10 wysłała 2 PDF-y na serwer, 00:15 obie strony po 11 elementów); panel serwera pokazywał stan sprzed synchronizacji, bo folder serwera nie zgłasza zmian. Uwaga do czytania dziennika: „Skopiowano X” podaje **cel**. Zrobione (decyzja właściciela „rób”):
  - Odświeżanie paneli serwera w tle (Core `RemoteAutoRefresh`, `FilePane.RefreshIfRemote`, oba systemy): co 30 s przy aktywnym oknie, po powrocie do okna i po każdej synchronizacji (obserwator `Sync/history.jsonl` - łapie też uruchomienia z harmonogramu w osobnym procesie). Tylko przy otwartej sesji i bez trwającego przesyłania (nigdy nie pyta o hasło); przez licznik obserwatora, więc czeka na koniec zmiany nazwy w miejscu, zachowuje zaznaczenie, a bez zmian nie przebudowuje listy.
  - Przepinanie zadań harmonogramu (Core `Sync/SchedulerTarget`, test 14/14): zadania uruchamiają zainstalowany program, chyba że uruchomiony jest od niego nowszy; bez instalacji - bieżący. Windows: instalacja z wpisu odinstalowania Inno (`{AppId}_is1` → InstallLocation, HKCU/HKLM, 64/32), wersja z FileVersion; przy starcie (wątek STA, COM) `CleanOrphans` (wpisy „Synchronizacja … (id)” bez zadania z terminem - wcześniej tylko Linux; tak zniknęło osierocone „test-a” z buildu Debug, które codziennie kończyło się kodem 2) i `Retarget` (zadania z innym plikiem zapisane od nowa; brakujących nie tworzy). Linux: pakiet = `/usr/bin/explorer3000` znany dpkg-query / pacman (wersja stamtąd), proces z pakietu zawsze zapisuje `/usr/bin`; `Retarget` po `MigrateFromCron` porównuje ExecStart / Exec / wiersz crona. Instancja z `EXPLORER3000_CONFIG_DIR` niczego nie rusza (oba systemy). Sprawdzone na Windows: 5 zadań przepiętych na bieżącą wersję testową (1.3.0 > zainstalowane 1.2.1), „test-a” usunięte. Linux tylko zbudowany.
  - Skutek na komputerze właściciela: do instalacji 1.3.x zadania uruchamiają wersję testową ze scratchpadu (nowsza od 1.2.1); zainstalowane 1.2.1 nie ma tego kodu, więc po usunięciu scratchpadu zadania nie zadziałają, dopóki nie zainstaluje się 1.3 (np. experimental.6) - wtedy instalacja (ta sama wersja) przejmie je przy starcie.
  - Test właściciela (Windows): odświeżanie i przepinanie zaliczone.
- **FTPS: „425 … TLS session of data connection not resumed” (zgłoszenie właściciela 2026-12-17, host FurrPuffX3D = FileZilla Server 1.13.1, Mint; decyzja: „automatyczne przełączanie na GnuTLS”).** Przyczyna: FileZilla Server (także vsftpd z `require_ssl_reuse`) wymaga, żeby połączenie danych wznowiło sesję TLS połączenia sterującego; .NET `SslStream` (domyślny w FluentFTP) tego nie robi - odtworzone poza programem przy TLS 1.2, 1.3 i domyślnych ustawieniach. Zrobione: Core `RemoteFtp.cs` - `Run` rozpoznaje odrzucone połączenie danych (`IsSessionReuseRequired`: kod 425/522/450/534 i „resum”/„reuse” w łańcuchu wyjątków), przełącza serwer (host:port, do końca działania programu, wszystkie pule tego serwera) na GnuTLS (`FluentFTP.GnuTLS` 1.0.40, `CustomStream = GnuTlsStream`) i powtarza operację raz (strumień pobierania / wysyłania wraca na początek). GnuTLS **bez ALPN** - FileZilla zrywa uzgadnianie, gdy klient GnuTLS poda „ftp” (OpenSSL z tym samym ALPN przechodzi). Certyfikat przy GnuTLS oceniamy sami (`SystemPolicy`: łańcuch .NET + `MatchesHostname`), bo GnuTLS zgłasza samopodpisany tylko jako niezgodność nazwy. Biblioteki: Windows - DLL-e GnuTLS z pakietu dołączone w `Explorer3000.csproj` obok programu (poza pojedynczym plikiem; w Core `ExcludeAssets="build"`, więc Linux ich nie ma); Linux - systemowe `libgnutls.so.30`, zależność `libgnutls30` w .deb i `gnutls` w AUR. Testy agenta (konsola w scratchpadzie): serwer testowy wymagający wznowienia - lista, pobranie, wysłanie 5 MB, drugie połączenie od razu przez GnuTLS, ocena certyfikatu, rozpoznawanie błędów 11/11; FileZilla na FurrPuffX3D (tylko odczyt: lista, podfolder, pobranie) 3/3; zwykłe FTP 3/3; `I18n check` 0 problemów. **Windows nie budowany lokalnie (brak SDK WPF) - sprawdzi CI; test ręczny na Windows: FTPS do FurrPuffX3D, czy DLL-e GnuTLS są w folderze instalacji, kopiowanie w obie strony, synchronizacja z FTPS.** **Test właściciela na Mincie (2026-12-17, build lokalny z `6adad1e`): zaliczone** - lista, pobranie, wysłanie w panelu; synchronizacja „192.168.1.37” (lustro `~/Desktop/test` → FTPS) uruchomiona wersją z poprawką: 89 plików, 5 folderów, 3 usunięte do kosza na serwerze, 0 błędów. Uwagi: (1) host miał logowanie „Hasło” z użytkownikiem `anonymous` - harmonogram bez zapamiętanego hasła wstrzymywał parę; właściciel zmienił na „Anonimowo” (decyzja: bez zmiany w kodzie); (2) zadania harmonogramu uruchamiają zainstalowany program (`/usr/bin/explorer3000`), więc do instalacji 1.3.0 dalej dostają 425.
  - Przy okazji (raport po angielsku miał polskie „Usunięto (do .explorer3000-kosz)”): napis interpolowany z samych stałych (`$"… {SyncBin.Name}"`, `const`) kompilator zamienia na stałą, więc wybierane jest `L.T(string)` z kluczem bez `{0}` - brak tłumaczenia, a `I18n check` tego nie widzi. Poprawione na `L.F("… {0} …", stała)`: 4 wpisy dziennika w `SyncEngine` i komunikat TightVNC w `HostLaunch` (Windows). Na przyszłość: wstawki z samych stałych w `L.T($"…")` → `L.F`.
- **Wydane 1.3.0 (2026-12-17, PR #27, tag `v1.3.0` na scaleniu `b36ede2`, polski opis wydania; decyzja właściciela: „1.3.0 od razu”, gdy FTPS z FileZillą działa - zadziałało):** bez experimental.7; pozostałe testy ręczne z listy niżej właściciel uznał za wystarczające. Windows z GnuTLS sprawdzony tylko w CI (DLL-e w instalatorze) - pierwsze użycie na Windows w wydaniu.
- **Droga do 1.3.0 (2026-12-17, właściciel: „tak”):** README.md i README.pl.md uzupełnione o funkcje 1.3 (serwer jako strona pary, okno wyboru folderu, ⇄, historia z filtrami, wykrywanie protokołu, odświeżanie paneli serwera, harmonogram na zainstalowany program, „Pokaż w folderze”, brak uprawnień, okno administratora na Linuksie), w README.pl.md numery w budowaniu / tagu na 1.3.0. Tag `v1.3.0-experimental.6` do testów na Mincie. Zostało: testy Minta (język, odstęp, FileManager1, administrator, synchronizacja z serwerem, okno wyboru folderu, okno hosta, odświeżanie paneli, przepinanie timerów) i FTPS z TrueNAS; potem PR `feat/v1.3` → `main`, scalenie (właściciel albo na „ok”), tag `v1.3.0` na scaleniu, polski opis wydania. Odłożone testy C/D/E z 1.2 - propozycja: backlog na 1.3.1 / 1.4 (czeka na decyzję właściciela).
  - **Stan 2026-12-17:** Windows - experimental.6 zainstalowane, zaliczone (zadania harmonogramu przeszły na zainstalowany program). Mint - testy trwają. FTPS: zamiast TrueNAS serwer FileZilla na Windows właściciela, Mint łączy się do niego (test trwa). **Decyzja właściciela: testy C/D/E z 1.2 przeniesione do backlogu 1.3.1 / 1.4 - nie blokują wydania 1.3.0.** Lokalnie, niewypchnięte: `748d85f` (PlaceholderText zamiast Watermark w oknie wyboru folderu na Linuksie) - pójdzie z najbliższą poprawką.
- Decyzje właściciela do synchronizacji zdalnej (2026-12-14):
  1. Serwer (SFTP / FTP / FTPS / SMB) może być po **każdej stronie pary i we wszystkich rodzajach, także obustronnej** (źródło, cel, stan obustronnej po stronie programu jak dziś).
  2. Usuwane i nadpisywane pliki po stronie serwera → `.explorer3000-kosz/<rrrr-mm-dd>/` w folderze pary na serwerze, czyszczony po **30 dniach** (jak lokalny `SyncBin`).
  3. Testy **najpierw na serwerze testowym w WSL** (openssh-server, vsftpd / pyftpdlib, Samba), potem TrueNAS.
- **Wydane 1.2.1** (2026-12-14, PR #26, tag `v1.2.1` na `bb37cf8`): `ErrorLog` w Core (rotacja po 1 MB, nagłówek z wersją i systemem); Linux - błąd w wątku okna → `bledy.log` + komunikat ze ścieżką, program działa dalej; błędy w tle (`AppDomain`, nieobserwowane zadania) → plik na obu systemach. `main` scalony do `feat/v1.3` (wersja zostaje 1.3.0).

## Wydanie 1.2.0 (decyzja właściciela, 2026-12-14)

- Wydane 2026-12-14: tag `v1.2.0` na scaleniu PR #25 (`99f546f`). Pierwszy tag założony przez pomyłkę na starym `main` - build przerwał się na sprawdzeniu wersji (nic nie opublikowano), tag przeniesiony. Opis wydania podmieniony na polskie podsumowanie (`gh release edit`); `/releases/latest` = v1.2.0, więc 1.1.0 proponuje aktualizację.

- Faza 1.2 zamknięta: testy Windows i Mint (A-B, F, G1-G10) zaliczone na experimental.3-5. README zaktualizowane o funkcje 1.2 (hosty SFTP/FTP/FTPS/SSH/RDP/VNC, sejf, klucze SSH, grupy, okno postępu kopiowania, podgląd, porównanie, analiza zajętości, rozmiary folderów, Ctrl+H / Ctrl+Y / Alt+P, okna otwierania i zapisu, kreator, kanał testowy, `bledy.log`), numery wersji w przykładach i w `build.yml` na 1.2.0.
- Ostatnia zmiana przed wydaniem (prośba właściciela, Mint): nazwa „Explorer3000” na górnym pasku Linuksa wyśrodkowana względem okna (warstwa nad paskiem, bez kliknięć, chowa się, gdy weszłaby na zakładki albo ikony). Systemowego paska tytułu nie zmieniamy - rysuje go menedżer okien (Muffin); własny pasek kosztem przeciągania / przyciągania odradzony.
- Wydanie: PR `feat/v1.2` → `main`, scalenie i tag `v1.2.0` (robi właściciel albo na jego wyraźne „ok”).

## Backlog na wersję 1.3 (decyzja właściciela)

- Krok 4 fazy 1.2: synchronizacja z lokalizacjami zdalnymi (SFTP/FTP/SMB jako strona pary, kosz `.explorer3000-kosz` na serwerze z czyszczeniem po X dniach - decyzja z fazy 1.2).
- Odłożone testy ręczne (Windows i Mint): C - hosty, terminal SSH, import Remmina / ssh config / PuTTY (A9), klucze SSH, instalacja klucza na wielu hostach (K6), karta postępu SFTP; D - FTP/FTPS z TrueNAS, wskaźnik postkwantowy, regresja SFTP, sejf (hasło główne, blokada, eksport/import, kopie, `prctl` i okna wyboru plików przy haśle głównym, zapisane hasła przez D-Bus, H4); E - RDP / VNC / WWW / własne rodzaje (Remmina, xfreerdp, vncviewer, gvncviewer, B5: RDP na innym porcie i IPv6).
- ~~Linux: zapis błędów do `bledy.log` jak na Windows.~~ Wydane w 1.2.1.

## Faza 1.2 (gałąź `feat/v1.2`) - historia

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

Testy na Linuksie: okienko podglądu, okno „Właściwości” i funkcje z tej listy zaliczone na Mincie (experimental.3, test F).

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
  - Brakuje: cofania Ctrl+Z dla serwera.
- SFTP (krok 2, reszta, gałąź agenta na bazie `feat/v1.2`), zbudowane na obu systemach, czeka na test ręczny:
  - Okno „Klucze SSH” (Windows `Dialogs/SshKeysDialog.cs`, Linux `Ui/SshKeysWindow.cs`, logika w Core `SshKeys`). Otwierane z paska: Windows „Dodaj… → Klucze SSH…”, Linux wiersz „Klucze SSH…” pod „Połączenie SFTP…”; na obu z menu połączenia i przyciskiem „Klucze…” obok pliku klucza w oknie połączenia (tam „Użyj tego klucza” wpisuje plik i przełącza na logowanie kluczem).
  - Lista kluczy prywatnych z `~/.ssh` (`%USERPROFILE%\.ssh`): rodzaj (ED25519, RSA 4096…), komentarz, odcisk SHA256, z hasłem czy bez, które połączenia go używają. Odcisk z pliku `.pub`, a bez niego z nagłówka formatu OpenSSH (jawny także przy kluczu z hasłem).
  - Nowy klucz ed25519 systemowym `ssh-keygen` (Windows `System32\OpenSSH`, potem PATH). Hasło nie idzie w wierszu poleceń: `SSH_ASKPASS` + `SSH_ASKPASS_REQUIRE=force` i mały skrypt w folderze tymczasowym, który wypisuje zmienną środowiskową procesu (Windows `.cmd` z `chcp 65001` i opóźnionym rozwijaniem, Linux `sh`, katalog 700); skrypt usuwany zaraz potem. Po generowaniu sprawdzamy, że klucz z hasłem naprawdę jest zaszyfrowany. Brak `ssh-keygen`: komunikat, co zainstalować (Klient OpenSSH / `openssh-client`).
  - Import pliku: kopia do `.ssh` pod tą samą nazwą (z `.pub`, jeśli leży obok), przy zajętej nazwie pytanie: zastąp (z pełną ścieżką nadpisywanego pliku) / inna nazwa / anuluj. Uprawnienia: Linux 600 (folder `.ssh` 700, gdy go tworzymy), Windows ACL bez dziedziczenia tylko dla bieżącego użytkownika (kopia tymczasowa dostaje ACL przed podmianą). PuTTY `.ppk` i klucze publiczne odrzucane z wyjaśnieniem.
  - Klucz publiczny: kopiuj do schowka albo zapisz `.pub`. Bez pliku `.pub` z nagłówka OpenSSH (bez hasła); stary PEM z hasłem: pytanie o hasło i odczyt przez SSH.NET (zamiast `ssh-keygen -y -P`, żeby hasło nie trafiło do wiersza poleceń).
  - „Zainstaluj na serwerze…” (jak ssh-copy-id): przez sesję SFTP połączenia (loguje się obecnym sposobem), `~/.ssh` tworzony z 700, `authorized_keys` z 600, bez duplikatu (porównanie typu i treści klucza, z opcjami i innym komentarzem). Potem propozycja przełączenia połączenia na klucz; wtedy zapamiętane hasło konta jest usuwane z magazynu (ten sam wpis trzyma hasło do klucza). „Użyj dla połączenia” robi samo przełączenie.
  - „Usuń…” z potwierdzeniem z nazwą i ścieżką pliku, do Kosza (Windows SHFileOperation, Linux `Trash`), razem z `.pub`.
  - Przerywanie: karta postępu w prawym dolnym rogu (Windows `Controls/ProgressCard.cs` w `ProgressHost` w MainWindow.xaml, Linux `Ui/ProgressCard.cs`), z paskiem, bieżącym plikiem i „Przerwij”; kilka operacji = kilka kart. Kopiowanie/przenoszenie z serwerem (też przygotowanie planu), usuwanie z serwera (karta po 0,6 s) i pobieranie przy otwieraniu pliku (karta po 0,7 s, z rozmiarem z `StatAsync`).
  - `RemoteTransfer.ExecuteAsync` po przerwaniu nie rzuca wyjątku: `RemoteResult.Cancelled`, `Files`, `Incomplete`, `SourcesKept`; wspólne `Summary` i `IncompleteWarning` dla obu aplikacji. Pobieranie: `.e3k-part` znika. Wysyłanie (też serwer → serwer): plik utworzony przez tę operację jest usuwany z serwera (także przy błędzie), zastępowany istniejący zostaje i jest zgłaszany jako możliwie niekompletny. Przeniesienie przerwane nie usuwa żadnych oryginałów. Usuwanie drzewa na serwerze sprawdza token między plikami.
  - Testy Core (osobny projekt konsolowy, serwer SFTP w WSL): klucze 29/29 (generowanie z hasłem ze znakami `&!%"^|<>` i polskimi literami, odcisk = `ssh-keygen -lf`, klucz publiczny bez `.pub`, PEM RSA z hasłem, ACL po imporcie, PuTTY, duplikaty w authorized_keys), instalacja na serwerze 6/6 (700/600, plik bez końcowego `\n`, duplikat, logowanie nowym kluczem), przerywanie 8/8 (wysyłanie, zastępowanie, pobieranie, przenoszenie, serwer → serwer, sesja działa po przerwaniu, usuwanie drzewa).
  - Do testu ręcznego na Windows i na Mincie: wygląd okna kluczy i karty postępu, generowanie z hasłem i bez, import (w tym nadpisanie i inna nazwa), kopiowanie klucza publicznego, instalacja na serwerze hasłem i przełączenie na klucz, „Przerwij” przy dużym pliku w obie strony, otwieranie dużego pliku z serwera z przerwaniem. Linux: `ssh-keygen` z askpass na Mincie (OpenSSH ≥ 8.4) i czy okno „Klucze SSH” działa z pękiem kluczy.

- FTP i FTPS (krok 3), gałąź agenta na bazie `feat/v1.2`, czeka na test ręczny (Windows i Mint, także z TrueNAS):
  - Core: `Remote` to teraz fasada nad warstwą protokołów (`IRemoteProvider`, wybór po `RemoteConnection.Protocol`). Publiczne API bez zmian, reszta aplikacji nic nie wie o protokole. `SftpProvider` (`RemoteSftp.cs`) to dawny kod SSH.NET 1:1. `FtpProvider` (`RemoteFtp.cs`) na FluentFTP 55.1.0 (MIT).
  - FTP: MLSD, gdy serwer ma MLST w FEAT, inaczej `LIST -a` (a gdy serwer nie zna `-a`, zwykłe `LIST`). Tryb pasywny (EPSV/PASV), nazwy w UTF-8, data modyfikacji przez MFMT (bez MFMT - po cichu bez daty), usuwanie rekurencyjne, przeniesienie w obrębie serwera = RNFR/RNTO. `AsyncFtpClient` nie znosi równoległych operacji, więc pula ma do 2 sesji na połączenie (druga pozwala przeglądać w trakcie kopiowania); działające hasło pula trzyma w pamięci do rozłączenia, żeby druga sesja nie pytała. Sesja bezczynna ponad 30 s jest sprawdzana NOOP-em i w razie potrzeby łączona od nowa.
  - FTPS jawne (AUTH TLS, port 21) i opcjonalnie niejawne (port 990, pole `FtpsImplicit`). Certyfikat zaufany przez system przechodzi bez pytań i nie jest zapamiętywany (odnawia się). Inny: pytanie `Remote.ConfirmCertificate` (odcisk SHA256 jak z `openssl x509 -fingerprint -sha256`, podmiot, wystawca, ważność, powód), po zgodzie odcisk w `RemoteConnection.CertificateSha256`; zmieniony certyfikat = `CertificateChangedException`, połączenie zablokowane. Pytanie nigdy w wywołaniu zwrotnym TLS: nowy serwer najpierw sonda (samo uzgadnianie TLS, certyfikat odrzucony, bez logowania), więc pytanie o certyfikat jest przed pytaniem o hasło, a hasło nie idzie do niesprawdzonego serwera.
  - Okno połączenia (oba systemy): protokół SFTP / FTPS / FTP (domyślnie SFTP), port idzie za protokołem (22 / 21 / 990), dopóki użytkownik nie wpisał własnego. Klucz prywatny tylko dla SFTP, „Anonimowo” tylko dla FTP/FTPS (użytkownik `anonymous`, nic nie pytamy i nic nie zapisujemy). Przy FTP pomarańczowe ostrzeżenie o jawnym tekście. Zmiana protokołu, serwera albo portu kasuje zaufany klucz i certyfikat. Pasek boczny: podpowiedź z adresem i rodzajem połączenia, „Zapomnij certyfikat serwera…” dla FTPS, „Zapomnij klucz serwera…” tylko dla SFTP.
  - Testy agenta (konsola poza repo, bez UI): pyftpdlib na localhost (FTP z MLSD, FTP bez MLSD/MLST/MFMT z limitem bezczynności 8 s, FTPS z samopodpisanym certyfikatem) - lista, wysyłanie i pobieranie z porównaniem treści i daty, nazwy z polskimi znakami, konflikty w `RemoteTransfer` (pomiń / zastąp), przeniesienie, kopia serwer → serwer, usuwanie rekurencyjne, lista w trakcie wysyłania, ponowne połączenie po zamknięciu sesji przez serwer, anonimowo, złe hasło (zapamiętane usunięte, pytanie z błędem), FTPS: odmowa → nic nie zapisane, zgoda → odcisk zapamiętany, inny certyfikat → blokada bez pytań, FTPS na serwer bez TLS → czytelny błąd. Regresja SFTP na WSL: wszystko jak wyżej plus klucz hosta (odmowa, kolejność klucz → hasło, zmieniony klucz → blokada). Wszystko zaliczone.
  - Nie testowane: certyfikat zaufany przez system (bez pytania), FTPS niejawne (pyftpdlib go nie ma), prawdziwe serwery (vsftpd, ProFTPD w TrueNAS), okna w obu aplikacjach.
  - Do sprawdzenia ręcznie (Windows i Mint):
    1. Nowe połączenie: protokół zmienia port 22 → 21 → 990 (FTPS niejawne); własny port zostaje. Przy FTP widać ostrzeżenie; „Klucz prywatny” wyłączony dla FTP/FTPS, „Anonimowo” wyłączone dla SFTP.
    2. TrueNAS: włączyć usługę FTP (Services → FTP), z TLS (certyfikat domyślny jest samopodpisany). Połączyć FTPS: najpierw okno certyfikatu (porównać odcisk z TrueNAS: Credentials → Certificates), potem hasło. Lista, kopiowanie w obie strony (data modyfikacji), zmiana nazwy, przeniesienie, usunięcie folderu z zawartością, przeglądanie w trakcie kopiowania dużego pliku.
    3. TrueNAS bez TLS (zwykły FTP) i anonimowo, jeśli włączone.
    4. Złe hasło z „Zapamiętaj”: pytanie wraca z błędem; po dobrym haśle połączenie działa i pamięta hasło.
    5. Zostawić połączenie na kilka minut bez ruchu (serwer zamyka sesję), potem odświeżyć panel: ma się połączyć sam.
    6. Zmienić certyfikat w TrueNAS: połączenie zablokowane z ostrzeżeniem; „Zapomnij certyfikat serwera…” i ponowne zaufanie.
    7. SFTP bez zmian: połączenie, pytanie o klucz hosta, kopiowanie.
  - Ryzyka: niektóre serwery (vsftpd z `require_ssl_reuse=YES`, ProFTPD bez `NoSessionReuseRequired`) wymagają wznowienia sesji TLS w kanale danych; .NET robi to na Windows, na Linuksie zależy od OpenSSL. Objaw: logowanie działa, lista nie („522”/błąd TLS kanału danych). Wtedy w TrueNAS zaznaczyć opcję „TLS No Session Reuse Required” albo dodać pakiet FluentFTP.GnuTLS. Daty z `LIST` (serwery bez MLSD) są w czasie serwera, bez strefy.

- Hosty: sekcja w pasku, okno hosta, terminal SSH, import (gałąź agenta „hosty” na bazie `feat/v1.2`), zbudowane na obu systemach, czeka na test ręczny. Launchery RDP/VNC/WWW/własny program i sejf (hasło główne, eksport, kopie) robią osobni agenci - tu są tylko wywołania `HostLaunch` i `HostsVaultUi`.
  - Migracja: przy starcie `HostsMigration.Run` przenosi `AppConfig.RemoteConnections` do bazy hostów (każde połączenie = host z „Pliki”, SFTP także z „Terminal SSH”). Config jest czyszczony i zapisywany dopiero po udanym zapisie hosts.json; zablokowana baza = migracja po pierwszym odblokowaniu (`Hosts.Changed`). Do tego czasu `Remote.Connections` zwraca też stare połączenia z configu, więc działają. `Remote.ConnectionChanged` zapisuje bazę hostów (stare połączenie: config).
  - Pasek: nowa zwijana sekcja „Hosty” pod „Sieć” (`AppConfig.SidebarHostsExpanded`); połączenia SFTP/FTP i „Klucze SSH…” zniknęły z „Sieć” (SMB zostaje). Kod w `Sidebar.Hosts.cs` (oba systemy, klasa `partial`). Grupy z `HostEntry.Group` („/” = podgrupa), zwijanie w `CollapsedGroups`, kolejność w `GroupOrder` (menu grupy: przesuń, zmień nazwę, nowy host w grupie). Pole „Szukaj hosta…” (nazwa, adres, użytkownik, grupa, notatki; Esc czyści) przebudowuje tylko listę, więc nie traci fokusu. Wiersz hosta: kropka stanu połączenia plikowego (jak w „Sieć”), podpowiedź z adresem, sposobami i wymianą kluczy. Klik: pliki, bez nich terminal SSH, bez niego pierwszy sposób. Menu hosta: każdy sposób, Edytuj / Duplikuj / Usuń, Klucze SSH, Rozłącz, Zapomnij hasło (do klucza), klucz serwera, certyfikat. Menu nagłówka: Nowy host, import, „Baza hostów…”, „Programy RDP/VNC…”. Zablokowana baza: wiersz „Baza zablokowana - kliknij, aby odblokować”. Zmiany bazy idą przez nowe `HostsStore.Update` (blokada, bo wątki łączenia czytają połączenia równolegle).
  - Okno hosta (Windows `Dialogs/HostDialogs.cs`, Linux `Ui/HostDialogs.cs`): nazwa, adres, grupa (lista istniejących), użytkownik, plik klucza (Przeglądaj…, Klucze…), notatki, lista sposobów (Dodaj ▾, Edytuj, Usuń, W górę/dół). Okno sposobu: rodzaj, nazwa, port (domyślny z rodzaju), użytkownik; pliki: protokół, FTPS niejawne, logowanie (hasło / klucz hosta / anonimowo), folder startowy, ostrzeżenie FTP; WWW: adres; własny program: program i argumenty `{host} {address} {port} {user} {key}`. `HostEdit.Prepare` przepisuje adres, użytkownika i klucz hosta do połączeń plikowych i kasuje zaufany klucz serwera / certyfikat po zmianie adresu, portu albo protokołu.
  - Terminal SSH (`SshCommand` w Core, `Services/HostActions.cs` w aplikacjach): Windows - nowa karta Windows Terminal z tytułem hosta (`wt -w 0 new-tab --title …`, średnik jako `\;`), bez wt `System32\OpenSSH\ssh.exe` w nowej konsoli. Linux - pierwszy terminal z listy (x-terminal-emulator rozpoznawany po dowiązaniu, na Mincie gnome-terminal), każdy z własną składnią; ssh w `sh -c` z pauzą po nieudanym połączeniu (kod 255), argumenty przez `"$@"`. Zawsze `ArgumentList`, adres i użytkownik sprawdzane (bez `-` na początku, spacji, znaków sterujących; adres tylko litery, cyfry, `. - _ : %`). Hasła nigdy w wierszu poleceń. „Terminal SSH tutaj” w menu panelu serwera (tylko SFTP): `ssh -t … "cd '<ścieżka>' && exec "$SHELL" -l"` (Windows Terminal: bez cudzysłowów, `exec $SHELL -l`).
  - Import (`HostImport` w Core): `~/.ssh/config` (Host z kilkoma nazwami, wzorce `*`/`?`/`!` pominięte, ale ich opcje działają jak w ssh - pierwsza wartość wygrywa; HostName z `%h`, User, Port, pierwszy IdentityFile z `~`; Include; Match pominięty; ProxyJump - uwaga), PuTTY na Windows (rejestr HKCU, tylko ssh, nazwy odkodowane z URL, `.ppk` - uwaga, że trzeba wyeksportować), Remmina na Linuksie (`~/.local/share/remmina`, `~/.config/remmina`; SSH/SFTP/RDP/VNC, `server=host:port`, profile tego samego serwera łączone w jeden host; hasła pomijane). Podgląd z polami wyboru, duplikaty przez `HostsBundle.Duplicates/Merge` (pomiń / zastąp / zachowaj oba), grupa „Import”.
  - Testy agenta (konsola poza repo, 187/187): walidacja i argumenty ssh, cytowanie sprawdzone prawdziwym `sh` w WSL (apostrofy, `$`, `` ` ``, nowe linie, polskie litery), składnia 9 terminali (tilix sprawdzony podziałem w sh), wt.exe; end-to-end `ssh.exe` z kluczem na WSL localhost:22 do folderu `it's a "dir" $x;`id`` (obie wersje polecenia); parsery ssh config / PuTTY / Remmina; drzewo grup, szukanie, przesuwanie i zmiana nazwy grup; `HostEdit`; migracja (zwykła, zablokowana baza, błąd zapisu bazy → config nietknięty).
  - Nie testowane: żadne okno ani pasek nie były uruchomione (agent nie uruchamia aplikacji, żeby nie zabierać fokusu); wt.exe naprawdę uruchomiony; terminale Linuksa naprawdę uruchomione; prawdziwy rejestr PuTTY i pliki Remminy.
  - TODO przy scaleniu z gałęzią „launchery”: „Zapomnij hasło” dla sposobu RDP ma wołać `HostLaunch.ForgetRdpPassword(...)` (komentarz w `Sidebar.Hosts.cs` Windows).
  - Stare okna połączenia (`RemoteConnectionDialog`, `Dialogs.EditConnection`) nie są już nigdzie otwierane - do usunięcia, jeśli nic ich nie potrzebuje.
  - Do sprawdzenia ręcznie (Windows):
    1. Start z config.json, w którym są połączenia SFTP/FTP: po starcie są w „Hosty” (SFTP z terminalem SSH), config.json nie ma już `RemoteConnections`, hosts.json je ma; zaufane klucze serwera zostały (brak pytania o odcisk).
    2. „Sieć” nie ma już połączeń SFTP ani „Połączenie SFTP / FTP…”; SMB działa jak wcześniej.
    3. Nowy host (z „Nowy host…” i z prawego kliku na „Hosty”): grupa „Klienci/ACME”, pliki SFTP + terminal SSH. Po zapisie otwiera się folder serwera, w pasku są zwijane grupy „Klienci” → „ACME”, zwinięcie przetrwa restart.
    4. Okno sposobu: protokół zmienia port 22 → 21 → 990 (FTPS niejawne), własny port zostaje; FTP pokazuje ostrzeżenie; „Klucz” nieaktywny bez pliku klucza w hoście i dla FTP/FTPS; „Anonimowo” tylko FTP/FTPS. Zmiana adresu hosta kasuje zaufany klucz serwera (ponowne pytanie o odcisk).
    5. Szukaj: fragment adresu, użytkownika, notatki; Esc czyści; pisanie nie gubi fokusu.
    6. Klik w host z plikami otwiera panel, zielona kropka po połączeniu; podpowiedź pokazuje sposoby i wymianę kluczy. Host tylko z terminalem SSH: klik otwiera kartę Windows Terminal z tytułem hosta; bez wt (np. tymczasowo zmieniona nazwa aliasu) - konsola z ssh.exe.
    7. Menu hosta: Rozłącz, Zapomnij hasło, Zapomnij klucz serwera, Zapomnij certyfikat (FTPS), Duplikuj (otwiera edycję kopii), Usuń (z potwierdzeniem), Klucze SSH (połączenie hosta wybrane).
    8. W panelu serwera SFTP prawy klik → „Terminal SSH tutaj” w folderze ze spacją i apostrofem: terminal startuje w tym folderze.
    9. Import z ~/.ssh/config i z PuTTY: podgląd, uwagi (.ppk, ProxyJump), duplikaty przy drugim imporcie (pomiń / zastąp / zachowaj oba), hosty w grupie „Import”.
    10. Klucze SSH → „Użyj dla połączenia”: host dostaje ten klucz (widać w Edytuj…).
  - Do sprawdzenia ręcznie (Mint Cinnamon): punkty 1-5, 7 i 10 jak wyżej, oraz:
    11. Host z terminalem SSH: otwiera się gnome-terminal z tytułem hosta; zły adres → okno czeka na Enter z komunikatem.
    12. „Terminal SSH tutaj” jak w punkcie 8.
    13. Import z Remminy (profil SSH i RDP tego samego serwera = jeden host z dwoma sposobami; hasło nie trafia do hosts.json).

Linux: funkcje eksploratora z tej listy zaliczone na Mincie (experimental.3, test F); hosty, SFTP, klucze SSH, FTP/FTPS, sejf i launchery czekają na test (C, D, E w sekcji z 2026-12-14).

**Przed wydaniem 1.2.0 (prośba właściciela):** zaktualizować README o nowe funkcje fazy 1.2 (podgląd, pasek przy oknach otwierania/zapisu, porównanie ⇄, analiza zajętości, rozmiary folderów, SFTP, …).

Testy z osobną konfiguracją: zmienna `EXPLORER3000_CONFIG_DIR` (folder z config.json). Taka instancja ma też własną nazwę pojedynczej instancji, więc nie łączy się z działającą aplikacją. Uwaga: `APPDATA` nic nie daje, bo .NET pyta Windows o folder AppData bezpośrednio.

Scalone do `feat/v1.2` (`3756c91`), czeka na test na Mincie: Linux - Explorer3000 jako okno otwierania i zapisu przez `xdg-desktop-portal` (backend FileChooser) i pasek folderów na X11 dla programów bez portalu.

Następne kroki:

- Krok 2 (reszta): klucze SSH i przerywanie transferów zrobione (wyżej), czekają na test ręczny.
- Krok 3: FTP i FTPS - zrobione (wyżej), czeka na test ręczny.
- Krok 4: synchronizacja z lokalizacjami zdalnymi.
- Hosty (decyzje właściciela): osobna sekcja „Hosty” w pasku bocznym; SSH (terminal), pliki, RDP, VNC (TightVNC, Remmina na Linuksie), WWW, własny program; import z ~/.ssh/config, PuTTY, Remmina; eksport/import bazy i kluczy, opcjonalne hasło główne, szyfrowane kopie z przyciskiem do konfiguratora Synchronizacji. Core gotowy: `HostEntry`, `HostsStore`, `HostsBundle`, `SecureBox` (AES-256-GCM, klucz z hasła Argon2id 64 MiB/3/4).
  - Ochrona przed innymi procesami użytkownika (zatwierdzone do 1.2): (1) przy haśle głównym hasła serwerów i kluczy w zaszyfrowanej bazie zamiast w Menedżerze poświadczeń / Secret Service; (2) automatyczna blokada po bezczynności (domyślnie 15 min) i przy blokadzie ekranu / uśpieniu, klucz zerowany; (3) sekrety odszyfrowywane tylko na czas połączenia i zerowane; (4) Linux `prctl(PR_SET_DUMPABLE, 0)`.
  - Na później (nie 1.2): klucze sprzętowe `ed25519-sk` / FIDO2.
  - Wskaźnik postkwantowy: `RemoteConnection.KeyExchange` (zapisywany po połączeniu SFTP), opis w podpowiedzi połączenia.
  - Punkty styku (puste, do wypełnienia przez agentów): `App.Hosts` (oba systemy, wczytywane przy starcie, bez migracji), `Services/HostLaunch.cs` (RDP/VNC/WWW/własny program), `Services/HostsVaultUi.cs` (odblokowanie hasłem głównym, okno „Baza hostów”).
- Poprawki po teście 1.2w (właściciel): kropka stanu połączenia w pasku bocznym (zielona = sesja otwarta, odświeżana co 2 s) i „Połączono / Nie połączono” w podpowiedzi; pasek folderów przy oknach otwierania/zapisu także dla okien samego Explorer3000 (Windows: bez `WINEVENT_SKIPOWNPROCESS`); w oknie „Klucze SSH” przycisk „Przełącz na hasło konta…” (zapomniane hasło do klucza) i wskazówka w pytaniu o hasło do klucza; otwieranie pliku z serwera od 100 MB pyta (rozmiar, folder tymczasowy), za mało miejsca = odmowa (`RemoteOpenGuard`); postęp pobierania/wysyłania najwyżej 10×/s (`Remote.ThrottledProgress`) - wcześniej każde 32 KB szło do wątku UI, przy pliku 7 GB kolejka rosła, okno pokazywało stary stan (~800 MB) i system zwalniał.
  - „Nowy klucz…” raz narysował się bez etykiet i paska tytułu; nie powtórzyło się (właściciel), w testowym programie zawsze poprawne. Obserwować.
- Backlog testów ręcznych (Windows, odłożone przez właściciela): C (FTP/FTPS z TrueNAS), D (wskaźnik postkwantowy), E (regresja SFTP) z listy testów 1.2w, plus Mint dla wszystkiego.
  - 1.2z (do sprawdzenia): karta postępu przy kopiowaniu dużego pliku z serwera pokazuje postęp na bieżąco (w 1.2y było tylko „Przygotowywanie” - błąd w `ThrottledProgress`, poprawiony i pokryty testem).
  - Testy A (klucze SSH), B (przerywanie) i poprawki 1.2y: zaliczone przez właściciela.
- Zatwierdzone przez właściciela: użytkownik RDP może mieć spacje w środku (`HostCommand.CheckUser(allowSpaces)` tylko dla RDP), zmienna `{name}` = nazwa hosta z listy (`{host}`/`{address}` = adres).
- Agenci „Hostów”: wszystkie trzy gałęzie scalone (launchery `3e57c5e`, sekcja `7de4fd5` + „Zapomnij hasło RDP” `e971461`, sejf `24e52b6`). Przy scalaniu sejfu: zdublowane `HostsStore.Update` - została wersja sejfu (czyści też `Secrets`); w App obu systemów `Remote.Secrets = HostsVaultUi.Install(...)` + połączenia z bazy hostów. Wersja testowa Windows: `e3k-1.2-hosty` (scratchpad), żadne okno nowych funkcji nie było jeszcze otwarte - pełne listy testów w sekcjach agentów niżej.
  - Testy Hostów na Windows (2026-12-12, wersja testowa z osobną konfiguracją; migracja starego połączenia z config.json sprawdzona przy starcie): A1-A8, A10 zaliczone. A9 (import ~/.ssh/config i PuTTY) - backlog, właściciel nie sprawdzał.
  - Poprawki po testach A (zaliczone przez właściciela):
    - Pola tekstowe z `Width` i `HorizontalAlignment.Left` (port w oknie sposobu, „Zostaw najnowszych” w kopiach, port w starym oknie połączenia): szablon WPF-UI przenosi wyrównanie na obramowanie, które kurczyło się do tekstu (41 z 80 px), a reszta pola nie łapała kliknięć. Teraz bez `.Left`, do lewej trzyma poziomy StackPanel.
    - Domyślny sposób połączenia: `HostMethod.IsDefault` (znacznik w sposobie, bo duplikat i import nadają nowe Id), `HostEdit.DefaultMethod` najpierw go bierze, potem dawna reguła (pliki → terminal → pierwszy). Okno hosta: „★ domyślny” / „★ domyślny (automatycznie)” i przycisk „Domyślny” (ponownie = automatycznie). Menu hosta: domyślny pogrubiony, podmenu „Kliknięcie otwiera” (od 2 sposobów). Podpowiedź: ★ i „(kliknięcie)”.
    - Nazwy połączeń plikowych przy kilku w jednym hoście (`HostEdit.FileConnectionName`): „host - sposób”, przy tych samych dopisany port, przy tym samym porcie numer (wcześniej dwa identyczne „test” w oknie „Klucze SSH”).
    - Przeciąganie w sekcji „Hosty” (oba systemy): host na grupę / host = do tej grupy (zwinięta się rozwija), na nagłówek = bez grupy; grupa na grupę: górne 30% przed, dolne 30% za, środek = do środka (podgrupa), także pod innego rodzica (z podgrupami i hostami; ta sama nazwa = scalenie), na nagłówek = najwyższy poziom. Core: `HostsTree.MoveHost`, `PlaceGroup`, `PlaceGroupInto`, `MoveGroupToTop`, `CanPlaceGroup(Into)`. Windows: etykieta przy kursorze, Linux: sama ramka / kreska. Puszczenie po przeciągnięciu nie klika.
    - Puste grupy zostają (decyzja właściciela): `GroupOrder` jest źródłem istnienia grup (`HostsStore.CleanGroups` już ich nie przycina, `HostsTree.Build` tworzy węzły z `GroupOrder` bez filtra). Menu: „Nowa grupa…” (nagłówek), „Nowa podgrupa…”, „Usuń grupę…” (zawartość poziom wyżej, `HostsTree.DeleteGroup`). Zmiana grupy w oknie hosta zostawia starą grupę pustą.
    - Zębatka po prawej w nagłówku „Hosty” = to samo menu co prawy klik.
  - Testy B (launchery) na Windows: B1-B4, B6-B9 zaliczone, B5 (RDP na innym porcie i IPv6) - backlog. Testy C (sejf) na Windows: C1-C5, C7-C9 zaliczone, **C6 (blokada po bezczynności 5 min) - do sprawdzenia**.
  - Trzy funkcje zrobione przez agentów (2026-12-12, scalone: `d04a599`, `4c5eb01`, `1098852`), zbudowane na obu systemach, testy Core zaliczone także po scaleniu (rodzaje 118/118, hasła 60/60, grupy 35/35). Żadne okno nie było jeszcze otwarte - czekają na test ręczny (listy niżej). Worktree agentów startowały z `main` - każdy agent sam przestawił się na `feat/v1.2`; przy następnych agentach sprawdzić bazę.
  - **Instalacja klucza na wielu hostach** (Core `Services/SshKeyBatch.cs`: `SshKeyTarget`, `SshKeyPicker`, `SshKeyBatch`; `Remote.ConnectOnceAsync`; Windows `Dialogs/SshKeyInstallDialog.cs`, Linux `Ui/SshKeyInstallWindow.cs`). W „Klucze SSH” zamiast listy połączeń „Zainstaluj na serwerach…”: szukanie, drzewo grup z polami wyboru (stan pośredni), hosty z plikami SFTP albo z samym terminalem SSH (jednorazowe SFTP na porcie SSH, bez zapisu połączenia; FTP/RDP pominięte), instalacja po kolei z wynikiem przy hoście, „Przerwij” (też w trakcie łączenia), hasło „dla pozostałych w tej partii” tylko w pamięci (osobno hasło konta i hasła kluczy), „Przełącz udane na logowanie tym kluczem” (połączenia SFTP z hasłem tylko przy tym samym użytkowniku; usuwa zapamiętane hasło), „Tylko przełącz zaznaczone na ten klucz”. Z menu hosta i z okna hosta ten host zaznaczony; z okna hosta klucz wraca do okna (zapis po „Zapisz”). Klucz serwera dla hosta z samym SSH w `HostMethod.HostKeyAlgorithm/HostKeySha256` sposobu SSH (known_hosts nietknięty), menu hosta „Zapomnij klucz serwera (terminal SSH)…”. Testy: 71/71, end-to-end na WSL (konta testowe usunięte).
  - **Własne rodzaje połączeń** (Core `Models/HostViewerSettings.cs`: `HostLauncher`, `Launchers`, `VncLauncherId`; `Services/HostLaunchers.cs`: `Resolve`, `IsApproved`, `MigrateLegacyVnc`, `Detect`; `HostMethod.LauncherId/LauncherName`). „Programy połączeń” (dawne „Programy RDP/VNC”): domyślny program VNC + lista rodzajów (nazwa, rodzaj bazowy VNC/RDP/SSH/inne, program, argumenty `{host} {address} {name} {port} {user} {key}`, port), szablony wykrytych programów (Windows TightVNC, RealVNC, UltraVNC, PuTTY, WinSCP; Linux Remmina VNC/RDP, vncviewer, gvncviewer). Okno hosta: rodzaje pod separatorem w „Dodaj ▾”, sposób VNC/RDP z polem „Program”. Decyzje agenta: sposób z rodzajem = `Kind = Custom` + `LauncherId` (bez nowej wartości enum - starsza wersja czyta bazę); zgoda (`LaunchApproval`) zapisana w rodzaju, jedna dla wszystkich hostów, zmiana rodzaju = ponowna zgoda; rodzaj szukany po Id, potem po unikalnej nazwie (baza z innego komputera); dawne „inny program VNC” migrowane do rodzaju z zachowaną zgodą (stare pola zostają); brakujący program = dopisek „(brak programu)”, klik = wyjaśnienie z „Otworzyć Programy połączeń?”. Rodzaje są w config.json (ustawienie komputera), nie w bazie hostów.
  - **Zapisane hasła** w oknie „Baza hostów” (Core `Services/SavedPasswords.cs`; `ISecretStore.Exists/List`, `SecretEntry`; Windows `CredentialStore` przez `CredRead`/`CredEnumerate("Explorer3000/*")` bez kopiowania haseł; Linux `SecretServiceBus` przez D-Bus - `secret-tool search` wypisuje sekrety, więc odpada). Lista: host z grupą, sposób, użytkownik, miejsce (Menedżer poświadczeń / pęk kluczy / baza z hasłem głównym), sekcje „Hosty”, „Baza hostów” (hasło kopii), „Bez hosta” (osierocone `explorer3000/…`). „Zapomnij zaznaczone…” z potwierdzeniem, RDP przez `HostLaunch.ForgetRdpPassword`, rozłączenie połączeń z tym hasłem (oprócz trwającego kopiowania - komunikat). Bez auto-odświeżania po zapamiętaniu hasła gdzie indziej („Odśwież”). `TERMSRV/…` w „Bez hosta” nie jest usuwany.
  - Pola wyliczane (`DisplayName`, `KeySecretTarget`, `CredentialTarget`, `RootUri`) mają `[JsonIgnore]` - nie trafiają do hosts.json ani eksportu (właściciel pytał przy C7, czy to nie hasła).
  - Testy ręczne nowych funkcji (Windows; Mint to samo plus uwagi):
    - K (klucze): K1 „Klucze SSH” ma „Zainstaluj na serwerach…”; K2 lista z grupami, hosty FTP/RDP pominięte, opis „użytkownik@adres:port · logowanie · pliki SFTP / terminal SSH (jednorazowe SFTP)”; K3 pole grupy zaznacza podgrupy, stan pośredni; K4 szukanie nie gubi zaznaczenia, „Zaznacz/Odznacz widoczne”, Esc; K5 3 hosty, „to samo hasło dla pozostałych”, host z innym hasłem pyta z błędem, wyniki na bieżąco; K6 host z samym terminalem: pytanie o odcisk, bez „Zapamiętaj”, drugi raz bez odcisku, „Zapomnij klucz serwera (terminal SSH)…”; K7 „Przerwij” i zamknięcie okna w trakcie; K8 „Przełącz udane…”: klucz w hoście, hasło znika z Menedżera, logowanie bez hasła; K9 „Tylko przełącz zaznaczone”; K10 z menu hosta host zaznaczony, „Przełącz „host” na hasło konta…”; K11 z okna hosta: klucz wpisany do okna, zapis po „Zapisz”; K12 zablokowana baza najpierw odblokowanie. Mint: okno hasła z pękiem kluczy, wygląd pól wyboru Avalonii.
    - R (rodzaje): R1 config z dawnym „inny program VNC” → rodzaj, domyślny VNC, bez pytania o zgodę; R2 „Dodaj ▾” w „Programy połączeń”: wykryte „(znaleziono)”, edycja, kolejność, duplikat nazwy = błąd; R3 rodzaj bazowy zmienia port, szablony; R4 „Dodaj ▾” w oknie hosta, rodzaj jako ★, okno zgody (Enter = Anuluj), drugi host bez pytania; R5 VNC host A TightVNC, host B RealVNC; R6 zmiana argumentów rodzaju i „Cofnij wszystkie zgody…” = ponowna zgoda; R7 usunięcie używanego rodzaju: ostrzeżenie, „(brak programu)”, komunikat; R8 eksport/import na czystą konfigurację: „brak programu”, po dodaniu rodzaju o tej nazwie działa; R9 stary „Własny program” działa; R10 wiersz polecenia bez haseł. Mint: Remmina VNC/RDP, vncviewer, `ps -ef`.
    - H (hasła): H1 hasło SFTP i RDP widoczne z miejscem; H2 zmiana portu → wpis w „Bez hosta”; H3 „Zapomnij zaznaczone” znika z Menedżera (RDP też `TERMSRV/host`); H4 zapomnienie rozłącza (kopiowanie - komunikat); H5 hasło główne: miejsce „baza hostów”, zablokowana = informacja + „Odblokuj…”; H6 hasło kopii w sekcji „Baza hostów”; H7 wygląd, przewijanie, motywy. Mint: pęk kluczy przez D-Bus (brak tekstu „nie podał listy”), zablokowany pęk w Seahorse bez okna odblokowania, bez libsecret-tools informacja.
  - Ryzyko (Mint): przy haśle głównym proces jest „non-dumpable” (`prctl`), a portal może wtedy odmówić okien wyboru plików poza oknem sejfu (synchronizacja, klucze SSH). Jeśli wyjdzie w teście - owinąć te okna jak w sejfie.

## 2026-12-14: poprawki układów paneli i widoku analityka na Linuksie (po experimental.1)

- Wydanie `v1.2.0-experimental.2` (tag na `feat/v1.2`, na prośbę właściciela) z poprawkami z tej sekcji.
- Wydanie `v1.2.0-experimental.3` (na prośbę właściciela) z wszystkim niżej: wygląd Linuksa jak Windows, poprawki po testach Minta, grupy w Synchronizacji i Przypiętych, okno postępu kopiowania, okno pierwszego uruchomienia, pasek folderów z kategoriami.
- Po experimental.3 (testy 1-5 na Windows zaliczone; prośby właściciela):
  - Okno postępu - kiedy się pokazuje: ⚙ „Okno postępu kopiowania…” (Windows `TransferProgressSettingsDialog`, Linux `TransferProgressSettingsWindow`): według kryteriów (domyślnie; od `TransferProgressMinMb` = 100 MB albo `TransferProgressMinItems` = 50 plików po `Transfer.Measure`, a do tego po 2 s - wolny dysk / sieć), zawsze (od razu), nigdy (pasek stanu i powiadomienie, błędy w osobnym oknie); tam też „zamykaj automatycznie”. Wcześniej jedynym kryterium było 0,5 s czasu.
  - Kreator pierwszego uruchomienia: sekcja „Kopiowanie” z „Zamykaj okno postępu kopiowania automatycznie po zakończeniu”.
  - Nagłówek Synchronizacji w dwóch liniach (nazwa, pod nią ikony: rozwiń, zwiń, panel, historia, ustawienia, nowa grupa, +; „Nowa grupa” na lewo od „+”, zwiń / rozwiń zawsze widoczne). Pasek ulubionych nie zwęża się poniżej rzędu ikon (`FavoritesPanel.RequiredWidth` → min kolumny i `EdgeSplitter.MinTargetWidth`); wcześniej napis chował się pod ikonami.
  - „Przypięte”: ikony rozwiń / zwiń wszystkie grupy i nowa grupa w nagłówku (oba systemy).
  - Sprawdzone: build obu, render Linux (pasek zapisany na 150 px poszerza się do ~235 px).
  - **Mint (lokalny .deb `1.2.0~experimental.3+local.9afa63b`): testy G1-G10 zaliczone** - ⚙ „Okno postępu kopiowania…” (tryby według kryteriów / zawsze / nigdy, zapamiętanie), kryteria 100 MB / 50 plików / 2 s, okno postępu (A1: zostaje po zakończeniu, automatyczne zamykanie min. 1,5 s, „tylko teraz”, przerwanie bez `.e3k-part`), sekcja „Kopiowanie” w kreatorze, dwuliniowy nagłówek Synchronizacji, minimalna szerokość paska ulubionych, nagłówek „Przypięte”, „+” w nagłówkach Sieć i Hosty.
  - Lokalne pakiety testowe: wersja `1.2.0-experimental.3+local.<licznik>.<commit>` (licznik rośnie, bo dpkg porównuje skrót commita jak liczbę: `local.6c…` < `local.9a…`); program widzi się jako experimental.3 i proponuje experimental.4.
  - Mint, ta sama runda: właściciel zgłosił, że po zmianie ustawień „Uruchom ponownie” nie restartuje programu. To pytanie dotyczyło restartu usługi xdg-desktop-portal (który się udawał - dziennik systemd), nie Explorer3000; potwierdzenie szło tylko na pasek stanu. Teraz `FileDialogsWindow.OfferRestart`: „Explorer3000 nie trzeba uruchamiać ponownie”, przycisk „Odśwież usługę”, po sukcesie powiadomienie (toast); przycisk w oknie: „Odśwież usługę okien wyboru plików”.
- Okno postępu kopiowania (decyzja właściciela): nie zamyka się samo; po zakończeniu podsumowanie, średnie, błędy i „Zamknij”. „Zamykaj okno postępu automatycznie po zakończeniu” (w oknie i w ⚙, `AppConfig.TransferAutoClose`, domyślnie wyłączone) oraz jednorazowe „Zamknij to okno po zakończeniu (tylko teraz)”; obie tylko przy sukcesie.
- Okno pierwszego uruchomienia (agent, scalone): `AppConfig.FirstRunDone` (false tylko przy starcie bez config.json; stary config bez pola = true, uszkodzony = true). Windows `Dialogs/FirstRunDialog.cs` + `MainWindow.FirstRun.cs`, Linux `Ui/FirstRunWindow.cs` + `MainWindow.FirstRun.cs`; najpierw ono, potem „Polecane programy” (Windows), sprawdzanie aktualizacji po zamknięciu. Domyślnie zaznaczone: ciemny, aktualizacje, okna otwierania i zapisu (Linux: portal i pasek folderów - decyzja właściciela; Windows: pasek); odznaczone: domyślny menedżer, Super+E / Win+E, praca w tle (zmieniają system). „Zastosuj” tymi samymi metodami co menu ⚙ (wydzielone `SetDefaultExplorer`, `SetRunInBackground`, `SetFileDialogBar`, Linux `SetDefaultFileManager`, `FileDialogsWindow.SetPortalAsync`); „Pomiń” nie rusza systemu. ⚙ → „Kreator pierwszego uruchomienia…”. Na Linuksie niedostępne opcje wyszarzone z powodem (Wayland, brak xdg-desktop-portal, pulpit bez obsługi Super+E). Testy agenta: wykrywanie 7/7; render Linux bez ekranu.
- Linux: pasek folderów przy oknach innych programów z kategoriami jak w Windows (agent, scalone): `Services/Places.cs` (wspólne źródło sekcji paska bocznego, kolejność użytkownika), kolumny Ten komputer / dom / Chmura / Sieć / Przypięte (podtytuły grup) / Otwarte w Explorer3000, zawijanie i przewijanie, by zostać na ekranie; `FileChooserWindow` (portal) z tymi samymi sekcjami. Render bez ekranu sprawdzony; na Mincie do testu (Muffin, Gedit / Firefox / Vivaldi).
- Testy na Windows (podziałki, reset rozmiarów, kolumna Rozmiar, pole „godzina różnicy”) - zaliczone przez właściciela.
- **Testy na Mincie (experimental.3, 2026-12-14, właściciel), lista A-F:**
  - A (nowe w experimental.3): A2 okno pierwszego uruchomienia, A3 wygląd jak Windows (dialogi, menu, przełączniki, tabele, motyw jasny), A4 grupy w Synchronizacji i Przypiętych, A5 ikony Fluent w nagłówkach i zegar harmonogramu, A6 szerokość paska ulubionych (`EdgeSplitter`), A7 poprawki synchronizacji (termin w oknie edycji, nagłówek „Harmonogram (timery systemd)”, brak osieroconych timerów), A8 kolory w analizie zajętości - zaliczone. **A1 (okno postępu kopiowania: brak samozamykania, podsumowanie, „zamknij tylko teraz”, `TransferAutoClose`, przerwanie dużego pliku) - niezgłoszone, do sprawdzenia.**
  - B (portal xdg-desktop-portal i pasek folderów z kategoriami, dawny punkt 27): całość zaliczona - Vivaldi / Chrome / Firefox, zapis, okno systemowe, anulowanie, `--portal-wylacz`, pasek folderów (PL/US, Caps Lock, Qt).
  - F (funkcje Linuksa dotąd tylko zbudowane): okienko podglądu, „Właściwości” z uprawnieniami, porównanie ⇄, analiza zajętości (pomijanie montaży, twarde dowiązania), rozmiary folderów, ukryte / rozszerzenia / zmiana nazw wielu / Ctrl+Z i Ctrl+Y, pasek boczny (sekcje, Chmura, kolejność, „Zawsze na wierzchu”), synchronizacja (kosz na innym dysku, FAT ±1 h, wielkość liter, FIFO, migracja z crona, linger) - zaliczone.
  - Odłożone na później (decyzja właściciela): C (hosty, terminal SSH, import Remmina / ssh config, klucze SSH, instalacja klucza na wielu hostach, karta postępu SFTP), D (FTP/FTPS z TrueNAS, sejf: hasło główne, blokada, eksport/import, kopie, `prctl` i okna wyboru plików przy haśle głównym, zapisane hasła przez D-Bus), E (RDP / VNC / WWW / własne rodzaje: Remmina, xfreerdp, vncviewer, gvncviewer).
- Testy na Mincie (experimental.2, lista 1-33): A (układy) i B (analityk) zaliczone; E: 23-26 i 33 zaliczone, 27 (portal / pasek folderów) nie działał - w experimental.3 zaliczony (wyżej), 28-32 (hosty, SFTP, klucze, FTP, sejf) odłożone.
  - C: zadanie z terminem „co 5 minut” działało, ale w oknie edycji nie było terminu i nie dało się go usunąć. Przyczyna najpewniej: błąd w `SyncScheduler.Apply` po utworzeniu części timerów → terminy wyczyszczone w configu, timery zostały. Poprawione: wycofanie (`Remove`) przy błędzie (oba systemy) i `SyncScheduler.CleanOrphans` przy starcie (Linux: timery, cron i autostart bez zadania albo bez terminu; przy pustej liście zadań nic nie rusza). Sam błąd `Apply` na Mincie nieznany - jeśli wróci, okno ostrzeżenia pokaże komunikat.
  - Pasek ulubionych: Linux - nie dało się zmienić szerokości, Windows - zwężanie wypychało panele w lewo poza okno. Przyczyna: GridSplitter zmieniał kolumnę podglądu (ukryty = 0 px). Teraz `EdgeSplitter` (oba systemy) zmienia tylko szerokość ulubionych (150-600, panele min. 300 px). Windows sprawdzony przeciąganiem.
  - Punkt 27 (szczegóły od właściciela): Vivaldi na Mincie, wysyłanie pliku na Google Drive - otwiera się systemowe okno wyboru, bez paska Explorer3000. Do zbadania.
  - D: w analizie zajętości nazwy czarne na ciemnym tle (konwerter zwracał `UnsetValue` = kolor domyślny, nie dziedziczony). Teraz `Look.TextColor` z motywu; kolumny poszerzone pod nagłówki 14 px. Sprawdzone renderem bez ekranu.
- Grupy i podgrupy w Synchronizacji i w „Przypiętych” (prośba właściciela: spójnie wszędzie): Core `GroupTree<T>` / `GroupNode<T>` / `Trees.Favorites|Sync|Pinned` (logika z ulubionych, `FavoritesTree` zostaje jako dawne API), `PinnedFolder.Group`, `AppConfig.PinnedGroups(Collapsed)`; testy 20/20.
  - Interfejs (dwaj agenci w worktree, scalone `c41399d`, `9df68cd`): Synchronizacja - `FavoritesPanel.Sync.cs` (oba systemy) na `Trees.Sync`: wcięte zwijane podgrupy, menu grupy (synchronizuj wszystkie z podgrupami, nowe zadanie, nowa podgrupa, zmień nazwę ze scaleniem, przesuń, usuń - zawartość wyżej), nagłówek: nowa grupa / zwiń / rozwiń wszystkie, przeciąganie zadań i grup (30% przed / za, środek = podgrupa, pole pod listą = koniec bez grupy), „Przenieś do grupy” z drzewa, ▶ grupy = zadania z podgrup; kolumna „Grupa” w panelu synchronizacji „Kopie › Dyski USB”. Przypięte - nowe `Sidebar.Pinned.cs` (oba systemy): drzewo grup, menu nagłówka i grupy, „Przenieś do grupy”, „Przesuń wyżej / niżej” w obrębie grupy, przeciąganie (na Linuksie nowość), folder z panelu upuszczony na grupę przypina się w niej; `FileDialogBar` / `FolderBarWindow` dalej płaska lista.
  - Linux: ikony w nagłówkach Synchronizacji i Ulubionych oraz zegar harmonogramu jako symbole Fluent (emoji rysowały się jako zastępcze znaki).
  - Sprawdzone: build obu, render bez ekranu (Linux) z grupami i podgrupami w obu miejscach. Do testu ręcznego: listy od agentów (przeciąganie, menu, scalanie przy zmianie nazwy, stan zwinięcia po restarcie, wąski panel).
- Okno postępu kopiowania / przenoszenia jak w synchronizacji (prośba właściciela, oba systemy): `Transfer.Measure` + `Execute` z `SyncProgress` (bajty, elementy, Z / Do) i przerywaniem, wspólne `FileCopy` (wydzielone z `SyncEngine`, kopia przez `.e3k-part`), `TransferProgressDialog` (Windows) / `TransferProgressWindow` (Linux) z `SyncProgressPanel`, pokazywane po 0,5 s, zamykane samo. Testy rdzenia 16/16 (Windows i WSL), w tym przerwanie przy 200 MB z nietkniętym zastępowanym plikiem. Okna nie oglądane (test z symulowanym Ctrl+V trafił w przeglądarkę właściciela - przerwany, patrz pamięć).
- Linux wygląda jak Windows (decyzja właściciela: „jak najbardziej podobnie do wersji Windows”):
  - Palety Fluent jak WPF-UI: ciemna tło #202020 (było czyste #000000), jasna #F3F3F3; warstwy Alt tej samej barwy.
  - `Look.ApplyTheme` (przy zmianie motywu): karta `#0DFFFFFF` / `#B3FFFFFF`, ramka, podświetlenie, przygaszony tekst - wartości WPF-UI. Zasoby kontrolek w `App.AddWindowsLook` (przyciski, pola, ComboBox: ControlFillColorDefault, ramka prawie niewidoczna, zaokrąglenie 4 / 8 px, nagłówek tabeli bez tła), nagłówki kolumn 14 px bez pogrubienia.
  - Ikony z tej samej czcionki co Windows: Fluent UI System Icons Regular (MIT, wyciągnięta z WPF-UI 3.0.5, `Assets/Fonts` + licencja), `Look.Symbol` / `Look.Sym` z kodami jak `SymbolRegular`. Pasek panelu (←, ↑, dom, szukaj, tarcza, odśwież; przyciski 34×32), górny pasek (menu, +, wykres, ⇄, oko, pinezka / PinOff, sortowanie, zębatka, gwiazdka; 40×36), pasek boczny (komputer, dysk, dom, chmura, pinezka przez `Look.Icon`, hosty, „Miejsca”/„Przypięte” 15 px pogrubione, rozwiń/zwiń wszystkie). Folder i pliki zostają kolorowymi kształtami (w Windows to ikony systemu).
  - Nowy użytkownik: domyślnie ciemny motyw (`AppConfig.ThemeMode = "Dark"`, oba systemy; zapisany config zachowuje wybór).
  - Sprawdzone renderem bez ekranu (Avalonia.Headless + Skia, program w scratchpadzie uruchamiany w WSL bez DISPLAY - bezpieczne, bez okien): kolory zmierzone z zrzutem Windows (karta #2B2B2B / #2C2C2C, przyciski #373737 / #383838, górny pasek #2D2D2D). Na Mincie do oceny: okna dialogowe, menu, ToggleSwitch/CheckBox, DataGrid zaznaczenie, motyw jasny.
- Po experimental.2 (uwaga właściciela z Minta): okno „Zadanie synchronizacji” pokazywało „timery systemd / crontab, autostart”. Teraz nagłówek mówi, czego program użyje na tym komputerze („Harmonogram (timery systemd)” albo „(crontab)”), z jednym zdaniem o nadrabianiu i opcji „po wylogowaniu”. Bez wyboru mechanizmu (decyzja: timery lepsze, cron tylko jako zapas). Tylko zbudowane.

- **Podziałki paneli skakały** (3/4/6 kolumn, 3x2, 3x3). Odtworzone automatycznie na Windows: po dojściu kolumny do minimum WPF `GridSplitter` przestawiał cały układ (jedna kolumna rosła, dwie się zapadały, podziałka uciekała od kursora). Do tego przy 6 kolumnach albo wąskim oknie suma minimów (6 × 160) była większa niż miejsce: ostatnia kolumna ucięta, podziałki stały.
  - Własna podziałka `PaneSplitter` (Windows `Controls/PaneSplitter.cs`, Linux `Ui/PaneSplitter.cs`): przesunięcie od miejsca chwycenia, dwa sąsiednie panele z minimum, pozostałe dokładnie jak były (gwiazdki = piksele). Sprawdzone na Windows: kolumny w 6col i wiersze w 3x3 idą za kursorem, zatrzymują się na minimum, nic innego się nie rusza.
  - Minimum paneli liczone z miejsca (`LayoutTemplates.FitMin`): 160 / 110, a gdy się nie mieści - połowa równego podziału (min. 48), żeby był luz do przeciągania.
  - Menu układów: „Przywróć domyślne rozmiary paneli” (równe kolumny i wiersze bieżącego układu, oba systemy).
  - Windows: DataGrid po zwężeniu panelu zostawiał „Rozmiar” ściśnięty do „..”. `FilePane.UpdateColumns` po zmianie szerokości / zestawu kolumn przestawia szerokości kolumn przez 0 (po ułożeniu, `DispatcherPriority.Loaded`).
- **Linux, Ctrl+Shift+A**: skrót był tylko na liście plików (nie działał przy fokusie na przycisku, w polu ścieżki, w pasku bocznym). Teraz w `MainWindow.Window_KeyDown` (tunel), dla aktywnego panelu. Drugi powód „nic nie robi” (zobaczone w WSLg): w wąskich panelach (3 kolumny) Nazwa stoi na minimum, Rozmiar jest ściśnięty, a nowe kolumny lądują poza widokiem za poziomym paskiem; przy jednym panelu kolumny analityka widać. Dodane to samo przeliczanie szerokości kolumn co w Windows (`FilePane.UpdateColumns`, `DispatcherPriority.Background`) - **niesprawdzone**.
  - W WSLg potwierdzone tylko, że przełącznik działa (status „Widok analityka”, kolumny przy szerokim panelu). Skrót przy fokusie poza listą, podziałki i reset na Linuksie - **niesprawdzone** (test przerwany: komputer właściciela się zawiesił podczas testu w WSLg; nie powtarzać automatycznego przełączania okien WSLg ↔ Windows przez `SetForegroundWindow` + `xdotool`).
- Test Linuksa w WSLg: do WSL doinstalowane `libice6 libsm6 libfontconfig1 xdotool` (root), kopia programu w `~/e3k-test` z `System.Globalization.Invariant: true` w runtimeconfig (brak libicu), konfiguracja `~/e3k-cfg`, skrypt `~/e3k-run.sh`.
- Do sprawdzenia ręcznie (Windows): przeciąganie podziałek w 3/4/6 kolumnach, 3x2, 3x3 (z otwartymi ulubionymi i podglądem, w wąskim oknie), „Przywróć domyślne rozmiary paneli”, kolumna Rozmiar po zwężeniu panelu. Mint: to samo plus Ctrl+Shift+A z fokusem na liście, przycisku, polu ścieżki i pasku bocznym, kolumny analityka w 3 kolumnach (poziomy pasek, Rozmiar nie ściśnięty).
- Analiza zajętości i synchronizacja na Linuksie (przegląd kodu, bez uruchamiania):
  - Analiza: wątki 2-6, `FileSystemEnumerable`; dowiązania pominięte; inne systemy plików pominięte przez `st_dev` z `stat`/`lstat` (jak `du -x`: /proc, /sys, /run, gvfs, USB, /mnt/c, osobna /home przy skanie „/”). `stat` przez P/Invoke tylko x64/arm64. Rozmiar = `st_size`, zajęte = `st_blocks*512`; **twarde dowiązania liczone wielokrotnie** (Timeshift, flatpak pokażą więcej niż `du`). Martwy montaż NFS/SMB może zablokować wątek na `lstat`.
  - Synchronizacja: rozmiar + data z tolerancją 2 s, nazwy z rozróżnianiem wielkości liter (Ordinal). Dowiązania pomijane, zagnieżdżone montaże przechodzone (brak `st_dev`). Kopia przez `.e3sync.tmp`, zachowany czas i tryb Unix (błąd trybu po cichu, np. vfat); bez właściciela, xattr, czasów folderów. Usuwane i nadpisane do kosza freedesktop, na innym dysku `<mount>/.Trash-UID`. Harmonogram przez crontab użytkownika (`# explorer3000-sync:<id>`, wymaga pakietu cron, pominięte uruchomienia nie są nadrabiane) i autostart `.desktop` dla „przy logowaniu”. Bez lokalizacji zdalnych (krok 4).
  - **Poprawione (decyzja właściciela: wszystkie 7, przegląd całości po zrobieniu):**
    1. Kosz: Linux najpierw `$topdir/.Trash/$uid` (folder admina z bitem sticky, nie dowiązanie), potem `.Trash-$uid`. Gdy kosz systemu odmówi (oba systemy), synchronizacja przenosi do `<folder pary>/.explorer3000-kosz/<rrrr-mm-dd>/<ścieżka>` (Core `Sync/SyncBin.cs`, czyszczone po 30 dniach przy następnym użyciu; skan pomija ten folder w korzeniu pary; dziennik: „(do .explorer3000-kosz - kosz systemu odmówił)”).
    2. FIFO, gniazda, urządzenia (Linux): pomijane przy skanie (`stat` tylko dla plików o rozmiarze 0), wpis „Pominięto (plik specjalny…)” w dzienniku, bez błędu.
    3. Wielkość liter (Linux): przed planem próba w folderze docelowym (`FileSystems.IsCaseSensitive`: próbny plik, a bez prawa zapisu typ systemu plików), przy obustronnej też w lewym. Nazwy różniące się tylko wielkością liter = konflikt „zmień nazwę jednej z nich”, zawartość takich folderów pominięta.
    4. Pełna godzina różnicy = ten sam plik (±2 s, ten sam rozmiar): zawsze dla par na FAT/exFAT (Windows `DriveFormat`, Linux typ z mountinfo), dla innych opcja zadania `SyncJob.IgnoreHourShift` („Różnica dokładnie o godzinę to ten sam plik” w oknie zadania na obu systemach).
    5. Harmonogram Linux: timery systemd użytkownika (`~/.config/systemd/user/explorer3000-sync-<id>.service` + `-<n>.timer`, `OnCalendar`, `Persistent=true` = przegapiony termin raz po starcie, jak `StartWhenAvailable` na Windows), cron tylko bez systemd użytkownika. Przy starcie programu zadania z crona przenoszone na timery (`SyncScheduler.MigrateFromCron`). Timery użytkownika działają, gdy użytkownik jest zalogowany; „Ustawienia synchronizacji” (⚙ w panelu, Linux) mają pole „Synchronizuj z harmonogramu także po wylogowaniu” = `loginctl enable-linger` / `disable-linger` (decyzja właściciela; ustawienie systemu, nie config; widoczne tylko przy systemd użytkownika). W WSL odczyt działa, a przełączenie system odrzuca („No such device or address” - brak sesji logind), błąd pokazany w oknie; na Mincie do sprawdzenia.
    6. Analiza zajętości: twarde dowiązania liczone raz (urządzenie + i-węzeł, `HardLinkDuplicates`); przy ponownym skanie gałęzi od zera.
    7. Analiza zajętości: punkty montowania z `/proc/self/mountinfo` pomijane po ścieżce, bez czytania atrybutów (martwy NFS/SMB nie blokuje wątku).
    - `UnixNative.StatInfo` ma teraz `Dev`, `Ino`, `Links`, `Mode` (układ x64 i arm64 opisany w kodzie). Nowy Core `FileSystems` (mountinfo, `IsFat`, `IsCaseSensitive`).
    - Testy (konsola w scratchpadzie, poza repo): Windows 26/26 (mountinfo, `SyncBin`, kosz odmawia → kosz synchronizacji, godzina); WSL 43/43, w tym prawdziwe FIFO (bez zawieszenia), twarde dowiązania, skan `/mnt` 0,07 s bez wchodzenia w `/mnt/c`, obraz vfat (rozpoznanie FAT, wielkość liter, kolizje, automatyczna godzina); timery systemd w WSL 9/9 (tworzenie, zmiana, usunięcie, `systemd-analyze calendar` dla wszystkich rodzajów terminów). W WSL doinstalowany `dosfstools`.
    - Niesprawdzone: `.Trash/$uid` z prawdziwym folderem admina, okno zadania z nowym polem (oba systemy), migracja z crona na prawdziwym crontabie, Mint.
  - Ryzyka do testu na Mincie (przed poprawkami): (1) dysk z katalogiem głównym bez prawa zapisu (np. `/mnt/backup` roota) - brak `.Trash-UID` i brak powrotu do kosza w domu → każde nadpisanie/usunięcie kończy się błędem (`Trash.cs:52,64`, `SyncEngine.cs:676`); (2) cel exFAT/NTFS z plikami różniącymi się wielkością liter - kopiowanie w kółko; (3) FIFO/gniazda traktowane jak pliki - możliwe zawieszenie kopii (`SyncEngine.cs:550,778`); (4) pendrive FAT używany też w Windows - brak tolerancji ±1 h; (5) powiadomienie z crona bez zalogowanej sesji.

## 2026-12-12: poprawki po testach, kanał testowy, grupy ulubionych (Windows przetestowane, Linux tylko zbudowany)

- Wyniki testów właściciela (Windows): K1, K8, K11, K12, C6, RDP ze spacją w użytkowniku, R1-R4, R6, R7, H1, H5, klucze serwerów 1-4 - zaliczone. **Backlog:** H4, K6, B5, A9.
- Linux: testy zrobią testerzy na wydaniu `v1.2.0-experimental.1` (decyzja właściciela).
- Wydane `v1.2.0-experimental.1` (prerelease, CI zielone). Zaliczone przez właściciela na Windows: G1-G7 (grupy ulubionych), ikony zwiń / rozwiń w „Miejscach”, instalacja wersji testowej na 1.1.0 (konfiguracja zostaje) i „Wróć na oficjalne wydanie…” (ostrzeżenie, kopia konfiguracji, instalacja 1.1.0).
- Użytkownicy 1.1.0 nie widzą przycisku „Pobierz wersję testową…” (jest dopiero w 1.2), a 1.1.0 pyta tylko o `/releases/latest`, więc wersji testowej nie dostaną przypadkiem. Testerzy instalują ją raz ręcznie ze strony wydania, potem dostają kolejne testowe same.
- Zaliczone też: 1.2z (postęp przy kopiowaniu dużego pliku z serwera), R5, R8-R10, H2, H3, H6, H7.
- Zostało na Windows (backlog właściciela): H4, K6, B5, A9 oraz C (FTP/FTPS z TrueNAS), D (wskaźnik postkwantowy), E (regresja SFTP) z 1.2w.
- Klucze serwerów: z menu hosta do „Edytuj…” → „Klucze serwerów…” (Core `HostEdit.TrustedServerKeys`, `TrustedServerKey`). Dwie sekcje: klucze Explorer3000 (zapomnienie przy „Zapisz”) i „Terminal SSH (known_hosts systemu)” przez `ssh-keygen -l -F` / `-R` (`SshCommand.KnownHostKeys`, `ForgetKnownHost`, nazwa `[host]:port` poza portem 22; usuwanie od razu).
- „Zapisane hasła” to osobne okno (Windows `Dialogs/SavedPasswordsDialog.cs`, Linux `Ui/SavedPasswordsWindow.cs`), otwierane przyciskiem w „Baza hostów”: grupowanie po hoście z liczbą haseł (`SavedPasswords.ByHost`, `CountText`, `AddressOf`), adres z portem, „Żaden host nie ma zapisanego hasła”, hasło kopii w sekcji „Kopie zapasowe bazy hostów”.
- Terminal SSH: pole „Logowanie” (klucz / hasło) w sposobie (`HostMethod.PasswordLogin` → `-o PubkeyAuthentication=no`, bez `-i`). Hasło wpisuje się w terminalu, program go nie zna ani nie zapisuje.
- Menu hosta: „Zapomnij hasło do klucza prywatnego (SFTP)”. „Baza hostów: hasło główne, kopie zapasowe…” pogrubiona na górze menu „Hosty” i „Ustawienia” (`HostsVaultUi.MenuHeader`).
- K1 (okno instalacji klucza): hosty nie są zwijane, linia z adresem docelowym zawsze widoczna; zwijają się tylko grupy.
- Nagłówek „Miejsca”: ikony „rozwiń / zwiń wszystkie sekcje” po prawej (`Sidebar.SetAllSections`).
- **Kanał testowy** (decyzje: tag `v1.2.0-experimental.N`, prerelease; powrót = obniżenie wersji z kopią konfiguracji i ostrzeżeniem):
  - Core `Updates`: lista wydań (`/releases`), `CurrentExperimental` z InformationalVersion, `UseExperimental(cfg)` = `cfg.ExperimentalUpdates ?? (bieżąca jest testowa)`, `PickStable` proponuje powrót z wersji testowej, `PickExperimental`, `BackupConfigBeforeDowngrade` (folder `<config>-kopia-przed-<wersja>-<data>`, bez `Ulubione`).
  - Ustawienia → Aktualizacje: „Pobierz wersję testową…” i „Wróć na oficjalne wydanie…”. Windows: instalator przy obniżaniu bez `/SUPPRESSMSGBOXES`; Linux: `apt --allow-downgrades`.
  - `release.yml`: tag `vX.Y.Z` albo `vX.Y.Z-experimental.N`, wersja przed `-` musi się zgadzać z `<Version>` w csproj, wydanie testowe = prerelease o nazwie „Explorer3000 experimental_vX.Y.Z #N”. `build-linux.sh`: wersja deb `1.2.0~experimental.1` (niższa niż 1.2.0, wyższa niż 1.1.0 - sprawdzone dpkg), AUR pomijany dla wersji z `-`.
  - `<Version>` w obu csproj = 1.2.0.
- **Grupy w „Ulubionych”** (oba systemy; Core `Services/FavoritesTree.cs`, `AppConfig.FavoriteGroups` / `FavoriteGroupsCollapsed`, `FavoriteFile.Group` ze „/” dla podgrup). Puste grupy zostają. Nagłówek: nowa grupa, zwiń / rozwiń wszystkie (prawy klik też „Nowa grupa…”). Przeciąganie: plik na grupę = do grupy, na plik = przed / za nim, na nagłówek = na początek bez grupy, pod listę = na koniec bez grupy; grupa na grupę: górne 30% przed, dolne 30% za, środek = podgrupa; pod listę = najwyższy poziom. Plik z panelu upuszczony na grupę trafia do niej. Menu grupy: zwiń, nowa podgrupa, zmień nazwę (ta sama nazwa = pytanie o scalenie), usuń (zawartość poziom wyżej). Menu pliku: „Przesuń wyżej / niżej” w obrębie grupy, „Przenieś do grupy ▸”. Testy Core 33/33.
- Testy Core w scratchpadzie (poza repo) po wszystkich zmianach: 35/35, 60/60, 118/118, 61/61 (klucze serwerów, known_hosts z prawdziwym `ssh-keygen`, kanał testowy, kopia przed obniżeniem), 33/33 (grupy ulubionych).
- Następny krok właściciela: tag `v1.2.0-experimental.1` na `feat/v1.2`. Przed wydaniem 1.2.0: README.

## Hosty: sejf (hasło główne, eksport/import, kopie, ochrona), gałąź agenta na bazie `feat/v1.2`

Zbudowane na obu systemach (0 błędów), testy Core zaliczone. Okien nie uruchamiano - czeka na test ręczny.

- Core:
  - `VaultSecretStore : ISecretStore` (`Services/HostsVault.cs`) to teraz `Remote.Secrets` w obu aplikacjach (`HostsVaultUi.Install(systemowy magazyn)` w `SetupRemote`). Bez hasła głównego przepuszcza do magazynu systemu. Z hasłem głównym hasła są w `hosts.e3k`, a nie w Menedżerze poświadczeń / Secret Service.
  - Zablokowana baza: `UnlockHook` pyta o hasło główne z wątku łączenia. Z wątku UI nie pyta: `Get` zwraca null, a `Set` rzuca wyjątek (nic nie wycieka do magazynu systemu). Kilka wątków naraz pokazuje jedno okno, a po anulowaniu przez 3 s już nie pyta.
  - `HostsStore`: hasła w osobnym słowniku (`HostsDatabase.Secrets` tylko w pliku; `Database.Secrets` zawsze null). Każde hasło jest dodatkowo zaszyfrowane osobno kluczem z hasła głównego, więc w pamięci są tylko szyfrogramy, a jawne hasło powstaje na czas jednego `GetSecret`.
  - Nowe w `HostsStore`: `SetSecret(s)`, `DeleteSecret`, `CheckPassword`, `Update(Action<HostsDatabase>)`, `SetAsideEncrypted` („nie pamiętam hasła”: plik odłożony jako `hosts.e3k.odlozona-data`, pusta jawna baza), zdarzenie `Locking` (przed wyczyszczeniem) i `EventContext`. Gdy `EventContext` jest ustawiony, `Changed` przychodzi zawsze w wątku UI, z innego wątku przez Post.
  - `SetPassword` przeszyfrowuje hasła nowym kluczem.
  - Przeniesienie haseł: `EnablePassword` przenosi z magazynu systemu do bazy i dopiero po udanym zapisie usuwa w systemie. Cele: hosty, `Remote.Connections` i hasło kopii. `DisablePassword` przenosi z powrotem; gdy coś się nie zapisze (np. brak secret-tool), wszystko jest cofane i aplikacja pyta.
  - `HostsBundle`:
    - jawny JSON i paczka zawsze bez pola `Secrets`;
    - `RestoreSecrets` zapisuje tylko cele należące do hostów z paczki (`TargetsOf`), więc obca paczka nie nadpisze innych wpisów ani hasła kopii;
    - przy „pomiń” i „zachowaj oba” istniejące hasła zostają;
    - `RemapSecretTargets` - hasło do klucza idzie za nową ścieżką klucza;
    - `KeyConflicts`;
    - klucze po imporcie dostają uprawnienia tylko dla właściciela (`SshKeys.RestrictPermissions`, Windows ACL).
  - `HostsVault.Apply`: klucze → ścieżki → scalenie → hasła.
  - `HostsBackupScheduler`:
    - kopia przy starcie (przy haśle głównym po pierwszym odblokowaniu) i/lub co dobę;
    - zablokowana albo pusta baza nie robi kopii, więc pusta kopia nie wypycha dobrych;
    - brak hasła kopii jest zgłaszany raz na uruchomienie.
  - `AutoLock`: blokada po bezczynności; trwające kopiowanie (`Remote.AnyTransferRunning`, `Remote.IsBusy(c)`) ją odsuwa.
  - Ustawienia w `AppConfig.HostsVault` (`HostsVaultSettings`). Hasło kopii jest w `Remote.Secrets` pod `Explorer3000/hosts-backup`, przy haśle głównym w bazie.
- Aplikacje: `Services/HostsVaultUi.cs` (`EnsureUnlockedAsync`, Windows `Show` / Linux `ShowAsync`, `LockNow`, `ForgotPassword`). Okna: Windows `Dialogs/HostsVaultDialogs.cs`, Linux `Ui/HostsVaultWindow.cs`. Okno „Baza hostów” jest niemodalne i zawiera:
  - stan bazy;
  - hasło główne: ustaw, zmień, usuń, zablokuj, odblokuj, nie pamiętam;
  - „Blokuj po bezczynności”;
  - eksport JSON i .e3kbak (opcja „wszystkie klucze z .ssh”);
  - import z podglądem;
  - kopie zapasowe: folder, przy starcie, co dobę, ile zostawić, hasło kopii, „Zrób kopię teraz”, lista z „Przywróć”, „Synchronizuj folder kopii…”.

  „Synchronizuj folder kopii…” woła istniejące `App.Ops.AddToSync(folder)`, więc nowy hak nie był potrzebny. Okno pytania o hasło serwera pokazuje „Zapamiętaj w bazie hostów”, gdy jest hasło główne.
- Blokada: zerowany klucz, czyszczona baza i hasła. Wyzwalacze:
  - Windows: `SessionSwitch` (SessionLock / rozłączenie) i `PowerModeChanged` (Suspend);
  - Linux (Tmds.DBus.Protocol, jak portal): `ActiveChanged(true)` z org.cinnamon / org.freedesktop / org.gnome / org.mate .ScreenSaver, `login1.Session.Lock` i `PrepareForSleep(true)`;
  - bezczynność: klawiatura i mysz w oknach programu albo użycie hasła z bazy, sprawdzane co 30 s.

  Decyzja: połączenia, które w tej sesji wzięły hasło z bazy, są rozłączane (SSH.NET i pula FTP trzymają hasło w pamięci), oprócz tych z trwającym kopiowaniem.
- Pamięć: ograniczenie .NET - zwrócone hasło (string) jest niezmienne i nie da się go pewnie wyzerować, zostaje do sprzątnięcia przez GC. SSH.NET i FluentFTP i tak biorą string. Bufory bajtów są zerowane.
- Linux `prctl(PR_SET_DUMPABLE, 0)` (`ProcessHardening`):
  - **Włączane tylko przy haśle głównym** (przy starcie i po ustawieniu hasła). Bez niego hasła są w Secret Service, który każdy proces użytkownika może zapytać wprost, więc ochrona nic by nie dała.
  - Powód: xdg-desktop-portal otwiera `/proc/<pid>/root` wołającego i dla procesu niezrzucalnego dostaje EACCES, więc odrzuca okna wyboru plików.
  - W oknie „Baza hostów” wybór plików idzie przez `ProcessHardening.AllowPortalAsync` (na czas okna proces jest zwykły). Inne okna wyboru w programie (synchronizacja, klucze SSH, plik klucza) nie są owinięte. Jeśli test na Mincie pokaże, że nie działają przy haśle głównym, trzeba je owinąć tak samo.
- Testy Core (konsola poza repo, foldery tymczasowe, testowy magazyn haseł): 118/118. Obejmują:
  - tryb jawny i zaszyfrowany;
  - przeniesienie w obie strony (z błędami i cofaniem);
  - pytanie z wątku w tle / UI / wielu wątków / anulowanie;
  - 12 wątków z blokowaniem co 30 ms;
  - zmianę hasła;
  - eksport i import ze wszystkimi politykami, konfliktami kluczy i obcą paczką;
  - kopie i przycinanie;
  - automatyczną blokadę na sztucznym zegarze;
  - odłożenie bazy i `Changed` przez kontekst UI.
- Do sprawdzenia ręcznie (Windows i Mint):
  1. Bez hasła głównego: zapamiętać hasło SFTP, otworzyć „Baza hostów” (stan, liczba hostów, ścieżka).
  2. „Ustaw hasło główne…”: krótkie hasło daje pomarańczowe ostrzeżenie, różne hasła dają błąd. Po ustawieniu: komunikat o przeniesionych hasłach, wpis `explorer3000/...` znika z Menedżera poświadczeń (Mint: `secret-tool search explorer3000-target ...` / Seahorse), w folderze konfiguracji jest `hosts.e3k`, a `hosts.json` nie ma.
  3. Restart: hosty zablokowane. Pierwsze użycie pyta o hasło; złe hasło pokazuje komunikat i pozwala spróbować znowu; „Nie pamiętam hasła…” daje wyjaśnienie i odłożenie pliku (sprawdzić na kopii konfiguracji).
  4. Połączenie SFTP z zablokowaną bazą pyta o hasło główne, potem łączy bez pytania o hasło serwera.
  5. Win+L / blokada ekranu w Cinnamon / uśpienie: baza zablokowana, połączenie rozłączone (kropka w pasku), w pasku stanu komunikat. Trwające kopiowanie dużego pliku nie jest przerywane.
  6. „Blokuj po bezczynności” 5 min: bez ruchu w programie baza się blokuje, a z ruchem nie.
  7. Zmiana hasła głównego (złe obecne = błąd); usunięcie (hasła wracają do Menedżera / pęku kluczy, `hosts.json` bez haseł). Mint bez libsecret-tools: pytanie „usunąć mimo to”.
  8. Eksport JSON (otworzyć w edytorze: brak haseł). Eksport .e3kbak z innym hasłem, import na drugim komputerze albo w czystej konfiguracji (`EXPLORER3000_CONFIG_DIR`): podgląd, duplikaty, konflikt klucza (nadpisz / nowa nazwa), podsumowanie, klucze w `.ssh` z uprawnieniami 600 / ACL.
  9. Kopie: folder, hasło kopii, „Zrób kopię teraz”, lista, „Przywróć zaznaczoną…” (bez pytania o hasło, gdy pasuje zapamiętane), ograniczenie do N kopii, „Synchronizuj folder kopii…” otwiera kreator z folderem po lewej.
  10. Mint: przy haśle głównym `cat /proc/$(pgrep -f Explorer3000)/environ` i `gdb -p` odmawiają dostępu, a bez hasła głównego działają. Okna wyboru plików w „Baza hostów” działają; **sprawdzić też okna wyboru w synchronizacji i w „Klucze SSH”** (zob. wyżej).

## Linux: okno otwierania i zapisu (portal) i pasek folderów

Cel właściciela: gdy program na Linuksie otwiera okno wyboru pliku (np. „Prześlij plik” w przeglądarce), ma się pokazać Explorer3000. Gdy się nie da, wystarczy szybki dostęp do folderów Explorer3000. Dwie części, obie opcjonalne (domyślnie wyłączone).

### Plan

**Część 1: backend `xdg-desktop-portal` FileChooser.** Programy korzystające z portalu wywołują `org.freedesktop.portal.FileChooser`. `xdg-desktop-portal` (dalej xdp) przekazuje wywołanie do backendu `org.freedesktop.impl.portal.FileChooser` (`OpenFile`, `SaveFile`, `SaveFiles`, sygnatura `osssa{sv}` → `ua{sv}`), wybranego w `portals.conf`.

Fakty sprawdzone w źródłach xdp (1.14.4, 1.18.4, 1.20.0, 1.20.1, main) i w pakietach:

- Mint 21 (Ubuntu 22.04) ma xdp 1.14.4: bez `portals.conf`. Backend wybiera klucz `UseIn` w pliku `.portal`. Plik `.portal` bez `UseIn` 1.14 odrzuca (ostrzeżenie w logu, nic się nie dzieje).
- Mint 22.x ma w repozytorium „backport” xdp 1.20.0 (Ubuntu 24.04 sam ma 1.18.4). Mint Cinnamon: `/usr/share/xdg-desktop-portal/x-cinnamon-portals.conf` = `default=xapp;gtk;`. `xapp` nie ma FileChoosera, więc dziś okna rysuje `gtk`.
- Pliki `.portal` w katalogu użytkownika (`~/.local/share/xdg-desktop-portal/portals`) xdp czyta dopiero od 1.20.1. Wcześniej tylko z `/usr/share/xdg-desktop-portal/portals`, więc na Mincie 22 potrzebny jest plik systemowy: instaluje go `.deb` i AUR, a przy tar.gz program proponuje `pkexec`.
- `portals.conf` (od 1.17): pierwszy znaleziony plik zastępuje całą resztę (do 1.20.x). Kolejność: `~/.config/xdg-desktop-portal/`, `XDG_CONFIG_DIRS`, `/etc`, `XDG_DATA_HOME`, `XDG_DATA_DIRS`, `/usr/share`. W każdym katalogu najpierw `<pulpit małymi literami>-portals.conf`, potem `portals.conf`.
- Wybór backendu dzieje się raz, przy starcie xdp, tylko na podstawie plików `.portal`. Nie ma zapasowego backendu w trakcie pracy: gdy wybrany padnie, program dostaje odpowiedź 2 (Chrome wtedy pokazuje swoje okno GTK). Zmiana działa dopiero po restarcie xdp (`systemctl --user restart xdg-desktop-portal`) albo ponownym zalogowaniu.
- Lista `explorer3000;gtk` jest niebezpieczna w 1.18: xdp 1.18 ignoruje kolejność i sortuje backendy (najpierw pasujący `UseIn`, potem nazwa). W GNOME `gtk` ma `UseIn=gnome` i wygrałby z nami. Dlatego zapisujemy samo `org.freedesktop.impl.portal.FileChooser=explorer3000`. Gdy naszego pliku `.portal` nie ma (odinstalowany pakiet), xdp sam schodzi do `default=…`, potem do `UseIn`, a na końcu do `gtk`. Tak jest w 1.18 i w 1.20.
- xdp tworzy pośrednika do backendu bez flagi `DO_NOT_AUTO_START` i z wczytaniem właściwości (`GetAll`) synchronicznie przy swoim starcie. Backend musi więc szybko zająć nazwę i odpowiedzieć na `Properties`, zanim wystartuje interfejs.

Decyzje:

- **Model procesu:** osobny proces `explorer3000 --portal`, uruchamiany przez D-Bus (plik `.service`, nazwa `org.freedesktop.impl.portal.desktop.explorer3000`). Działa bez uruchomionego Explorer3000. Awaria okna wyboru nie zabiera otwartego eksploratora (i odwrotnie). Najpierw zajmuje nazwę na szynie i odpowiada na `Properties` / `Introspect`, dopiero potem startuje Avalonię. Po 10 minutach bez okna sam się kończy, a następne wywołanie uruchamia go ponownie.
  - Okno w zasobnikowej instancji odrzucone: musiałaby działać zawsze, a jej awaria zostawiałaby bez okna wyboru.
- **Biblioteka D-Bus:** `Tmds.DBus.Protocol` 0.94.1. Avalonia (`Avalonia.FreeDesktop`) już ją dociąga, więc nie ma nowej zależności. Niski poziom (`IPathMethodHandler`, `MessageWriter`, `Reader`) wystarcza.
- **Logika bez D-Bus w Core** (`Services/Portal`, testowalna na Windows):
  - parsowanie i walidacja opcji (`FileChooserRequest`);
  - filtry glob i MIME (`FileFilterMatcher`, `MimeGlobs` z `/usr/share/mime/globs2`);
  - adresy `file://` (`FileUri`);
  - edycja `portals.conf` (`PortalsConf`);
  - wersja xdp i co ona umie (`XdpVersion`);
  - rozpoznawanie okien wyboru pliku dla paska (`FileDialogDetector`);
  - mapowanie znaków na keysymy X11 (`X11Keys`).
- **Okno wyboru** (`Ui/FileChooserWindow.cs`):
  - lista plików w stylu panelu: kolumny Nazwa / Data modyfikacji / Typ / Rozmiar, sortowanie jak w Explorer3000 (`SortPrefs`), pliki ukryte jak w ustawieniach, Ctrl+H, pole szukania;
  - pole ścieżki, ← ↑, filtr typu pliku z `filters`, pole „Nazwa” przy zapisie, tryby „wiele plików” i „folder”, `choices` jako pola wyboru i listy, etykieta przycisku z `accept_label`, potwierdzenie nadpisania, Anuluj;
  - po lewej miejsca: „Otwarte w Explorer3000” (foldery paneli z `config.json`, bieżący obszar najpierw), „Przypięte”, „Ulubione” (pliki, tylko przy otwieraniu), folder domowy z podfolderami XDG, dyski i udziały.
  - Własny pasek zamiast klasy `Sidebar`: `Sidebar` i `FilePane` są związane z głównym oknem (`App.Ops`, przenoszenie plików, zapis konfiguracji). Proces portalu nie może zapisywać `config.json`, żeby nie ścigać się z działającym eksploratorem. Swoje dane (ostatni folder ogólnie i dla programu, rozmiar okna) trzyma w `~/.config/Explorer3000/portal.json`.
  - Start w `current_folder` / folderze `current_file`, potem w ostatnim folderze tego programu, potem ostatnim w ogóle, potem w Pobranych.
  - Okno jest ustawiane jako podrzędne (`WM_TRANSIENT_FOR`) wobec okna programu z `parent_window` = `x11:<XID>` i wyśrodkowane nad nim. Przy `wayland:` tylko wyśrodkowane.
- **Zapasowe okno systemowe:** przycisk „Okno systemowe” w oknie wyboru przekazuje to samo wywołanie do `org.freedesktop.impl.portal.desktop.gtk` (o ile jest zainstalowany) i oddaje jego odpowiedź, także `Close`. Tak samo dzieje się automatycznie, gdy:
  - nie da się otworzyć okna (brak ekranu, błąd Avalonii);
  - dwa poprzednie okna skończyły się awarią procesu (znacznik w `portal.json`).
- **Przełącznik** (⚙ → „Okna otwierania i zapisu” → okno z opisem i stanem): „Używaj Explorer3000 jako okna otwierania i zapisu plików”.
  - Włączenie:
    - plik `.service` w `~/.local/share/dbus-1/services`, gdy nie ma systemowego z pakietu albo wskazuje inny program;
    - plik `.portal` użytkownika przy xdp ≥ 1.20.1 i braku systemowego, inaczej przycisk „Zainstaluj plik portalu (pkexec)” z poleceniem do skopiowania;
    - wpis w `portals.conf`.
  - Wpis w `portals.conf`: gdy obowiązujący plik jest w `~/.config/xdg-desktop-portal`, edytujemy go: najpierw kopia `.explorer3000-kopia`, poprzednia wartość klucza zapisana w komentarzu. Gdy obowiązuje plik systemowy, tworzymy `~/.config/xdg-desktop-portal/<pulpit>-portals.conf` jako kopię systemowego z naszą linią (bez kopii zostałaby utracona reszta ustawień, np. `default=xapp;gtk;` i `Secret`).
  - Wyłączenie: plik utworzony przez nas jest usuwany, w edytowanym wraca poprzednia wartość. Usuwamy też nasze pliki `.service` i `.portal` użytkownika (rozpoznawane po komentarzu `# Explorer3000`). Pliki z pakietu zostają, ale bez wpisu w `portals.conf` nic nie robią.
  - Po zmianie: przycisk „Uruchom ponownie usługę portalu” (`systemctl --user restart xdg-desktop-portal.service`, stałe argumenty).
  - xdp < 1.17 (Mint 21): `portals.conf` nie działa. Włączenie instaluje przez `pkexec` osobny plik `/usr/share/xdg-desktop-portal/portals/explorer3000-mint21.portal` z `UseIn=<pulpit>`, a wyłączenie go usuwa.
  - Awaryjnie z terminala: `explorer3000 --portal-wylacz`, a w ostateczności usunięcie jednej linii z pliku `portals.conf` (ścieżkę pokazuje okno ustawień i `--diag`).
- **Pakiety:**
  - `.deb` instaluje `/usr/share/xdg-desktop-portal/portals/explorer3000.portal` (bez `UseIn`, więc 1.14 go pomija, a 1.17+ używa tylko na życzenie z `portals.conf`) i `/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.explorer3000.service`;
  - AUR instaluje to samo z archiwum (`explorer3000/portal/`);
  - tar.gz ma te pliki w `portal/`, a okno ustawień wyjaśnia, co zrobić.
- **Bezpieczeństwo:**
  - każda opcja jest sprawdzana co do typu i rozmiaru (limity na liczbę filtrów, wzorców, wyborów i długość napisów, ścieżki tylko bezwzględne i istniejące, nazwy bez `/`);
  - nieznane i błędne klucze są pomijane;
  - wynik zawiera tylko to, co użytkownik wybrał, jako `file://`;
  - żaden napis od programu wołającego nie trafia do powłoki ani do `Process`.

**Część 2: pasek folderów przy oknach rysowanych przez programy (tylko X11).** Starsze programy GTK3/Qt bez portalu rysują własne okno, którego nie da się podmienić.

- Gdzie działa: w procesie zasobnikowym / głównym (zna foldery otwartych paneli na żywo), tylko gdy włączone „Pasek folderów przy oknach otwierania i zapisu (X11)”. W sesji Wayland (`XDG_SESSION_TYPE=wayland` albo `WAYLAND_DISPLAY`) pozycja jest nieaktywna z wyjaśnieniem.
- Obserwacja: osobne połączenie libX11 (P/Invoke, bez xdotool) w osobnym wątku. `PropertyNotify` `_NET_ACTIVE_WINDOW` na oknie głównym ekranu, dla aktywnego okna:
  - typ `_NET_WM_WINDOW_TYPE`;
  - `WM_WINDOW_ROLE`;
  - `WM_CLASS`;
  - tytuł;
  - `WM_TRANSIENT_FOR`;
  - położenie.
  Własne okna (PID) są pomijane.
- Rozpoznanie (ostrożne, `FileDialogDetector`):
  - pewne: GTK3 `WM_WINDOW_ROLE=GtkFileChooserDialog`;
  - z heurystyki: okno typu DIALOG (albo z `WM_TRANSIENT_FOR`) z tytułem z listy („Otwórz”, „Zapisz”, „Zapisz jako”, „Wybierz plik”, „Prześlij plik”, „Open”, „Save”, „Save As”, „File Upload”, „Open File”, „Select File”…), z dopasowaniem całego tytułu albo jego początku, a nie dowolnego słowa;
  - nigdy własne okna.
- Pasek: małe okno bez ramki obok okna dialogowego (z prawej, a gdy brak miejsca, z lewej), zawsze na wierzchu, bez zabierania fokusu przy pokazaniu. Zawiera foldery otwarte w panelach (bieżący obszar najpierw) i przypięte, do 12 pozycji, oraz ✕ (ukryj dla tego okna). Znika, gdy okno dialogowe zniknie albo aktywne stanie się inne okno (poza samym paskiem).
- Klik:
  - GTK (rozpoznane po roli): sprawdzamy, że okno dalej istnieje i ma tę samą rolę i tytuł. Aktywujemy je (`_NET_ACTIVE_WINDOW`, źródło 2) i czekamy, aż naprawdę będzie aktywne (do 0,6 s). Potem XTest: Ctrl+L, Ctrl+A, ścieżka z `/` na końcu, Enter. Znaki spoza układu klawiatury (np. polskie litery bez AltGr) idą przez chwilowe przypisanie wolnego klawisza, jak w xdotool.
  - Przed każdą porcją znaków sprawdzamy, czy aktywne okno to dalej ten dialog. Jeśli nie, przerywamy.
  - Okna rozpoznane tylko z tytułu (Qt/KDE i inne): bez wysyłania klawiszy (nie wiadomo, które pole ma fokus, a Enter na liście mógłby wybrać plik). Klik kopiuje ścieżkę do schowka z podpowiedzią „wklej w polu nazwy”.
  - Klawisze idą tylko po kliknięciu w pasek i tylko do tego samego okna.

Kroki: 1) Core i program testowy, 2) serwer D-Bus i test na prawdziwej szynie w WSL, 3) okno wyboru, 4) przełącznik i pakiety, 5) pasek X11, 6) pomoc i HANDOFF.

### Zrobione (gałąź agenta, na bazie `feat/v1.2`), czeka na test ręczny na Mincie

Pliki:

- Core `Services/Portal`: `FileChooserRequest` (z `PosixPath`), `FileUri`, `FileFilterMatcher` (z `Glob`, `MimeGlobs`), `PortalsConf` (z `XdpVersion`, `PortalFiles`), `FileDialogDetector` (z `X11Keys`, `OpenFolders`), `PortalState` (`portal.json`: ostatni folder ogólnie i dla programu, rozmiar okna, licznik awarii). `AppConfig.FolderBarEnabled`.
- Linux `Services/Portal`:
  - `PortalService`: serwer D-Bus na `Tmds.DBus.Protocol`, obiekty Request, przekazywanie do gtk;
  - `DbusValues`: odczyt i zapis wartości D-Bus według sygnatury, bez `VariantValue`;
  - `PortalHost`: proces `--portal`, dziennik `~/.cache/Explorer3000/portal.log`, koniec po 10 min bezczynności, tryb bezpieczny po 2 awariach w ciągu doby;
  - `PortalSetup`: stan, włączanie i wyłączanie, `pkexec install`, restart xdp.
- Linux `Services/X11`: `Xlib` (P/Invoke libX11 i libXtst), `FolderBarWatcher` (wątek z własnym połączeniem X, pisanie przez XTest w bieżącej grupie XKB, znaki spoza układu przez chwilowe przypisanie wolnego klawisza).
- Linux `Ui`: `FileChooserWindow`, `FileDialogsWindow` (⚙ → „Okna otwierania i zapisu…”), `FolderBarWindow`, `MainWindow.FileDialogs.cs`.
- W plikach wspólnych tylko dopiski:
  - `Program.cs`: `--portal`, `--portal-wylacz`, stan portalu w `--diag`;
  - `App.cs`: gałąź trybu portalu;
  - `MainWindow.cs`: jedna pozycja menu;
  - `MainWindow.Background.cs`: start paska;
  - `HelpContent.cs`: temat Linux „Okna otwierania i zapisu”.
- Pakiety: `packaging/linux/portal/` (`explorer3000.portal`, plik `.service` z `/usr/bin/explorer3000 --portal`, `README.txt` dla tar.gz). `build-linux.sh` kopiuje je do archiwum i instaluje w `.deb` (`/usr/share/xdg-desktop-portal/portals`, `/usr/share/dbus-1/services`), PKGBUILD tak samo. `.deb` poleca `libxtst6`, AUR ma `libxtst` w optdepends.

Ważne przy dalszej pracy:

- Wyjątek z `IPathMethodHandler.HandleMethodAsync` zrywa całe połączenie z szyną (Tmds), dlatego każda obsługa jest w try/catch.
- `gdbus call` przed wywołaniem pyta o Introspect: bez odpowiedzi połączenie padało.
- `gdbus` z glib w Ubuntu 26.04 wysyła śmieci dla literału `b'…'` dłuższego niż kilka bajtów (widać w `dbus-monitor`). W testach ścieżki idą jako `[byte 0x…]`.

Jak sprawdzone (wszystko poza repo, w `scratchpad/portaltest`):

- Logika Core: 101/101 (parser opcji z limitami i złymi typami, `file://`, glob i MIME na prawdziwym `globs2` z WSL, `portals.conf` w obie strony, wersje xdp, rozpoznawanie okien, `PortalState`).
- Prawdziwa szyna D-Bus w WSL (`dbus-run-session`, aktywacja przez plik `.service`, `gdbus`), 20/20:
  - Introspect, GetAll, Ping;
  - OpenFile z filtrami, wyborami i folderem; SaveFile; SaveFiles;
  - anulowanie, `Request.Close` w trakcie okna, usunięcie obiektu Request po odpowiedzi;
  - przekazanie do udawanego backendu gtk (przycisk i wyjątek okna), razem z `ay` i wyborami;
  - złe opcje pominięte, zła sygnatura daje błąd.
- `PortalSetup` na fałszywym katalogu domowym w WSL (zmienne XDG, `X-Cinnamon`), 26/26:
  - nowy `~/.config/xdg-desktop-portal/x-cinnamon-portals.conf` jako kopia systemowego, z zachowanymi `default=xapp;gtk;` i `Secret`;
  - edycja własnego `portals.conf` z kopią i przywróceniem bajt w bajt;
  - plik z pustym `[preferred]` zastąpiony i przywrócony z kopii;
  - usługa z pakietu nie jest dublowana, a przy zepsutej powstaje własna.
- Brak ekranu (`XOpenDisplay failed`): usługa działa dalej i odpowiada 2, bez awarii procesu.
- Prawdziwy Explorer3000 (`--portal`, publikacja linux-x64) w Xvfb w WSL, aktywowany przez D-Bus, sterowany xdotool, 15/15:
  - OpenFile z filtrem PNG, wyborem i nieistniejącym rodzicem `x11:` (BadWindow nie przerywa): dwuklik zwraca plik, wybory i bieżący filtr;
  - wiele plików (Ctrl+A, „Otwórz”);
  - SaveFile: pytanie „Plik już istnieje”, anulowanie; nowa nazwa w podanym folderze;
  - wybór folderu, SaveFiles, `Request.Close` zamyka okno;
  - `portal.json` zapisany, a `config.json` nietknięty.
  - Xvfb i xdotool rozpakowane z `apt-get download` do `/tmp`, bez instalacji w systemie. `xkbcomp` podany przez prywatną przestrzeń montowania (`unshare`).
  - Wpisywanie tekstu przez XTest nie dociera do pól Avalonii w gołym Xvfb bez menedżera okien i lokalizacji; skróty (Ctrl+L, Ctrl+A, Enter, Escape) działają. Pisanie w polach sprawdzić ręcznie.
- Znaleziony błąd: bez `~/.config` `GetFolderPath(ApplicationData)` zwraca pusty napis i ścieżka była względna (proces z D-Bus pisał w katalogu roboczym). `PortalState` używa `DoNotVerify`. `ConfigService.Dir` ma ten sam problem (poza zakresem tej zmiany, na prawdziwym pulpicie `~/.config` istnieje).
- Build Linux i Windows: 0 błędów.

Do sprawdzenia ręcznie na Mincie 22 (xdp 1.20.0, Cinnamon, X11), najlepiej z `.deb`:

1. ⚙ → „Okna otwierania i zapisu…”: stan pokazuje wersję xdp i plik `/usr/share/xdg-desktop-portal/x-cinnamon-portals.conf`. Włącz, zgódź się na restart usługi. Powstaje `~/.config/xdg-desktop-portal/x-cinnamon-portals.conf` z `default=xapp;gtk;` i naszą linią.
2. Chrome / Chromium: „Prześlij plik” na dowolnej stronie. Pokazuje się okno Explorer3000 nad przeglądarką, z folderami paneli, przypiętymi i ulubionymi po lewej. Sprawdź wybór pliku, kilku plików (Ctrl / Shift), filtr typu, Ctrl+H, Ctrl+L, wpisanie ścieżki, wstecz / w górę.
3. Chrome: „Zapisz stronę jako”: nazwa zaznaczona bez rozszerzenia, pytanie o zastąpienie, zapis w wybranym folderze.
4. Firefox z `widget.use-xdg-desktop-portal.file-picker = 1`: to samo, a do tego pole wyboru albo lista z `choices`, jeśli się pojawi.
5. „Okno systemowe” w oknie Explorer3000 otwiera zwykłe okno GTK, a jego wynik trafia do programu.
6. Zamknij okno ✕ i Escape: program dostaje anulowanie. Drugie okno otwiera się w ostatnim folderze tego programu.
7. `explorer3000 --portal-wylacz` w terminalu przywraca okna GTK (po restarcie usługi, który robi samo polecenie).
8. Wyłączenie w ustawieniach: plik w `~/.config/xdg-desktop-portal` znika, okna znowu są systemowe.
9. Wersja tar.gz: przycisk „Zainstaluj plik portalu (pkexec)” (Mint 22 ma xdp < 1.20.1).
10. Pasek folderów (⚙ → to samo okno, druga opcja), X11:
    - okno GTK3 „Otwórz” (np. gedit / xed → Otwórz, LibreOffice z oknami GTK): pasek z prawej strony okna, klik przełącza folder;
    - sprawdź ścieżkę z polskimi literami oraz układ PL i drugi układ (np. US);
    - przy zapisie przełączenie folderu czyści pole nazwy (tak działa GTK po Enter na ścieżce);
    - okno Qt / KDE: pasek kopiuje ścieżkę do schowka;
    - pasek nie zabiera fokusu przy pokazaniu i znika po zamknięciu okna;
    - ✕ chowa go dla tego okna;
    - Caps Lock: zamiast pisania kopiuje ścieżkę.
11. Mint 21 (xdp 1.14, jeśli ktoś ma): włączenie instaluje przez pkexec `explorer3000-mint21.portal` z `UseIn`; sprawdzić, czy xdp go wybiera.

Ryzyka i ograniczenia:

- Wybór backendu w xdp 1.14 przy kilku plikach z pasującym `UseIn` (Mint 21) nie jest sprawdzony.
- Firefox domyślnie nie używa portalu poza Flatpakiem. Okna GTK3 bez `GTK_USE_PORTAL=1` też nie, dla nich jest pasek.
- XTest w GTK zależy od skrótu Ctrl+L. Jeśli okno ma fokus w polu wyszukiwania, Ctrl+L i tak otwiera pole ścieżki, ale nie jest to sprawdzone na wszystkich wersjach GTK3.

## Hosty: uruchamianie RDP, VNC, WWW i własnego programu (agent „launchery”)

Pliki: Core `Services/HostCommand.cs` (budowanie poleceń, walidacja, `LaunchApproval`, `HostTools`), `Models/HostViewerSettings.cs` (`AppConfig.HostViewers`), `HostMethod.ApprovedCommandHash`; Windows `Services/HostLaunch.cs` (+ `RdpCredential`), `Dialogs/HostLaunchDialogs.cs`; Linux `Services/HostLaunch.cs`, `Ui/HostLaunchDialogs.cs`. Pasek boczny woła tylko `HostLaunch.CanLaunch / LaunchAsync / ShowSettings(Async)`.

Polecenia (zawsze bez powłoki, `ProcessStartInfo.ArgumentList`):

- RDP Windows: `mstsc.exe /v:host:port`. Hasło z `Remote.Secrets` (cel `host.SecretTarget(m)`) zapisywane przed połączeniem przez `CredWrite` jako `TERMSRV/host` (typ domenowy, trwałość „sesja logowania”). Bez zapamiętanego hasła i bez istniejącego `TERMSRV/host` małe okno: „Zapamiętaj hasło” albo niech pyta mstsc (odmowa pamiętana do końca sesji programu). Nigdy `cmdkey /pass:`.
- RDP Linux: `remmina -c rdp://user@host:port` (użytkownik zakodowany %XX; Remmina pyta o hasło); bez Remminy `xfreerdp3|xfreerdp /v:host:port /u:user /from-stdin /cert:tofu` (FreeRDP 2: `/cert-tofu`), hasło + nowa linia na stdin, nigdy `/p:`. Wersję `xfreerdp` sprawdza `xfreerdp /version`. Gdy xfreerdp skończy się błędem w ciągu 20 s, okno z końcem jego komunikatów.
- VNC Windows: `tvnviewer.exe host::port` (Program Files / (x86) albo wskazany), albo inny program z szablonem (domyślnie `{host}::{port}`); okno ustawień podpowiada wykryte RealVNC, UltraVNC, TigerVNC.
- VNC Linux: `remmina -c vnc://user@host:port`, potem `vncviewer host::port`, potem `gvncviewer host:ekran` (tylko porty 5900-5999), albo inny program.
- WWW: `method.Url` (bez schematu = `https://`) albo `https://adres[:port]/` (http dla 80); tylko http/https; Windows ShellExecute adresu, Linux `xdg-open`.
- Własny program: szablon dzielony na argumenty (spacje, `"…"` / `'…'`, podwojony cudzysłów = znak), potem podstawienie `{host}` = `{address}` = adres, `{port}`, `{user}`, `{key}` w każdym argumencie (jedno przejście). Argument, który był samą zmienną i wyszedł pusty, znika. Program szukany w PATH bez bieżącego folderu. Dla `.bat`/`.cmd` użyte wartości nie mogą mieć znaków `&|<>^%!"()`.
- Inny program w metodzie RDP/VNC (`HostMethod.Program`) też jest traktowany jak własny program (domyślne argumenty `/v:{host}:{port}` albo `{host}::{port}`).

Bezpieczeństwo:

- Walidacja: adres bez „-” na początku, bez spacji i znaków sterujących, tylko litery/cyfry/`.-_` albo poprawny IPv6; użytkownik bez „-” na początku, spacji, znaków sterujących i `"'`$;&|<>(){}[]*?!%^~#,=/:`; port 1-65535; klucz bez „-” na początku i cudzysłowu.
- Zgoda na program z bazy hostów: okno z programem (pełna ścieżka), argumentami po jednym w wierszu i szablonem; domyślny przycisk „Anuluj”. `ApprovedCommandHash` = HMAC-SHA256(rodzaj, program, szablon) kluczem z pliku `launch-approval.key` w folderze konfiguracji (Linux prawa 600). Baza od kogoś innego niesie jego skrót, który tu nie pasuje, więc i tak pyta. „Cofnij wszystkie zgody…” w ustawieniach usuwa klucz.
- Sekrety nie trafiają do config.json, hosts.json, plików tymczasowych ani argumentów.

Testy automatyczne: konsola poza repo (204 sprawdzenia `HostCommand`/`LaunchApproval`/`HostTools`: polecenia, walidacja, `-oProxyCommand=calc`, wartości ze spacjami i cudzysłowami, próby wyjścia z cudzysłowu w szablonie, URL-e `file:`/`javascript:`, HMAC z innym kluczem). Żadnego okna ani programu nie uruchomiono.

Test ręczny, Windows (osobna konfiguracja: `EXPLORER3000_CONFIG_DIR`):

1. Hosty → ustawienia programów połączeń: mstsc „wbudowany”, TightVNC „znaleziono w …” albo „nie znaleziono” z podpowiedzią i przyciskiem strony pobierania; „Wskaż tvnviewer.exe…”, „Inny program” z Przeglądaj, wykryte RealVNC/UltraVNC jako przyciski. Zapis i ponowne otwarcie zachowuje wybór.
2. RDP z użytkownikiem, bez hasła: okno „Pulpit zdalny”; bez „Zapamiętaj” mstsc pyta sam; ponowne kliknięcie w tej sesji już nie pyta. Z „Zapamiętaj”: łączy bez pytania; w Menedżerze poświadczeń jest `Explorer3000/rdp/…` (ogólne) i `TERMSRV/host` (Poświadczenia systemu Windows). Po wylogowaniu `TERMSRV/host` znika, a następne połączenie zapisuje je znowu.
3. Menedżer zadań → Szczegóły → kolumna „Wiersz polecenia” dla mstsc: tylko `/v:host:port`, bez hasła.
4. RDP na inny port (np. 13389) i adres IPv6.
5. VNC z TightVNC (host::port, przeglądarka pyta o hasło); po przełączeniu na RealVNC/UltraVNC - ten sam host.
6. WWW: bez adresu (`https://adres/`), port 80 (http), port 8443, własny adres `nas.lan/ui`; adres `file:///C:/Windows` - komunikat o http/https.
7. Własny program (np. `putty.exe`, argumenty `-ssh {user}@{host} -P {port}`): pierwsze kliknięcie pokazuje okno zgody (Enter = Anuluj); po „Uruchom” następne bez pytania; po zmianie argumentów w edytorze hosta znowu pyta. Restart programu: nie pyta.
8. Import bazy z innego komputera z własnym programem i `ApprovedCommandHash`: pyta mimo zapisanego skrótu.
9. Host z adresem `-oProxyCommand=calc` albo użytkownikiem ze spacją: czytelny komunikat, nic się nie uruchamia.

Test ręczny, Mint:

1. Programy połączeń: stan Remminy (z wtyczkami RDP/VNC albo podpowiedź `remmina-plugin-rdp`/`-vnc`), FreeRDP, vncviewer, gvncviewer.
2. RDP przez Remminę: `rdp://user@host:port`, Remmina pyta o hasło. Użytkownik `DOMENA\jan` - sprawdzić, czy Remmina odczytuje `%5C` (ryzyko niżej).
3. RDP przez xfreerdp (tryb „xfreerdp” w ustawieniach): pytanie o hasło z „Zapamiętaj” (wymaga libsecret-tools), połączenie; `ps -ef | grep freerdp` - brak hasła w argumentach. Złe hasło: okno z błędem xfreerdp. Mint 21: `xfreerdp` 2.x (`/cert-tofu`), Mint 22: `xfreerdp3` jeśli jest freerdp3-x11.
4. VNC przez Remminę, potem bez Remminy przez vncviewer (TigerVNC), gvncviewer na porcie 5901.
5. WWW przez xdg-open. Własny program z oknem zgody: program graficzny, np. `firefox` z argumentami `https://{host}:{port}/` (ssh nie nadaje się: potrzebuje terminala).

Ryzyka i pytania:

- Remmina i użytkownik z `\` albo `@`: kodujemy %XX; nie sprawdzone, czy każda wersja Remminy to dekoduje.
- xfreerdp z `/cert:tofu` ufa certyfikatowi przy pierwszym połączeniu bez pytania (pytanie w konsoli czytałoby hasło ze stdin). Zmieniony certyfikat = odmowa i okno z błędem.
- Windows: Credential Guard może blokować zapisane poświadczenia dla RDP („nie można użyć zapisanych poświadczeń”) - wtedy mstsc pyta sam.
- Walidacja użytkownika (bez spacji) odrzuca konta Windows typu „Jan Kowalski” - decyzja właściciela z planu; do zmiany, jeśli przeszkadza przy RDP (tam użytkownik nie idzie w argumentach).
- `{host}` i `{address}` dają to samo (adres); jeśli `{host}` miał być nazwą wyświetlaną, zmienić w `HostCommand.Values`.
- Import paczki (`HostsBundle.RestoreSecrets`) zapisuje dowolne cele z paczki; warto ograniczyć do celów hostów z paczki (zakres agenta „sejf”). Klucz zgód nie jest w magazynie sekretów, więc paczka go nie podmieni.
- „Zapomnij hasło” w pasku bocznym dla RDP na Windows powinno wołać `HostLaunch.ForgetRdpPassword` (usuwa też `TERMSRV/host`).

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
