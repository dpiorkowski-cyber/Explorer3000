# HANDOFF: Explorer3000 na Androida (gałąź `feat/android`)

Osobny plik, żeby nie było konfliktów z `HANDOFF.md` (faza 1.5 desktopu idzie równolegle na `feat/v1.5`).
Założenia właściciela: `HANDOFF.md`, sekcja „Plan: faza 1.5 (desktop) i Android”.

## Założenia (skrót)

- Trzeci program w tym samym repo: `src/Explorer3000.Android` (Avalonia + wspólny `Explorer3000.Core`), nie fork.
- Minimum: jeden panel (dwa na tablecie / w poziomie), pliki telefonu i karty SD; hosty SFTP / FTPS / FTP z Core
  (SMB osobno, np. SMBLibrary); łączenie z udostępnieniami PC i udostępnianie folderu z telefonu (HTTPS / FTPS);
  synchronizacja w tle (zdjęcia → PC / NAS); import hostów z `.e3kbak`.
- Bez układów 3x3, widoku analityka, terminala.
- Hasła: Android Keystore (nowa implementacja magazynu).
- Dystrybucja: APK w Releases z CI, osobne tagi `android-vX.Y.Z` (nie uruchamiają wydania desktopu).
- Właściciel nie ma Androida: agent sprawdza w emulatorze, testy na telefonie później.

## Środowisko budowania (maszyna właściciela, 2026-12-17)

- **SDK .NET 10.0.405** - wymaga go Avalonia.Android 12.x (cel `net10.0-android36.0`). Zainstalowane **tylko dla
  użytkownika** w `%LOCALAPPDATA%\dotnet10` (`dotnet-install.ps1 -Channel 10.0 -NoPath`): systemowe `dotnet` zostaje
  na SDK 8.0.134, więc buildy desktopu (i sesja `feat/v1.5`) się nie zmieniają.
- **Obciążenie `android` 36.1.135** w tej kopii .NET (`& "$env:LOCALAPPDATA\dotnet10\dotnet.exe" workload install android`).
- **JDK 17** (Microsoft OpenJDK 17.0.14) w `%LOCALAPPDATA%\Android\jdk-17` i platforma `android-36` w Android SDK
  (`%LOCALAPPDATA%\Android\Sdk`, był już na maszynie) - oba z `-t:InstallAndroidDependencies`
  (`-p:AndroidSdkDirectory=… -p:JavaSdkDirectory=… -p:AcceptAndroidSDKLicenses=True`). Uwaga: w systemie jest też
  JDK 25 (nieobsługiwany, błąd XA0030) i JRE 8 w PATH - stąd jawne `JavaSdkDirectory` w skrypcie.
- Emulator: AVD `Medium_Phone_API_37.0` (x86_64, był już na maszynie). Uruchamiać bez okna, żeby nie zabierać fokusu:
  `emulator -avd Medium_Phone_API_37.0 -no-window -no-audio -no-boot-anim -no-snapshot-save`, potem `adb install -r`,
  start `adb shell monkey -p io.github.explorer3000 -c android.intent.category.LAUNCHER 1`, zrzut
  `adb shell screencap -p /sdcard/x.png` + `adb pull` (nie `exec-out … >` w PowerShellu - psuje PNG), koniec `adb emu kill`.

## Budowanie

`.\build-android.ps1` → `dist\Explorer3000-android.apk` (Release, podpisany kluczem debug - do testów, nie do wydania).
Skrypt ustawia na czas builda `Explorer3000Android=true` i `JavaSdkDirectory` i przywraca je po sobie
(zostawione w sesji psuły następny build desktopu na SDK 8).

## Kroki

1. [x] Środowisko: SDK 10 + obciążenie android + JDK 17 (2026-12-17).
2. [x] Pusty projekt `Explorer3000.Android` (Avalonia 12.2.1, Fluent, ten sam akcent co desktop) z wspólnym Core;
   buduje APK (69 MB), sprawdzony w emulatorze: start bez wyjątków, tekst z `L.T` po angielsku ze słownika
   `en/android`, `ConfigService.Dir` = `/data/user/0/io.github.explorer3000/files/.config/Explorer3000`.
