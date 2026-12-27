# Explorer3000 3.0.0: co nowego

Duże wydanie o pracy z plikami: kopiowanie z kolejką, porządki na starym dysku, wcześniejsze wersje plików, paleta poleceń, podgląd i szukanie z filtrami. Większość nowości jest w Linuksie i w Windows, różnice są opisane przy punktach.

## Kopiowanie i przenoszenie

- **Jedno okno operacji** (Ctrl+J): postęp, prędkość, „Wstrzymaj” i „Wznów”. Duże kopiowania na ten sam wolny dysk czekają w kolejce, na różne dyski idą naraz.
- **Dokończenie po zamknięciu albo awarii:** po starcie program pyta o przerwane kopiowanie i pomija to, co już jest na miejscu. Ctrl+Z działa też po ponownym uruchomieniu.
- **Bezpieczne przenoszenie na inny dysk także w Windows oraz przy Ctrl+Z i Ctrl+Y.** Oryginał znika dopiero, gdy kopia jest zapisana na dysku. Gdy dysk zgłosi błąd zapisu, oryginały zostają, a program o tym mówi. Wersja 2.1 miała to tylko w Linuksie i nie przy cofaniu. Tak samo działa teraz przenoszenie z serwera: plik znika z niego dopiero po zapisaniu na dysku.
- **Pakowanie i wypakowywanie w tym samym oknie:** postęp, prędkość, pozostały czas i „Przerwij”. Filmy, zdjęcia i inne już ściśnięte pliki trafiają do archiwum bez ponownej kompresji, więc idzie to dużo szybciej. Przed spakowaniem widać rozmiar zaznaczonych plików i wolne miejsce, a po nim rozmiar archiwum.
- **Wypakowywanie prosto na wybrany dysk**, bez folderu tymczasowego w `/tmp`, który w Linuksie często leży w pamięci RAM. Program najpierw sprawdza, czy wystarczy miejsca, a po przerwaniu albo awarii sprząta po sobie.
- **Linux: „Zrób to jako administrator”** przy odmowie dostępu, dla tej jednej operacji.
- **Windows: listy sum**, które Linux ma od wersji 2.1. „Utwórz listę sum” zapisuje plik SHA256SUMS, a otwarcie takiej listy sprawdza, czy nic się nie zmieniło i niczego nie brakuje.

## Porządki i starsze wersje

- **„Porządki w tym folderze…”** dzielą zawartość na grupy: pliki, które masz już gdzie indziej, śmieci po systemie, zdjęcia i filmy, duże i stare. Przy każdej pozycji wybierasz, co z nią zrobić, a nic się nie dzieje przed „Wykonaj plan…”. Usuwane pliki idą do kwarantanny na tym samym dysku.
- Porządki mogą dostawać **podpowiedzi lokalnego modelu AI** (domyślnie wyłączone, model widzi nazwy i ścieżki, nigdy treść).
- **Linux: obraz dysku** (.img) otwiera się jak folder, tylko do odczytu. W „Miejscach” jest podpisany jako obraz, a „Odłącz obraz” go zamyka.
- **„Wcześniejsze wersje…”** pliku albo folderu z kopii restic i synchronizacji, a w Linuksie także z migawek btrfs.
- **Linux: kopie aplikacji z Podmana:** nowy rodzaj zadania z próbnym odtworzeniem po kopii i przywracaniem aplikacji. Obsługuje bazy PostgreSQL, MariaDB i SQLite. Gdy brakuje programu restic, okno samo go instaluje jednym przyciskiem. Hasła zapisane w samym Podmanie (podman secret) nie trafiają do kopii, a przywrócona baza ma domyślne ustawienia serwera.

## Wygoda

- **Paleta poleceń** (Ctrl+Shift+P): funkcje, foldery, hosty, ulubione i zadania po kilku literach.
- **Własne skróty**, zaznaczanie po wzorcu, odwracanie zaznaczenia i wklejanie obrazka ze schowka jako PNG (Ctrl+V).
- **Spacja** pokazuje duży podgląd pliku. Markdown widać jako dokument, a kod w kolorach.
- **Filtry** typ, rozmiar i data (np. `typ:pdf rozmiar:>100MB`), szukanie w treści dokumentów (docx, xlsx, pptx, LibreOffice, w Linuksie też PDF) i **zapisane wyszukiwania** w pasku bocznym.
- **Linux: dyski w „Miejscach”** odświeżają się od razu, także gdy otworzy je lub zamknie inny program. Zaszyfrowany dysk ma nazwę modelu zamiast technicznej, np. „KINGSTON DT100 (zaszyfrowany)”.
- **Linux: etykiety i komentarze** plików, te same co w Dolphinie.
- **Widok kolumnowy:** foldery obok siebie, strzałki w lewo i w prawo.
- **Git:** gałąź obok ścieżki i stan plików na liście (w Windows stan plików wymaga zainstalowanego Gita).
- **Okna nie zmieniają wielkości:** wybieranie opcji, komunikaty i postęp mieszczą się w oknie, które ma jeden rozmiar od otwarcia, a przyciski zostają na swoim miejscu.

