# Publikacja w repozytoriach pakietów (AUR i Fedora COPR)

Po wypchnięciu taga wydania pełnego (`v1.2.3`) workflow **Release** buduje pakiety, a na końcu wywołuje
**Publish to package repositories** (`.github/workflows/publish-repos.yml`):

- **AUR** - paczka `explorer3000-bin`: PKGBUILD z Releases (wersja i SHA-256 tego wydania), na Archu
  `makepkg --verifysource` i `makepkg --printsrcinfo`, potem push do `aur.archlinux.org`.
- **Fedora COPR** - projekt `explorer3000`: `.src.rpm` zbudowany z archiwum tar.gz wydania
  (`packaging/rpm/build-rpm.sh`), COPR go tylko przepakowuje (bez sieci i .NET).

Stan na 2026-12-23: oba cele są przygotowane, ale jeszcze niewłączone (brak sekretów), więc pakiety są tylko w Releases.
Po włączeniu AUR i COPR same przechodzą na najnowsze wydanie. Wersje testowe (`-experimental.N`) są pomijane.
Pakiet `.rpm` (dla każdego wydania, także testowego) trafia też do Releases obok `.deb`.

Bez sekretu dany cel jest pomijany z ostrzeżeniem, wydanie się nie wywraca.

Ponowna publikacja (np. po pierwszej konfiguracji): Actions → **Publish to package repositories** →
Run workflow. Puste pole taga = najnowsze wydanie pełne.

## Jednorazowa konfiguracja

### AUR

1. Załóż konto na <https://aur.archlinux.org/register>.
2. Wygeneruj osobny klucz tylko dla AUR (bez hasła, bo używa go GitHub Actions):
   `ssh-keygen -t ed25519 -C "aur explorer3000" -f ~/.ssh/aur_explorer3000 -N ""`
3. W profilu AUR (My Account → SSH Public Key) wklej zawartość `~/.ssh/aur_explorer3000.pub`.
4. W repozytorium GitHub: Settings → Secrets and variables → Actions → New repository secret
   `AUR_SSH_PRIVATE_KEY` = cała zawartość `~/.ssh/aur_explorer3000` (z liniami BEGIN / END).

Pierwsza publikacja tworzy paczkę `explorer3000-bin` w AUR (nazwa jest wolna, dopóki ktoś jej nie zajmie).
Potem dopisz do README (EN i PL) instalację `yay -S explorer3000-bin`.

Uwaga (2026-12-23): rejestracja nowych kont w AUR jest czasowo wstrzymana (fala automatycznie zakładanych
kont). Informacja o otwarciu: lista aur-general i aktualności na archlinux.org. Do tego czasu sekretu nie ma,
więc AUR jest pomijany, a PKGBUILD dalej trafia do Releases.

### Fedora COPR

1. Załóż konto Fedora (FAS) na <https://accounts.fedoraproject.org> i zaloguj się na
   <https://copr.fedorainfracloud.org>.
2. New Project: nazwa `explorer3000`, chrooty `fedora-*-x86_64` (aktualne wydania Fedory i rawhide).
   Opcja „Enable internet access during builds” nie jest potrzebna.
3. Token: <https://copr.fedorainfracloud.org/api/> → skopiuj cały blok konfiguracji (`[copr-cli]`, `login`,
   `username`, `token`, `copr_url`).
4. Sekret `COPR_CONFIG` = ten blok. Token wygasa (zwykle po 180 dniach) - wtedy wygeneruj nowy i podmień sekret.
5. Inna nazwa projektu niż `explorer3000`: zmienna repozytorium (Settings → Secrets and variables → Actions →
   Variables) `COPR_PROJECT`.

Po pierwszym udanym buildzie dopisz do README (EN i PL, sekcja instalacji na Linuksie) instalację z COPR:

```bash
sudo dnf copr enable <login FAS>/explorer3000
sudo dnf install explorer3000
```

## Pliki

- `packaging/aur/PKGBUILD.in`, `SRCINFO.in` - szablony, wypełnia `packaging/linux/build-linux.sh`.
- `packaging/rpm/explorer3000.spec.in` - spec RPM (binarny, z archiwum wydania, jak `-bin` w AUR).
- `packaging/rpm/build-rpm.sh <wersja> <archiwum> <folder> [rpm|srpm|all]` - `.rpm` / `.src.rpm`
  (wymaga `rpmbuild`; na Ubuntu / Mincie `sudo apt install rpm`).

Program rozpoznaje instalację z RPM (`rpm -qf`): w ⚙ → Aktualizacje pokazuje „pakiet RPM”, instaluje pobrany
`.rpm` przez `pkexec dnf install -y` (dnf 4 i 5 tym samym poleceniem także obniżają wersję) albo
`pkexec zypper --non-interactive install --allow-unsigned-rpm [--oldpackage]`, a harmonogram synchronizacji
uruchamia `/usr/bin/explorer3000`. Zależności w specu są przez sonamy (`libICE.so.6()(64bit)`) i ścieżkę
`/usr/bin/secret-tool`, bo Fedora i openSUSE inaczej nazywają te pakiety. Sprawdzenie w kontenerach (Fedora,
AlmaLinux 9, openSUSE Tumbleweed; podman):
`EXPLORER3000_CONTAINER_TESTS=1 dotnet test tests/Explorer3000.Core.Tests --filter UpdatesRootInstall`.

Archiwum tar.gz w folderze roota (np. `/opt/explorer3000` rozpakowane przez sudo) program podmienia skryptem
`UpdateCommands.SystemTarballScript` uruchamianym przez `pkexec /bin/sh -c`.

Instalacja z pakietu pacmana (`pacman -Qo` → `explorer3000-bin`) aktualizuje się z programu: pobiera archiwum
tar.gz wydania (SHA-256), buduje pakiet z wbudowanego `packaging/aur/PKGBUILD.in` (źródło = pobrane archiwum,
`pkgver` bez „-”, np. `1.5.0experimental.3`, co vercmp porządkuje przed `1.5.0`) przez `makepkg --nodeps`
i instaluje `pkexec pacman -U`. Dzięki temu działa też kanał testowy, którego AUR nie dostaje. Zmiana szablonu
PKGBUILD zmienia więc też pakiet budowany przy aktualizacji (`options` zawiera `!debug`, żeby makepkg.conf z
`debug` nie dokładał pakietu `-debug`).

Po aktualizacji przy otwartym programie pakiety (postinst w deb, `%posttrans` w rpm, hook pacmana z PKGBUILD) wołają
`/opt/explorer3000/after-update.sh`: gdy działa proces ze starego pliku, wypisuje prośbę o ponowne uruchomienie. Nic nie
zamyka, bo mogłoby przerwać kopiowanie. Program sam też to zauważa (`LinuxUpdates.ReplacedWhileRunning`) i zamiast błędu
o brakującej bibliotece pokazuje przycisk „Uruchom ponownie”.