3. [x] Jeden panel z plikami telefonu i karty SD (2026-12-17). **Decyzja właściciela: pełny dostęp**
   (`MANAGE_EXTERNAL_STORAGE`, nie Storage Access Framework) - APK z GitHub Releases, bez wymogów Google Play.
   - `Services/StorageAccess.cs`: Android 11+ ekran „Dostęp do wszystkich plików” dla tej aplikacji (zapas: lista
     wszystkich aplikacji), Android 7-10 zwykłe uprawnienia (+ `requestLegacyExternalStorage` dla 10). Bez dostępu
     `Ui/MainView` pokazuje prośbę; po powrocie do programu (`MainActivity.OnResume` → `App.Resumed`) sprawdza ponownie.
   - `Services/PhoneVolumes.cs`: „Ten telefon” = `StorageManager.StorageVolumes` (Android 11+, nazwy od systemu - w jego
     języku), na 7-10 korzenie z `GetExternalFilesDirs`; wolne / całość z `StatFs`.
   - `Ui/FilePane.cs`: lista (ikony i kolory jak `Explorer3000.Linux/Ui/Look.cs` - kopia w `Ui/Look.cs`), sortowanie
     `FileItem.Compare`, ukryte pominięte, dotknięcie folderu = wejście, strzałka i systemowe Wstecz = wyżej
     (`TopLevel.BackRequested`; na „Ten telefon” Wstecz zamyka program). Wiersze ok. 56 dp.
   - Sprawdzone w emulatorze: prośba → przycisk otwiera ustawienia → przełącznik → powrót pokazuje nośniki;
     pamięć wewnętrzna, Download, karta SD (`/storage/0000-0000`), Wstecz poziom po poziomie; po polsku
     (`adb shell cmd locale set-app-locales io.github.explorer3000 --locales pl-PL`) i po angielsku.
   - Uwaga: na Androidzie są globalne `using Android.Widget` itd. - `Button` / `ProgressBar` kolidują z Avalonią;
     w csproj `<Using Remove="Android.Widget" />`.
