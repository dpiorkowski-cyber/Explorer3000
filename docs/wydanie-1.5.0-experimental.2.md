# Explorer3000 1.5.0-experimental.2 – notatki (do wklejenia w opis wydania)

Wersja testowa serii 2 (kopie zapasowe, CachyOS). Szczegóły i zastrzeżenia: `HANDOFF.md`, decyzje D32–D36 w `docs/PLAN-1.5.md`.

## Nowe

- **Polecenia przed i po** przebiegu synchronizacji (Linux, Windows): program z argumentami bez powłoki, limit czasu, wynik w `E3K_RESULT`. Hasła przekazuj przez plik albo zmienną środowiska – argumenty trafiają do raportu.
- **Raport zadań** (Panel synchronizacji → Raport zadań): wszystkie zadania, ustawienia, ostatnia udana kopia, wynik; zapis do `Sync/zadania.md`.
- **Remote rclone jako folder pary** (`rclone:nazwa:ścieżka`, ☁ w oknie zadania), limity zapytań, **dane wrażliwe** tylko przez remote `crypt`.
- **Rodzaj zadania**: obok synchronizacji folderów – **restic** (Windows, Linux; hasło w magazynie haseł systemu, przywracanie z menu zadania), **migawki btrfs (snapper)** i **maszyna libvirt** (Linux). Retencja 7 / 4 / 6.
- **Źródło z migawki btrfs** dla zadań folderowych (lustro, aktualizacja).
- **Pomocnik roota** dla migawek btrfs (`/opt/explorer3000/root-helper/`, instalacja świadoma skryptem, akcja polkit; pakiety same niczego nie instalują).

## Wymaga

- restic / virsh – z repozytorium dystrybucji (Windows: `restic.exe` w PATH).
- Migawki btrfs: `sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user <login> --source / --target <folder na dysku kopii>`.

---

# Explorer3000 1.5.0-experimental.2 – notes

Test build of series 2 (backups, CachyOS).

## New

- **Commands before and after** a sync run (Linux, Windows): a program with arguments, no shell, a time limit, the result in `E3K_RESULT`. Pass passwords through a file or an environment variable – arguments go into the report.
- **Jobs report** (Sync dashboard → Jobs report): every job, its settings, last successful backup and result; saved to `Sync/zadania.md`.
- **rclone remote as a pair folder** (`rclone:name:path`, ☁ in the job window), request limits, **sensitive data** only through a `crypt` remote.
- **Job kind**: besides folder sync – **restic** (Windows, Linux; password in the system password store, restore from the job menu), **btrfs snapshots (snapper)** and **libvirt virtual machine** (Linux). Retention 7 / 4 / 6.
- **Source from a btrfs snapshot** for folder jobs (mirror, update).
- **Root helper** for btrfs snapshots (`/opt/explorer3000/root-helper/`, installed deliberately with a script, polkit action; the packages install nothing by themselves).

## Requires

- restic / virsh from the distribution repository (Windows: `restic.exe` in PATH).
- btrfs snapshots: `sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user <login> --source / --target <folder on the backup drive>`.
