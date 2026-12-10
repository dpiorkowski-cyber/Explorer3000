# HANDOFF: dalsze prace (stan na 2026-12-10)

## Stan

- `main` jest po v0.5.0, a następne wydanie to **v0.6.0**. Wersja w `.csproj` i `build-linux.sh` już podbita. Przy wydaniu i tak liczy się tag, z którego `release.yml` bierze numer.
- Struktura:
  - `src/Explorer3000.Core`: wspólne modele, konfiguracja, SingleInstance, Transfer, `Updates` (logika aktualizacji) i `FavoritesStore` (panel ulubionych).
  - `src/Explorer3000.Windows`: aplikacja WPF.
  - `src/Explorer3000.Linux`: aplikacja Avalonia.
  - `packaging/`: pliki dla `.deb`, `tar.gz` i AUR.
- Projekt nie ma testów automatycznych. Sprawdzamy build obu aplikacji i robimy testy ręczne.

## Zrobione od v0.5.0

1. **Aktualizacje na Linuksie** (PR #4). Wspólna logika jest w `Core/Services/Updates.cs`: `releases/latest`, porównanie wersji, pobranie z SHA-256, sprawdzanie raz na dobę, „Pomiń tę wersję”. Instalacja z `.deb` idzie przez `pkexec apt install`. Dla `tar.gz` i AUR jest tylko powiadomienie.
2. **Praca w tle i Super+E na Linuksie** (PR #5): autostart przez `~/.config/autostart`, `TrayIcon`, ukrywanie okna przy zamknięciu, skrót przez `gsettings` (Cinnamon i GNOME).
3. **Kosmetyka** (PR #6): ukryta ramka bieżącej komórki DataGrid na Linuksie, czyli kreska przy kolumnie „Nazwa”.
4. **Panel ulubionych** na Windows i Linux (PR #7): link do oryginału, „Zachowaj kopię” w katalogu danych programu (`Ulubione/`), kopia zapasowa, gdy oryginał zniknie.

## Testy przed wydaniem v0.6.0

### Wykonane (2026-12-10, Windows 11)
- Build Windows i Linux: 0 błędów, 0 ostrzeżeń.
- Logika Core, 38/38 przypadków w jednorazowym programie testowym spoza repo:
  - `Updates`: parsowanie tagów, wybór instalatora z zasobów, pomijanie szkiców i wydań testowych, reguła „raz na dobę” (także cofnięty zegar), „Pomiń tę wersję”.
  - Na prawdziwym GitHub Releases: odczyt v0.5.0, pobranie `Explorer3000-Setup-0.5.0.exe` ze zgodną sumą SHA-256, odrzucenie złej sumy i usunięcie pliku `.part`.
  - `FavoritesStore`: dodawanie (bez duplikatów, folderów i nieistniejących plików), kopia przy „Zachowaj kopię”, odświeżanie zmienionej kopii, przełączenie na kopię po usunięciu oryginału, usuwanie razem z kopią, zmiana kolejności, zapis i odczyt JSON.

### Windows, interfejs (build Debug 0.6.0, sterowany przez UI Automation, 2026-12-10)
Najpierw zamknąć zainstalowaną wersję, w tym ikonę w zasobniku. Inaczej SingleInstance przekaże uruchomienie do niej.
- [x] Gwiazdka na górnym pasku pokazuje i ukrywa panel. Pusty panel ma podpowiedź.
- [x] `FavoritesVisible` zapisuje się od razu, a panel jest widoczny po restarcie.
- [x] Wszystkie stany wpisów: zwykły link, własna nazwa ze znacznikiem ▶ dla skryptu, oznaczenie „kopia” (oryginał zniknął, kopia jest), wyszarzone „brak”.
- [x] ⚙ → Aktualizacje: wersja („0.6.0 (przenośna)”), „Sprawdź teraz…” daje komunikat „Masz najnowszą wersję (0.6.0)”, jest przełącznik przy starcie i strona wydań.
- [x] Praca w tle: zamknięcie okna je chowa. Drugie uruchomienie z `--w-tle` kończy się po cichu (kod 0). Zwykłe drugie uruchomienie pokazuje okno.
- [ ] Do sprawdzenia ręcznie (mysz i klawiatura): przypięcie z menu kontekstowego, Ctrl+D i przeciąganiem; otwarcie i uruchomienie jednym kliknięciem; zmiana kolejności i szerokości; „Zachowaj kopię” z menu; odpięcie; Win+E; przeciąganie plików między panelami.
- [ ] Po wydaniu 0.6.0: aktualizacja instalatorem z 0.5.0.
- Uwaga (kosmetyka, nie blokuje wydania): przy otwartym panelu ulubionych w układzie 3x3 panele mają poniżej ok. 320 px. `DockPanel` z paskiem panelu (`FilePane.xaml`) daje wtedy 0 px polu ścieżki i lupie, a ikona tarczy jest ucięta.

### Do zrobienia ręcznie: Linux Mint
- [ ] Aktualizacja z `.deb` przez `pkexec apt install` i restart (w pełni da się sprawdzić dopiero na 0.5.0 → 0.6.0).
- [ ] Instalacja z `tar.gz`: tylko powiadomienie z linkiem.
- [ ] Autostart z `--w-tle`, ikona w zasobniku, zamknięcie okna chowa je, „Zakończ” kończy program.
- [ ] Super+E w Cinnamonie, usunięcie skrótu po wyłączeniu funkcji.
- [ ] Drugie uruchomienie z `--w-tle` kończy się bez komunikatu.
- [ ] Brak kreski przy kolumnie „Nazwa”.
- [ ] Panel ulubionych: te same przypadki co na Windows, a do tego prawa wykonywania kopii skryptu.

## Następne kroki
1. Testy ręczne z powyższej listy.
2. Wydanie v0.6.0: scalenie i tag `v0.6.0` robi właściciel repo.
3. Brak zaplanowanych dalszych zadań. Właściciel ustala kolejne.

## Zasady pracy
- Każda funkcja na osobnej gałęzi z PR do `main`. Scalanie i tagowanie wydań (`vX.Y.Z` uruchamia `release.yml`) robi właściciel repo.
- Przed scaleniem sprawdzić, że PR ma bazę `main` (`gh pr view --json baseRefName`). PR utworzony na bazie innego PR scali się do jego gałęzi, a nie do `main`.
- Commit i push dopiero po sprawdzeniu, że poprawka działa.
- Przed testami zrobić kopię konfiguracji użytkownika (`%APPDATA%\Explorer3000\config.json` albo `~/.config/Explorer3000/config.json`), a po testach ją przywrócić. Nie wysyłać globalnych klawiszy i nie zabierać fokusu, gdy użytkownik pracuje.
- Diagnostyka na Linuksie: `explorer3000 --diag`.