4. [x] Pliki, operacje, dwa panele, serwery, CI (2026-12-17). Wszystko sprawdzone w emulatorze (Android 37, pionowo
   i poziomo, po polsku).
   - **Otwieranie** (`Services/FileOpener.cs`): `ACTION_VIEW` przez `FileProvider` (`io.github.explorer3000.files`,
     `Resources/xml/file_paths.xml`: `root-path` + `cache-path`), typ MIME z rozszerzenia; brak aplikacji → komunikat.
     Plik z serwera najpierw do `CacheDir/remote/…` (okno postępu), potem tak samo. **Udostępnij** = `ACTION_SEND(_MULTIPLE)`.
   - **Operacje** (`Ui/FilePane.cs`): długie dotknięcie zaczyna zaznaczanie (dotknięcia dokładają / zdejmują, ✓ = wszystko,
     ✕ / Wstecz = koniec). Pasek na dole: Kopiuj, Przenieś (schowek `Services/FileClipboard.cs` → „Wklej tutaj (N)” /
     „Przenieś tutaj (N)” w dowolnym folderze), Kopiuj / Przenieś do drugiego panelu, Zmień nazwę (zaznaczona nazwa bez
     rozszerzenia, `Renamer.Validate`), Usuń (bez kosza - ostrzeżenie w pytaniu), Udostępnij (tylko pliki lokalne);
     „+” w nagłówku = nowy folder. Kopiowanie: lokalnie `Transfer.Plan/Execute` (konflikty: Zastąp / Pomiń / Zachowaj oba;
     wklejenie w tym samym folderze = „nazwa (2)”), z serwerem `RemoteTransfer` (Zastąp / Pomiń). Po operacji
     odświeżają się oba panele (`FilePane.FilesChanged`).
   - **Okna** (`Ui/Dialogs.cs`): warstwa nad widokiem (stos), Wstecz / tło = Anuluj, okno postępu z „Przerwij”.
     Warstwa kończy się nad klawiaturą ekranową (`TopLevel.InputPane`, Avalonia nie zmniejsza widoku), pole z fokusem
     przewijane do widoku, Enter w ostatnim polu = główny przycisk (we wcześniejszych - następne pole).
   - **Dwa panele**: szerokość ≥ 700 dp (telefon w poziomie, tablet); panele zachowują stan przy obrocie.
   - **Serwery** (`Ui/ServerDialogs.cs`, `App.InitRemote`): sekcja „Serwery” na „Ten telefon”; „Dodaj serwer…”, długie
     dotknięcie = Edytuj / Usuń. Baza `HostsStore` z Core (ten sam format co desktop), pytania o klucz hosta SSH,
     certyfikat FTPS i hasło (z „Zapamiętaj”) jako okna. Przeglądanie, pobieranie / otwieranie, wysyłanie, nowa nazwa,
     usuwanie, nowy folder - jak lokalnie. Sprawdzone na serwerach testowych w WSL (asyncssh SFTP :2222, pyftpdlib
     FTPS :2121 z `masquerade_address 10.0.2.2`, tryb pasywny); hasło i certyfikat pamiętane po restarcie programu.
   - **Hasła** (`Services/KeystoreSecretStore.cs`): klucz AES-256-GCM w Android Keystore (alias `explorer3000-secrets`,
     nie opuszcza sprzętowego magazynu), szyfrogramy w `secrets.json` w `ConfigService.Dir`; `allowBackup=false`.
   - **Marginesy systemu**: `SafeAreaPadding` przychodzi przy starcie w pikselach (RenderScaling jeszcze 1), później
     w dp - przeliczenie `gęstość / RenderScaling` w `MainView` (inaczej po pierwszej klawiaturze nagłówek wchodził
     pod pasek stanu).
   - **CI**: `android-build.yml` (z filtrem `paths:`, niżej; wcześniej zadanie w `build.yml`) ma zadanie `android` (SDK 10 + `workload install android` + JDK 17, APK podpisany kluczem
     testowym jako artefakt `android-apk`). `android-release.yml`: tag `android-vX.Y.Z` (albo `-experimental.N`) →
     sprawdzenie zgodności z `ApplicationDisplayVersion`, versionCode `(X*10000+Y*100+Z)*100 + 99` (testowa: `+ N`),
     podpis kluczem z sekretów, `Explorer3000-X.Y.Z-android.apk` w Releases **z `make_latest: false`** (desktopowy
     program sprawdza `/releases/latest`; tag `android-v…` i tak nie przechodzi przez `Updates.TryParseVersion`).
     Ścieżka podpisu sprawdzona lokalnie jednorazowym kluczem (apksigner: CN=test, versionCode z parametru).
5. [x] **Rozmiar APK - zostaje pełne AOT (66 MB).** ABI są już tylko dwa (arm64-v8a, x86_64), przycinanie IL działa.
   Pomiary w emulatorze (zimny start, mediana z 5× `am start -W`):

   | Wariant | APK | Start |
   | --- | --- | --- |
   | pełne AOT (`AndroidEnableProfiledAot=false`) | 66 MB | ok. 1,9-2,5 s |
   | domyślne AOT profilowane | 40,8 MB | ok. 4,5 s |

   Profil .NET nie obejmuje Avalonii, a własnego profilu nie da się nagrać: `Mono.AotProfiler.Android` (9.0.0) na
   .NET 10 kończy się „The 'aot' profiler wasn't found” (brak `libmono-profiler-aot.so`). `AndroidStripILAfterAOT`
   nie zmniejszało magazynu zestawów (9,19 MB bez zmian). Wrócić do tematu, gdy będzie narzędzie profilu dla .NET 10.
