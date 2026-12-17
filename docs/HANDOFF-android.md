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
3. [ ] Dalej (propozycja kolejności): jeden panel z plikami telefonu (uprawnienia do pamięci: `MANAGE_EXTERNAL_STORAGE`
   vs. Storage Access Framework - do decyzji), potem hosty SFTP / FTP(S) z Core, magazyn haseł na Android Keystore,
   CI (job Android + tag `android-v*`, klucz podpisu w sekretach), rozmiar APK (przycinanie).

## Zmiany we wspólnym Core (małe i opisane)

- `Explorer3000.Core.csproj`: drugi cel `net10.0-android` **tylko** ze zmienną `Explorer3000Android=true`
  (bez niej projekt jest jak dotąd `net8.0` - desktop i CI na SDK 8 bez zmian). W celu Android bez
  `FrameworkReference Microsoft.AspNetCore.App` (Kestrel nie działa na Androidzie) i bez `HttpsShareServer.cs`;
  pliki `*.Android.cs` kompilują się tylko na Androidzie. Nowy słownik `Localization/en/android/*.json`.
- `Services/Sharing/HttpsShareServer.Android.cs`: zaślepka z tym samym publicznym kształtem (StartAsync rzuca
  „Strona HTTPS nie jest jeszcze dostępna na Androidzie.”). **Przy zmianach w `HttpsShareServer` na `feat/v1.5`
  (strona na TV, jednorazowe linki) nowe składowe używane poza klasą trzeba dodać też do zaślepki** - build Androida
  to pokaże. Strona HTTPS z telefonu wymaga innego serwera niż Kestrel (np. EmbedIO / własny na `SslStream`) - osobny krok.
- `Localization/L.cs`: Android ładuje najpierw `en/android` (nie `en/linux`).
- `tools/I18n`: trzeci system `android` (pliki z `Explorer3000.Android` sprawdzane w jego słowniku).

## Do wiadomości

- `NU1903`: Newtonsoft.Json 9.0.1 (luka) wchodzi zależnością przechodnią - widać ją w buildzie Androida (SDK 10 sprawdza
  pakiety przechodnie). Do sprawdzenia, czy dotyczy też desktopu, i podbicia wersji.

## Zasady pracy

Jak w `HANDOFF.md` („Zasady pracy”); dodatkowo: `feat/android` regularnie scala `main` / `feat/v1.5`.
