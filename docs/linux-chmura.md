# Chmura na Linuksie

Google, Proton i Apple nie wydają programów do swoich dysków na Linuksa. Da się je jednak podłączyć tak, żeby wyglądały jak zwykły folder. Explorer3000 sam wykrywa takie dyski i pokazuje je na pasku po lewej, w sekcji **Chmura**.

Są dwie drogi:

- **Konta online**: najprostsza, tylko dla Google Drive (w nowszym GNOME także OneDrive). Klikasz, logujesz się w przeglądarce, gotowe.
- **rclone**: darmowy program, który podłącza prawie każdą chmurę: Google Drive, Proton Drive, iCloud Drive, OneDrive, Dropbox i wiele innych. Trzeba raz wpisać kilka poleceń w terminalu.

Polecenia z tego poradnika wpisujesz w **terminalu** (w Mincie: menu → Terminal, albo Ctrl+Alt+T). Tekst z ramek kopiujesz i wklejasz do terminala skrótem **Ctrl+Shift+V**, potem Enter. Gdy terminal zapyta o hasło, wpisz hasło do swojego konta na komputerze. Podczas wpisywania nie widać żadnych znaków, tak ma być.

## Droga 1: Google Drive przez Konta online

**Ubuntu i inne systemy z GNOME:** Ustawienia → Konta online → Google. Zaloguj się i zostaw włączone **Pliki**.

**Linux Mint:** zainstaluj aplikację „Konta online”:

```bash
sudo apt install gnome-online-accounts-gtk
```

Potem uruchom ją z menu (Konta online), dodaj konto Google i zostaw włączone **Pliki**.

Dysk podłącza się przy pierwszym otwarciu. Otwórz go raz w menedżerze plików systemu (pojawi się po lewej jako Twój adres Gmail). Od tej chwili Explorer3000 pokazuje go w sekcji Chmura jako „Google Drive (twój@gmail.com)”.

Ta droga jest wygodna, ale przy dużej liczbie plików bywa wolna. Do synchronizacji dużych folderów lepszy jest rclone.

## Droga 2: rclone (Google Drive, Proton Drive, iCloud Drive i inne)

### Krok 1. Instalacja

Na Arch / CachyOS / Manjaro rclone z repozytorium jest aktualny:

```bash
sudo pacman -S rclone fuse3
```

Na Debianie / Ubuntu / Mincie rclone w repozytorium systemu bywa stary, a Proton Drive i iCloud Drive działają dopiero w nowszych wersjach. Najlepiej zainstalować go ze strony rclone, jednym poleceniem:

```bash
sudo apt install curl fuse3
sudo -v ; curl https://rclone.org/install.sh | sudo bash
```

Sprawdź wersję. Do iCloud Drive potrzebna jest co najmniej 1.69:

```bash
rclone version
```

### Krok 2. Dodanie konta

Uruchom kreator:

```bash
rclone config
```

Kreator zadaje pytania po kolei. Odpowiadasz literą albo nazwą i Enterem:

- `n`: nowe połączenie („new remote”).
- **name**: krótka nazwa bez spacji, np. `gdrive`, `proton` albo `icloud`. Przyda się za chwilę.
- **Storage**: rodzaj chmury. Wpisz `drive` dla Google Drive, `protondrive` dla Proton Drive, `iclouddrive` dla iCloud Drive albo `onedrive` dla OneDrive.
- Na pozostałe pytania zwykle wystarczy Enter (wartość domyślna).
- **Google Drive i OneDrive**: kreator otworzy przeglądarkę. Zaloguj się i zgódź na dostęp.
- **Proton Drive**: wpisz e-mail i hasło Proton. Przy weryfikacji dwuetapowej kreator zapyta o kod.
- **iCloud Drive**: wpisz Apple ID i hasło, potem kod z iPhone'a. Według dokumentacji rclone na koncie Apple musi być wyłączona „Zaawansowana ochrona danych” i włączony „Dostęp do danych iCloud w przeglądarce”.
- Na końcu `y` (zapisz), potem `q` (wyjdź).

### Krok 3. Podłączenie jako folder

**Najprościej z Explorer3000:** każde połączenie z `rclone config` pojawia się samo w sekcji **Chmura** paska bocznego (wyszarzone, gdy nie jest podłączone). Kliknięcie podłącza je w `~/Chmura/<nazwa>` i otwiera; prawy klik na podłączonym → **Odłącz**. Foldery synchronizowane przez `rclone bisync` widać pod połączeniem jako „<folder> (bisync)”. Zaszyfrowana konfiguracja rclone: uruchom Explorer3000 z ustawionym `RCLONE_PASSWORD_COMMAND` (np. w `~/.config/environment.d/`), program o hasło nie pyta.

Ręcznie, w terminalu: utwórz pusty folder i podłącz do niego chmurę. Przykład dla Google Drive o nazwie `gdrive`:

```bash
mkdir -p ~/Chmura/GoogleDrive
rclone mount gdrive: ~/Chmura/GoogleDrive --vfs-cache-mode full --daemon
```

Dla Proton Drive analogicznie:

```bash
mkdir -p ~/Chmura/Proton
rclone mount proton: ~/Chmura/Proton --vfs-cache-mode full --daemon
```

Explorer3000 po chwili pokaże nowy dysk w sekcji **Chmura**. Opcja `--vfs-cache-mode full` sprawia, że pliki da się normalnie otwierać i zapisywać (z kopią podręczną na dysku). `--daemon` puszcza rclone w tle, więc terminal można zamknąć.

Odłączanie:

```bash
fusermount3 -u ~/Chmura/GoogleDrive
```

### Krok 4. Podłączanie przy starcie komputera

Po ponownym uruchomieniu komputera dysk trzeba podłączyć jeszcze raz. Żeby działo się to samo:

- **Linux Mint:** menu → Programy startowe → „+” → Własne polecenie.
- **Ubuntu (GNOME):** aplikacja „Startowe programy” → „Dodaj”. Jeśli jej nie ma: `sudo apt install gnome-startup-applications`.

Jako polecenie wpisz to samo co w kroku 3, ale z pełną ścieżką zamiast `~` (zamień `jan` na swoją nazwę użytkownika):

```bash
rclone mount gdrive: /home/jan/Chmura/GoogleDrive --vfs-cache-mode full --daemon
```

## Synchronizacja z chmurą

Dysk w chmurze działa w Explorer3000 jak zwykły folder: można go przypiąć i użyć w zadaniu synchronizacji (prawy klik na folderze → Dodaj do synchronizacji). Pierwsza synchronizacja dużego folderu trwa długo, bo każdy plik idzie przez internet.

## Gdy coś nie działa

- **Dysku nie ma w sekcji Chmura:** sprawdź, czy jest podłączony. Polecenie `mount | grep rclone` powinno coś wypisać.
- **„Transport endpoint is not connected”:** rclone przestał działać. Odłącz folder (`fusermount3 -u …`) i podłącz ponownie.
- **Brak polecenia `fusermount3`:** zainstaluj `sudo apt install fuse3`.
- **Logowanie wygasło:** `rclone config reconnect gdrive:` (z nazwą swojego połączenia).
- Pełna dokumentacja rclone (po angielsku): `https://rclone.org/docs/`