6. [x] **Import serwerów z `.e3kbak`** (`Ui/HostImport.cs`): stuknięcie pliku `.e3kbak` w panelu → potwierdzenie →
   hasło (pętla z komunikatem „Złe hasło”) → przy duplikatach wybór Pomiń / Zastąp / Zachowaj oba →
   `HostsVault.Apply` (Core, jak na komputerze: hasła do Keystore, klucze SSH do `SshKeys.Folder`) → podsumowanie
   z informacją, ile serwerów ma dostęp do plików (tylko te widać na telefonie; RDP-only zostają w bazie).
   Ustawienia programu z pełnej kopii są na telefonie pomijane. Baza zablokowana hasłem głównym - komunikat (odblokowanie
   na telefonie jeszcze nie istnieje). Sprawdzone w emulatorze: złe hasło, import 3 hostów / 2 haseł, ponowny import
   (okno duplikatów, Pomiń), połączenie SFTP z zaimportowanym hasłem bez pytania.
7. [x] **Udziały SMB** (klient SMBLibrary 1.5.8.1, SMB 2/3, tylko cel Android w Core):
   - Dane jak na desktopie: sposób `HostMethodKind.Smb` (udział + podfolder w `Share`, użytkownik hosta, port tylko
     inny niż 445) - hosts.json zostaje zgodny. `Services/PhoneServers.cs` (Android) robi z niego w locie
     `RemoteConnection` z nowym `RemoteProtocol.Smb` (Id = Id sposobu, udział jako `StartPath`, pusty użytkownik =
     gość) i podaje go `Remote.Connections`; okno serwera ma „SMB (udział Windows, NAS)” z polem „Udział i folder”.
   - Core: `Services/RemoteSmb.Android.cs` (dostawca `IRemoteProvider` jak FTP: pula 2 sesji na połączenie, hasło
     z Keystore / pytanie, „DOMENA\użytkownik”, gość: „guest” bez hasła, potem sesja anonimowa). Adres
     `smb://user@host:445/UDZIAŁ/ścieżka`, „/” = lista udziałów (bez kończących się na `$`). Schemat `smb://` jest
     „zdalny” tylko na Androidzie (`RemotePath.SmbClient`) - na Linuksie to adres gvfs i ma zostać lokalny.
   - Port inny niż 445: publiczne `Connect` biblioteki zna tylko 445, więc wewnętrzne `Connect(adres, transport,
     port)` przez refleksję (`[DynamicDependency]`, wersja pakietu przypięta). Dzięki temu też test w emulatorze.
   - Licencja SMBLibrary: **LGPL-3.0-or-later** (program MIT, kod otwarty, biblioteka bez zmian) - do decyzji
     właściciela, czy to akceptuje i gdzie pokazać informację o bibliotece (np. „O programie” na telefonie).
   - Test w emulatorze z serwerem impacket w WSL (port 4445): lista udziałów, udział startowy, otwarcie pliku,
     nowy folder, zmiana nazwy, wysłanie folderu z podfolderami, pobranie folderu (daty z serwera zachowane),
     usuwanie rekurencyjne, złe hasło → pytanie → zapamiętanie. Daty wysłanych plików: impacket ustawia je
     niestandardowo (bierze ChangeTime), więc niesprawdzone - wysyłamy `FileBasicInformation.LastWriteTime` wg
     MS-FSCC; **sprawdzić na Windows / Sambie** (wraz z SMB 3 z wymuszonym szyfrowaniem i kontem Microsoft).
8. [x] **Udostępnianie folderu z telefonu (FTPS)**: zaznaczony folder → „Udostępnij w sieci…” → okno (nazwa,
   użytkownik i hasło albo gość tylko do odczytu, tylko do odczytu, port 2121) → start i szczegóły (adresy
   `ftps://…`, odcisk certyfikatu, Zatrzymaj / Uruchom / Edytuj / Usuń); lista w „Ten telefon” → „Udostępnione
   foldery” ze stanem. Serwer, zabezpieczenia (TLS obowiązkowy, tylko sieć lokalna, blokada po złych hasłach,
   zamknięcie w folderze) i certyfikat - bez zmian z Core (`ShareManager` / `FtpsShareServer`); lista w config.json
   (`SharedFolders`, format desktopu), hasło w Keystore. Dopóki coś działa - usługa pierwszoplanowa
   `Services/ShareService.cs` (typ `specialUse` z opisem w manifeście, powiadomienie z adresem i „Zatrzymaj”,
   blokada Wi-Fi i procesora); po zabiciu procesu nic nie startuje samo. Prośba o powiadomienia (Android 13+) przy
   pierwszym starcie; zgoda po starcie usługi - powiadomienie wysyłane jeszcze raz po powrocie do programu.
   Sprawdzone w emulatorze z komputera przez `adb forward` (curl): lista, pobranie, wysłanie pliku, złe hasło
   i połączenie bez TLS odrzucone, `..` nie wychodzi z folderu, działa w tle przy wygaszonym ekranie, „Zatrzymaj”
   w powiadomieniu kończy serwer i usługę, po ponownym uruchomieniu programu udostępnienie jest na liście
   (zatrzymane). Strona HTTPS z telefonu - osobny krok (bez Kestrela).
