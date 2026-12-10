# HANDOFF: dalsze prace (stan na 2026-12-10)

Prace przenoszą się na maszynę z Linuksem (Linux Mint, Cinnamon).

## Stan

- `main` = v0.5.0. Wydanie zawiera instalator i ZIP dla Windows oraz `.deb`, `tar.gz` i paczkę AUR dla Linuksa. Każdy plik ma sumę SHA-256 w polu `digest` zasobu.
- Struktura:
  - `src/Explorer3000.Core`: wspólne modele, konfiguracja, SingleInstance i Transfer.
  - `src/Explorer3000.Windows`: aplikacja WPF.
  - `src/Explorer3000.Linux`: aplikacja Avalonia.
  - `packaging/`: pliki dla `.deb`, `tar.gz` i AUR.
- Etapy Windows są zakończone: aktualizacje z GitHub Releases, domyślny eksplorator, przechwytywanie Win+E, praca w tle z ikoną w zasobniku i poprawki wydajności.
- Ręczne testy v0.5.0 na Mincie przeszły: przeciąganie, Kosz z „Cofnij”, Pochodzenie z xattr, domyślny menedżer plików przez `xdg-mime`, Ctrl+F z `plocate`.

## Do zrobienia (w tej kolejności)

### 1. Aktualizacje na Linuksie
- Wzór: `src/Explorer3000.Windows/Services/UpdateService.cs` i `MainWindow.Updates.cs`.
- Logikę niezależną od platformy przenieść do Core:
  - pobieranie `releases/latest`,
  - porównanie wersji,
  - pobranie pliku z kontrolą SHA-256,
  - sprawdzanie raz na dobę,
  - „Pomiń tę wersję”.
- Pola w konfiguracji już są: `CheckUpdatesOnStartup`, `LastUpdateCheck` i `SkippedUpdateVersion`.
- Linux:
  - instalacja z `.deb` (plik `/usr/...` należy do pakietu, co sprawdza `dpkg -S`): pobrać `explorer3000_X_amd64.deb`, potem `pkexec apt install -y ./plik.deb` i restart aplikacji,
  - instalacja z `tar.gz` lub AUR: tylko powiadomienie z linkiem do strony wydania.
- Menu ⚙ → Aktualizacje ma się zgadzać z wersją Windows: wersja, „Sprawdź teraz…”, przełącznik sprawdzania przy starcie, „Strona wydań”.

### 2. Praca w tle i Super+E
- Autostart: plik `~/.config/autostart/explorer3000.desktop` z `Exec=explorer3000 --w-tle`. Flaga ta sama co w Windows (`Autostart.Flag`), pole `RunInBackground` jest już w konfiguracji.
- Ikona w zasobniku: `TrayIcon` z Avalonii. W GNOME wymaga rozszerzenia AppIndicator, w Cinnamonie działa od razu.
- Zamknięcie okna chowa je, zamiast kończyć program (jak w `MainWindow.Background.cs`). „Zakończ” z menu zasobnika kończy naprawdę.
- Super+E (Cinnamon): własny skrót przez `gsettings`, schemat `org.cinnamon.desktop.keybindings`, `custom-list` i ścieżka `custom-keybinding:/org/cinnamon/desktop/keybindings/custom-keybindings/customN/`. Przy wyłączaniu funkcji skrót usunąć.
- Na GNOME: `org.gnome.settings-daemon.plugins.media-keys` i `custom-keybindings`.
- Drugie uruchomienie z `--w-tle`, gdy program już działa, ma się kończyć bez komunikatu (SingleInstance).

### 3. Kosmetyka
- Cienka pionowa kreska przy krawędzi kolumny „Nazwa” w pierwszym wierszu listy plików na Linuksie. Widać ją na zrzucie ekranu z CI. Kod listy jest w `src/Explorer3000.Linux/Ui/FilePane.cs`.

### 4. Backlog: panel ulubionych (Windows i Linux)
- Zwijany panel po prawej stronie okna z przypiętymi plikami i skryptami (np. CV.pdf albo skrypt startowy aplikacji z katalogu dev). Otwierane jednym kliknięciem.
- Domyślnie przypięcie jest **linkiem do oryginału**.
- **„Zachowaj kopię”** na życzenie: kopia trafia do katalogu danych programu, czyli `%APPDATA%\Explorer3000` na Windows i `~/.config/Explorer3000` na Linuksie.
- Gdy oryginał zniknie, panel pokazuje **kopię zapasową** z odpowiednim oznaczeniem.
- Model i zapis listy umieścić w Core, a interfejs zrobić osobno w WPF i w Avalonii.

## Zasady pracy
- Każda funkcja na osobnej gałęzi z PR do `main`. Scalanie i tagowanie wydań (`vX.Y.Z` uruchamia `release.yml`) robi właściciel repo.
- Przed scaleniem sprawdzić, że PR ma bazę `main` (`gh pr view --json baseRefName`). PR utworzony na bazie innego PR scali się do jego gałęzi, a nie do `main`.
- Commit i push dopiero po sprawdzeniu, że poprawka działa.
- Przed testami zrobić kopię konfiguracji użytkownika (`~/.config/Explorer3000/config.json`), a po testach ją przywrócić. Nie wysyłać globalnych klawiszy i nie zabierać fokusu, gdy użytkownik pracuje.
- Diagnostyka na Linuksie: `explorer3000 --diag`.