## Telewizor i kilka komputerów

- **Widok na telewizor:** duże kafelki, pokaz zdjęć i filmy, obsługa samymi strzałkami na pilocie. Sprawdzony w przeglądarce na komputerze, na prawdziwym telewizorze jeszcze nie.
- **Wspólne ustawienia:** hosty, ulubione, motywy, skróty i wyszukiwania takie same na kilku komputerach, przez zaszyfrowany plik w folderze z chmury albo sieci. Gdy z drugiego komputera przyjdą zmiany, pokazuje się powiadomienie, a kliknięcie je przyjmuje. Gdy tę samą rzecz zmienisz na obu, program pyta, którą wersję zostawić. Hasła i klucze SSH nie są wysyłane, a host, którego klucza nie ma na drugim komputerze, też da się tam zmieniać.
- **Linux: natywny Wayland (próba)**, domyślnie wyłączony. Włączysz go w ustawieniach.

---

# Explorer3000 3.0.0: what's new

A big release about working with files: a copy queue, tidying up an old drive, earlier versions of files, a command palette, previews and search with filters. Most of it is in both Linux and Windows; differences are noted with each item.

## Copying and moving

- **One operations window** (Ctrl+J): progress, speed, “Pause” and “Resume”. Large copies to the same slow drive wait in a queue, copies to different drives run together.
- **Finish after closing or a crash:** on start the program asks about interrupted copies and skips what's already there. Ctrl+Z works after a restart too.
- **Safe moves to another drive, now also on Windows and with Ctrl+Z and Ctrl+Y.** The original is removed only once the copy is written to the drive. If the drive reports a write error, the originals stay and the program tells you. Version 2.1 had this on Linux only and not when undoing. Moving from a server works the same way: a file leaves the server only after it is written to your drive.
- **Compressing and extracting in the same window:** progress, speed, time left and “Stop”. Videos, photos and other already compressed files go into the archive without compressing them again, so it is much faster. Before you compress you see the size of the selected files and the free space, and afterwards the size of the archive.
- **Extracting straight to the chosen drive**, without a temporary folder in `/tmp`, which on Linux is often kept in memory. The program first checks that there is enough free space, and cleans up after an interruption or a crash.
- **Linux: “Do it as administrator”** when access is denied, for that one operation.
- **Windows: checksum lists**, which Linux has had since 2.1. “Create checksum list” saves a SHA256SUMS file, and opening such a list checks that nothing changed and nothing is missing.

## Tidying and earlier versions

- **“Tidy up this folder…”** sorts the contents into groups: files you already have elsewhere, system junk, photos and videos, large and old files. You choose what happens to each item, and nothing happens before “Run the plan…”. Deleted files go to a quarantine folder on the same drive.
- Tidying can get **hints from a local AI model** (off by default; the model sees names and paths, never contents).
- **Linux: disk images** (.img) open like folders, read-only. The sidebar labels them as images, and “Detach image” closes them.
- **“Earlier versions…”** of a file or folder from restic backups and sync, and on Linux also from btrfs snapshots.
- **Linux: backups of Podman apps:** a new job type with a test restore after each backup and app restore. It supports PostgreSQL, MariaDB and SQLite databases. If restic is missing, the window installs it with one button. Passwords stored in Podman itself (podman secret) are not included, and a restored database uses the default server settings.

## Everyday use

- **Command palette** (Ctrl+Shift+P): commands, folders, hosts, favorites and jobs from a few letters.
- **Your own shortcuts**, select by pattern, invert selection, and paste a clipboard image as PNG (Ctrl+V).
- **Space** shows a large preview. Markdown appears as a document and code in colours.
- **Filters** for type, size and date (words such as `type:pdf size:>100MB`), search inside documents (docx, xlsx, pptx, LibreOffice, on Linux also PDF) and **saved searches** in the sidebar.
- **Linux: drives in the sidebar** update at once, also when another program opens or closes them. An encrypted drive is shown by its model instead of a technical name, for example “KINGSTON DT100 (encrypted)”.
- **Linux: tags and comments** on files, the same as in Dolphin.
- **Column view:** folders side by side, left and right arrows.
- **Git:** the branch next to the path and file states in the list (on Windows file states need Git installed).
- **Dialogs keep their size:** options, messages and progress fit in a window that stays the same size from the moment it opens, and the buttons stay where they are.

## TV and several computers

- **TV view:** large tiles, slideshow and videos, the remote's arrows are enough. Tested in a desktop browser, not yet on a real TV.
- **Shared settings:** the same hosts, favorites, themes, shortcuts and searches on several computers through an encrypted file in a cloud or network folder. When changes arrive from the other computer, a notification appears and a click applies them. When you change the same thing on both, the program asks which version to keep. Passwords and SSH keys aren't sent, and a host whose key isn't on the other computer can still be changed there.
- **Linux: native Wayland (experimental)**, off by default. Turn it on in the settings.