9. [x] **Synchronizacja z serwerem i w tle** (np. DCIM → NAS): zaznaczony folder → „Synchronizuj z serwerem…” →
   wybór serwera → połączenie od razu (klucz, certyfikat i hasło potwierdza się w oknie - w tle nie ma kogo zapytać)
   → okno zadania (nazwa, folder na serwerze, rodzaj, w tle: ręcznie / co godzinę / 6 / 12 godzin) → zapis
   i pierwsze uruchomienie z postępem. Lista w „Ten telefon” → „Synchronizacja” (odstęp, ostatnie uruchomienie),
   dotknięcie: Uruchom teraz / Edytuj / Usuń.
   - Dane i silnik z Core bez zmian: `AppConfig.SyncJobs` (format desktopu, jedna para: lewa = telefon, prawa =
     serwer), odstęp jako `SyncSchedule` „Interval”, `SyncEngine.Plan/Execute`, `SyncRunner` (blokada, status,
     dziennik, historia). Rodzaje z opisami pod telefon; domyślny „Kopia na serwer” (Update, nic nie usuwa).
     Wykluczenia: domyślne desktopu + `.thumbnails`, `.trashed-*`, `.pending-*` (galeria Androida).
   - Kosz: Android nie ma kosza plików - usunięte / zastąpione po stronie telefonu idą do `.explorer3000-kosz`
     w folderze pary (`SyncBin`, jak na desktopie bez kosza systemu); po stronie serwera - kosz synchronizacji z Core.
   - W tle: `Services/SyncJobService.cs` (JobScheduler, bez nowych pakietów; okresowe, tylko sieć bez limitu,
     `setPersisted` - przetrwa restart). Proces bez okna: połączenia z bazy hostów, hasła z Keystore, bez pytań
     (jak `SyncRemoteUnattended` na desktopie); błąd = powiadomienie, sukces - cicho. Przy starcie programu
     `PhoneSync.Reconcile` uzgadnia harmonogram systemu z listą (wymuszone zatrzymanie aplikacji w ustawieniach
     kasuje jej zadania - wracają po otwarciu programu).
   - Sprawdzone w emulatorze z SFTP w WSL: nowe zadanie, pierwsze uruchomienie (8 plików, 3 foldery), nowy plik
     w telefonie wysłany przez zadanie w tle przy zabitym procesie programu (`cmd jobscheduler run -f`).
   - Do wiadomości: zwykłe zadanie JobScheduler ma limit czasu (ok. 10 min na Androidzie 14+); duża pierwsza
     kopia zdjęć lepiej „Uruchom teraz” z otwartym programem, a w tle dokończy następne uruchomienie (skopiowane
     pliki są pomijane). Ewentualnie później: zadanie „user-initiated data transfer” (Android 14+).
   - Przy okazji: w `Dialogs.ChooseAsync` napis przycisku w `TextBlock` - „_” w nazwie (np. „Dysk_SMB”) Avalonia
     brała za znacznik skrótu i go ukrywała.
10. [x] Po scaleniu `feat/v1.5` (2026-12-18) - test całości w emulatorze i poprawki:
   - Sprawdzone: SMB (zmiana nazwy, pobranie), SFTP (wysyłka z zachowaniem daty), FTPS (nowy certyfikat serwera
     → pytanie o zaufanie, folder, usuwanie), synchronizacja ręczna i w tle (zabity proces), udostępnianie
     (lista/pobranie/wysyłka z komputera, złe hasło i brak TLS odrzucone, `..` nie wychodzi z folderu,
     „Zatrzymaj” w powiadomieniu), import `.e3kbak`.
   - **WebDAV z 1.5 działa na telefonie bez zmian w Core** (`RemoteWebDav.cs` nie potrzebuje Kestrela): import kopii
     z serwerem WebDAV, przeglądanie, folder, zmiana nazwy (serwer testowy: wsgidav w WSL, port 8088).
     Okno serwera na telefonie dostało WebDAV (HTTPS) i WebDAV po HTTP - jak na desktopie: porty 443/80,
     podpowiedź ścieżki (Nextcloud…), ostrzeżenie dla HTTP, wklejony adres https://… → folder startowy.
     Bez tego edycja serwera WebDAV z kopii zapisywała go jako SFTP (protokół spoza listy = indeks -1 → pierwszy).
   - Nagłówek panelu serwera: nazwa hosta jak na liście (było user@adres, gdy połączenie nie miało własnej nazwy -
     np. FTPS z kopii z desktopu). `PhoneServers.NameOf`.
   - Okno szczegółów udostępnienia odświeża się, gdy stan zmieni się poza nim („Zatrzymaj” w powiadomieniu,
     połączenie z komputera); przycisk działa według bieżącego stanu (`Dialogs.ShowAsync(..., out close)`).
   - Podpisy pól w oknie serwera zawijają się (długi podpis użytkownika był ucięty).
11. [x] **Kopia telefonu na serwer** (gałąź `feat/android-backup`, 2026-12-18) - bez roota. `Services/Backup/`:
   - Ustawienia w panelu „Ten telefon” → „Kopia telefonu” (`Ui/BackupDialogs.cs`): serwer i folder (domyślnie
     „Kopia telefonu <nazwa urządzenia>”), części, foldery plików (DCIM / Pictures / Documents / Download),
     co ile (codziennie domyślnie), ile kopii trzymać (10), hasło do pliku ustawień (Keystore). Uprawnienia
     (kontakty, kalendarz, SMS, rejestr połączeń, powiadomienia) prosi po zapisaniu (`Services/Permissions.cs`).
   - Układ na serwerze: `dane/yyyy-MM-dd_HHmm/` (kontakty `.vcf`, kalendarze `.ics`, SMS i połączenia w XML
     formatu SMS Backup & Restore, `aplikacje.json`, `explorer3000.e3kbak`, na końcu `kopia.json` = kopia kompletna;
     starsze ponad limit usuwane), `aplikacje/<pakiet>/<versionCode>/*.apk` (przyrostowo, tylko aplikacje
     użytkownika; stare wersje kasowane), `pliki/<Folder>/` (synchronizacja jak w kroku 9, kierunek telefon → serwer).
   - W tle: JobScheduler, klucz `0x10000001` (synchronizacje ≤ `0x0FFFFFFF`), Wi-Fi bez limitu + bateria nie niska;
     `SyncJobService` z extras `backup=1`. Limit ~10 min jak w kroku 9 - pliki dokończy następne uruchomienie.
   - Przywracanie („Przywróć…”: wybór kopii i części): kontakty - plik `.vcf` otwierany w aplikacji Kontakty;
     kalendarz - do wybranego albo nowego lokalnego kalendarza, bez duplikatów; połączenia - wprost (bez duplikatów);
     **SMS - tylko zapis XML w `Download/Explorer3000/`** (wpisać SMS może jedynie domyślna aplikacja SMS -
     import np. w SMS Backup & Restore); aplikacje - instalacja APK z kopii (`PackageInstaller`, zgoda na instalację
     z tego źródła, Play Protect pyta o skanowanie) albo link do sklepu; ustawienia - import serwerów i haseł
     (`Ui.HostImport` z własnym pytaniem) i osobno udostępnienia/synchronizacje (restart programu).
   - **Bez roota nie ma danych aplikacji** (`/data/data`), ustawień systemu, Wi-Fi itp. - tylko to, co dają
     publiczne API. Eksport kalendarzy pomija kalendarze tylko do odczytu (święta, subskrypcje).
   - Sprawdzone w emulatorze (SFTP w WSL): wszystkie części w obie strony, zadanie w tle (`cmd jobscheduler run -f
     io.github.explorer3000 268435457`), przyrostowe APK.
   - Przy okazji: w menu serwera (przytrzymanie) **„Zapomnij klucz serwera…”** - po zmianie klucza SFTP / certyfikatu
     FTPS telefon nie miał jak go zaakceptować na nowo (komunikat Core odsyła do panelu desktopu).
   - Pułapka .NET Android: `Stream.CopyTo(dest)` bez rozmiaru bufora czyta `Position` - na strumieniu z potoku
     (vCard z `ContactsContract`) „Illegal seek”. Zawsze `CopyTo(dest, 81920)`.
12. [ ] **Backlog: tryb root** - przy wykrytym `su` (Magisk / KernelSU) kopia i przywracanie danych aplikacji
   (`/data/data/<pakiet>`, `/data/user_de`, uprawnienia i SELinux `restorecon`, właściciel UID po instalacji) jak
   Neo Backup; wykrywanie automatyczne, bez roota obecne zachowanie. Testy: obraz emulatora bez Google Play
   (`adb root`).
13. [ ] Dalej: **klucz podpisu** (właściciel, raz - niżej), pierwsze wydanie `android-v0.1.0`; strona HTTPS
   z telefonu; test na prawdziwym telefonie (udostępnianie: Wi-Fi z izolacją klientów, adres w powiadomieniu;
   synchronizacja w tle przy oszczędzaniu baterii producenta - Xiaomi, Samsung itp. potrafią wstrzymywać zadania).

## Klucz podpisu wydań (do zrobienia przez właściciela)

Raz, klucz trzymać bezpiecznie poza repo (jego utrata = brak aktualizacji dla zainstalowanych kopii):

```powershell
& "$env:LOCALAPPDATA\Android\jdk-17\bin\keytool.exe" -genkeypair -v -keystore explorer3000-release.keystore `
  -alias explorer3000 -keyalg RSA -keysize 4096 -validity 10000
[Convert]::ToBase64String([IO.File]::ReadAllBytes("explorer3000-release.keystore")) | Set-Clipboard
```

Sekrety repo (Settings → Secrets and variables → Actions): `ANDROID_KEYSTORE_BASE64` (schowek z powyższego),
`ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS` (`explorer3000`), `ANDROID_KEY_PASSWORD`. Bez nich
`android-release.yml` kończy się błędem i nic nie publikuje.

## Zmiany we wspólnym Core (małe i opisane)

- `Explorer3000.Core.csproj`: drugi cel `net10.0-android` **tylko** ze zmienną `Explorer3000Android=true`
  (bez niej projekt jest jak dotąd `net8.0` - desktop i CI na SDK 8 bez zmian). W celu Android bez
  `FrameworkReference Microsoft.AspNetCore.App` (Kestrel nie działa na Androidzie) i bez `HttpsShareServer.cs`;
  pliki `*.Android.cs` kompilują się tylko na Androidzie. Nowy słownik `Localization/en/android/*.json`.
- `Services/Sharing/HttpsShareServer.Android.cs`: zaślepka z tym samym publicznym kształtem (StartAsync rzuca
  „Strona HTTPS nie jest jeszcze dostępna na Androidzie.”). **Przy zmianach w `HttpsShareServer` na `feat/v1.5`
  (strona na TV, jednorazowe linki) nowe składowe używane poza klasą trzeba dodać też do zaślepki** - build Androida
  to pokaże. Strona HTTPS z telefonu wymaga innego serwera niż Kestrel (np. EmbedIO / własny na `SslStream`) - osobny krok.
  Po scaleniu `feat/v1.5` (2026-12-18): w celu Android wyłączone też `HttpsShareServer.Dav.cs` (WebDAV) i `ShareLinks.cs`
  (jednorazowe linki - też Kestrel); zaślepka `HttpsShareServer.Android.cs` dostała `DavPrefix`, `CertificateAsset`,
  `NewTvCode`, a nowa `ShareLinks.Android.cs` ma publiczny kształt `ShareLinks` bez działania (brak linków, `CanLink` = false).
- `Localization/L.cs`: Android ładuje najpierw `en/android` (nie `en/linux`).
- `tools/I18n`: trzeci system `android` (pliki z `Explorer3000.Android` sprawdzane w jego słowniku).
- SMB (krok 7): `RemoteProtocol.Smb` dopisane **na końcu** enuma, po `WebDav` i `WebDavHttp` z `feat/v1.5` (wartość 5;
  zapisane wartości się nie przesuwają, a SMB nie było jeszcze w żadnym wydaniu; desktop
  nigdy nie tworzy takiego połączenia, w `Remote.For` poza Androidem rzuca NotSupported). `RemotePath`: schemat `smb`
  i port 445, ale `IsRemote("smb://…")` tylko na Androidzie (`OperatingSystem.IsAndroid()`), bo Linux używa
  `smb://serwer/udział` jako adresu gvfs. `RemoteConnection`: nazwa „SMB”, port 445, opis. Pakiet SMBLibrary
  i `Services/RemoteSmb.Android.cs` tylko w celu Android.
- Udostępnianie z telefonu (krok 8): `LanAddresses.Get` na Androidzie nie pyta o bramy (API nieobsługiwane,
  `HasGateway` z `[UnsupportedOSPlatform("android")]`), kartę fizyczną poznaje po nazwie (`wlan*`, `eth*`);
  do kart pomijanych doszły `rmnet`, `ccmni`, `dummy` (dane komórkowe - operator daje adresy 10.x).

## Dla pracy nad 1.5 (desktop) po scaleniu Androida

Desktop (Windows / Linux) buduje się i działa jak przed scaleniem - cel Android tylko ze zmienną `Explorer3000Android=true`,
kod Androida w plikach `*.Android.cs` i projekcie `Explorer3000.Android`. Uważać na:

1. **`RemoteProtocol.Smb` = 5** (na końcu enuma, tylko Android). Nowy protokół desktopu dopisać **po `Smb`** - nie
   przed, wartości zapisują się w `hosts.json`. Na desktopie `Remote.For(Smb)` rzuca NotSupported (takie połączenie
   nigdy nie powstaje).
2. **Nowe publiczne składowe `HttpsShareServer` / `ShareLinks`** używane poza klasą trzeba dodać też do zaślepek
   `HttpsShareServer.Android.cs` / `ShareLinks.Android.cs` (szczegóły wyżej). Zapomniane - błąd tylko w zadaniu
   `android` w CI, desktop buduje się normalnie.
3. **CI: build Androida w osobnym `android-build.yml`** (ok. 5-6 min) z filtrem `paths:` - rusza tylko przy zmianach
   w `src/Explorer3000.Android`, `src/Explorer3000.Core`, `build-android.ps1` i samym pliku workflow (decyzja
   właściciela 2026-12-18). Zmiana tylko w Windows/Linux - bez niego; zmiana w Core - z nim (Core jest wspólny).
   Gdyby Android zaczął korzystać z nowego katalogu (np. wspólne `Directory.Build.props`), dopisać go do `paths:`.
4. `RemotePath`: `smb://` jest adresem serwera tylko na Androidzie (na Linuksie zostaje adresem gvfs) - nie zmieniać
   bez sprawdzenia obu.

## Do wiadomości

- Build Core dla Androida (CA1416): `SystemServices.cs` (`IPGlobalProperties.GetActiveTcpListeners`, sprawdzanie
  usług SMB desktopu) - na telefonie niewołane; zajęty port FTPS sprawdza `FtpsShareServer.EnsurePortFree`
  (próbne gniazdo), które działa też na Androidzie.

- `NU1903`: Newtonsoft.Json 9.0.1 (luka) wchodzi zależnością przechodnią - widać ją w buildzie Androida (SDK 10 sprawdza
  pakiety przechodnie). Do sprawdzenia, czy dotyczy też desktopu, i podbicia wersji.

## Zasady pracy

Jak w `HANDOFF.md` („Zasady pracy”); dodatkowo: `feat/android` regularnie scala `main` / `feat/v1.5`.
