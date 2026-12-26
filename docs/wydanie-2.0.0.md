# Explorer3000 2.0.0: co nowego

Największe wydanie do tej pory: motywy kolorów, archiwa jak foldery, miniatury, WebDAV, kopie zapasowe, zgłaszanie błędów i dużo nowości na Linuksie. Do tego przegląd całego kodu, który kopiuje, przenosi, usuwa i synchronizuje pliki. Jeśli masz zadania synchronizacji z 1.4.0, przeczytaj też „Co działa inaczej niż w 1.4.0”.

## Wygląd

- **Motywy kolorów** (⚙ → Ustawienia programu → „Motyw kolorów”): osiem gotowych, m.in. Świąteczny, Koci ze śladami łapek w tle, Nocny Ogród, Zimowa noc, Zachód słońca, Kawa i Wysoki kontrast. Każdy w wersji ciemnej i jasnej.
- **Własne motywy:** „Zmień kolory…” pozwala podmienić każdy z 46 kolorów programu z podglądem na żywo, zapisać wynik, wyeksportować go do pliku i wczytać na innym komputerze. Własne motywy są też w pełnej kopii programu.
- **Kolory z pliku `style.css`:** program odczytuje go na bieżąco, więc można go połączyć z matugenem albo pywalem.
- **Obrazek w tle okna:** własny, z suwakiem przyciemnienia (⚙ → Ustawienia programu), z każdym motywem. Może być jeden na całe okno albo mały, powtarzany w kafelkach. Domyślnie wyłączony. Program pamięta tylko, gdzie leży plik, więc na innym komputerze trzeba wybrać obrazek jeszcze raz: nie ma go w eksporcie motywu ani w pełnej kopii.

## Pliki i archiwa

- **Archiwa jak foldery:** zip, 7z, rar, tar, tar.gz, tar.xz, tar.bz2 i tar.zst otwierają się w panelu, także z hasłem. Kopiowanie i przeciąganie wypakowuje pliki, samo wnętrze jest tylko do odczytu. „Spakuj…” tworzy zip i tar.gz, a z zainstalowanym 7-Zip także 7z.
- **Miniatury:** siatka ze zdjęciami, filmami i PDF-ami zamiast listy. Włączasz ją w nagłówku panelu, osobno dla każdego folderu, a rozmiar zmieniasz suwakiem albo Ctrl+kółkiem.
- **Szukanie w treści plików:** wyniki pokazują numer linii i fragment tekstu. Działa na dyskach i udziałach sieciowych, nie na serwerach.
- **Duplikaty** (prawy klik na folderze → „Znajdź duplikaty…”): pliki o identycznej treści w grupach. Zaznaczone kopie idą do Kosza, a jedna z każdej grupy zawsze zostaje.
- **Raport zajętości dla Claude i innych modeli językowych:** przycisk na dole Analizy zajętości tworzy tekst, z którego model podpowie, co posprzątać. Zawiera największe foldery i pliki, dawno nieużywane pliki, cache i kopie. Możesz ukryć nazwy, a program nigdzie go nie wysyła.
- **„Zastąp starszy plik”:** gdy przy zmianie nazwy „pc (1).txt” na „pc.txt” ta nazwa jest zajęta, program mówi, który plik jest starszy, i może przenieść go do Kosza. Ctrl+Z cofa całość.
- **Skróty do plików i folderów:** prawy klik → „Utwórz skrót” (Ctrl+M) tworzy skrót obok, a „Wklej skrót” (Ctrl+Shift+M) albo przeciągnięcie z Ctrl+Shift robi go w innym folderze. Na Linuksie i na serwerze SFTP to dowiązanie symboliczne, na Windows zwykły plik `.lnk`, a skrót do folderu otwiera się w panelu. Ctrl+Z usuwa utworzone skróty, a usunięcie skrótu nigdy nie rusza oryginału.
- **Strzałka „Dalej”** (także Alt+→ i boczny przycisk myszy) oraz przycisk wyboru kolumn, osobno dla każdego panelu.
- **Skróty w stylu Total Commandera:** F3 podgląd, F4 edycja, F5 kopiuj, F6 przenieś, F7 nowy folder, F8 usuń. Domyślnie wyłączone, włączysz je w ⚙ → Ustawienia programu.

## Serwery i udostępnianie

- **WebDAV:** Nextcloud, Synology, Hetzner Storage Box i inne serwery przeglądasz jak zwykły folder. „Podłącz jako dysk” udostępnia je też innym programom.
- **SFTP loguje się jak ssh:** nowe połączenia domyślnie korzystają z `~/.ssh/config`, agenta SSH i kluczy z `~/.ssh`, a na końcu pytają o hasło. Klucz serwera jest sprawdzany w `~/.ssh/known_hosts`, tak jak w terminalu.
- **Jednorazowy link** (prawy klik → „Udostępnij link…”): plik albo folder na godzinę, 24 godziny albo 7 dni, z kodem QR, bez podawania hasła. Działa w sieci lokalnej.
- **Skrzynka:** folder tylko do wysyłania. Inni wrzucają pliki, ale nie widzą zawartości.
- **Telewizor** loguje się na stronie udostępnienia 6-cyfrowym kodem zamiast hasłem.
- Udostępnienie HTTPS można podłączyć na innym komputerze jako dysk sieciowy.

## Synchronizacja i kopie zapasowe

- **Zabezpieczenia:** zadanie zatrzymuje się i czeka na Ciebie, gdy miałoby usunąć zbyt wiele plików albo gdy w miejscu celu jest inny dysk. Nowe zadanie z harmonogramem rusza dopiero po pierwszym uruchomieniu z okna, z listą zmian.
- **Okno „Wersje”:** przeglądanie i przywracanie poprzednich wersji plików, także całego folderu z wybranego dnia. Do wyboru przechowywanie 7 dziennych, 4 tygodniowych i 6 miesięcznych wersji oraz limit rozmiaru.
- **Sprawdzanie kopii:** po kopiowaniu program może porównać sumy SHA-256 (próbka albo wszystkie pliki). Zadanie bez udanej kopii od dłuższego czasu jest oznaczone jako „nieaktualna”.
- **Nowe rodzaje kopii:** restic (Windows i Linux), migawki btrfs i wyłączone maszyny wirtualne libvirt (Linux).
- **Chmura przez rclone** jako folder zadania. Zadania z danymi wrażliwymi przyjmują tylko zaszyfrowane połączenie typu `crypt`.
- **Polecenia przed i po** synchronizacji, z limitem czasu, oraz **Raport zadań** ze stanem wszystkich kopii w jednym miejscu.
- Linux: zadanie może ruszyć samo po podłączeniu dysku z kopią.

## Linux

- **Kosz w panelu bocznym:** zawartość koszy ze wszystkich dysków, z oryginalnym miejscem i datą usunięcia. Możesz przywracać, usuwać trwale i opróżniać.
- **„Otwórz za pomocą”** i wybór programu domyślnego dla typu pliku, także we Właściwościach. To ustawienie widzą też inne programy.
- **Dyski:** niezamontowane partycje widać w panelu bocznym, a kliknięcie je montuje. „Zamontuj na stałe…” dopisuje dysk do fstab, a „Przejmij dysk…” daje Ci prawo zapisu na dysku założonym przez roota.
- **Chmury i serwery jako foldery:** połączenia rclone montują się kliknięciem w `~/Chmura`, a serwery SFTP przez sshfs w `~/Serwery`.
- **Taildrop:** wysyłanie i odbieranie plików między urządzeniami w sieci Tailscale z menu plików.
- **AppImage, programy i skrypty** uruchamiają się z listy plików. Skrypty działają w terminalu, który nie zamyka się od razu po zakończeniu.
- „Edytuj” i „Edytuj w” w menu plików tekstowych, kolumny „Uprawnienia” i „Właściciel”, Super+E w KDE Plasma.
- KDE Plasma: okno programu, w którym otwierasz plik, wychodzi na wierzch.
- **Pliki z dysku Windows (NTFS, FAT, exFAT)** dostają po skopiowaniu zwykłe uprawnienia, a nie prawo wykonywania dla wszystkiego. Programy i skrypty z takiego dysku też go nie mają: program zapyta o nie przy uruchomieniu, a skryptowi nadasz je we Właściwościach. Pliki skopiowane wcześniej naprawi prawy klik na folderze → „Napraw uprawnienia…”.
- „Polecane programy” i Samba instalują się przyciskiem także na Archu, Fedorze i openSUSE.
- Pakiety instalują się na Debianie 13, Ubuntu 26.10 i openSUSE.

## Aktualizacje programu

- **Aktualizacja przyciskiem na każdym Linuksie:** .deb, .rpm, pakiet pacmana i tar.gz.
- **„Przy zamknięciu”:** aktualizacja pobiera się od razu, a instaluje po zamknięciu programu.
- **„Co nowego”** pokazuje się po aktualizacji, w języku programu.
- **Wersje testowe są teraz w prywatnym repozytorium.** Program pobiera je po podaniu jego adresu i tokenu GitHuba (⚙ → Aktualizacje → „Dostęp do wersji testowych…”). Wydania oficjalne przychodzą jak dotąd, bez logowania.
- Program działa na .NET 10, wspieranym do 2028 roku.

## Zgłaszanie błędów

- **⚙ → „Zgłoś błąd…”** układa zgłoszenie z Twoim opisem, wersją programu i systemu oraz ostatnimi błędami, a potem otwiera je w przeglądarce na stronie programu na GitHubie. Do wysłania potrzebne jest konto na GitHubie.
- Nazwy plików, użytkownika, serwerów i adresy są zamienione na numery, a cały tekst widać przed wysłaniem. Program sam niczego nie wysyła.
- Dziennik błędów zapisuje teraz także błędy pokazane w oknach. Nie ma w nim haseł ani tokenów.

## Najważniejsze poprawki

- **Zmiana nazwy i usuwanie trafiają we właściwy plik.** F2 w wynikach wyszukiwania mogło zmienić inny plik o tej samej nazwie, w Windows po posortowaniu wyników zaznaczały się też takie pliki z innych folderów, a w Linuksie analiza zajętości sama przeskakiwała na największy plik.
- **Podłączony dysk jest bezpieczny.** Usunięcie folderu, w którym jest podłączony dysk albo serwer, mogło skasować pliki po drugiej stronie. Teraz program odmawia i mówi, co odłączyć.
- **Przenoszenie:** plik przeniesiony na samego siebie pod inną ścieżką (dowiązanie, udział na własnym dysku) nie znika. Gdy przy przenoszeniu folderu na inny dysk choć jeden plik się nie skopiuje, folder źródłowy zostaje w całości.
- **Synchronizacja nie bierze nieczytelnego folderu ani dowiązania za usunięte.** Tuż przed usunięciem albo zastąpieniem sprawdza plik jeszcze raz, a odłączenie dysku w trakcie ją przerywa.
- **Serwery:** zerwane połączenie nie niszczy poprzedniej wersji pliku (SFTP, FTP). Usunięcie dowiązania na SFTP usuwa samo dowiązanie, a nie to, na co wskazuje.
- **Udostępnianie FTPS:** zamknięte drogi do logowania bez szyfrowania i do zapisu poza udostępnionym folderem.
- **Pulpit zdalny (Linux):** połączenie RDP z zapamiętanym hasłem działa. Wcześniej serwer zawsze odrzucał logowanie.
- **Panel boczny (Linux):** podpowiedź zasłaniająca następny wiersz nie połyka już kliknięcia.
- **Dyski USB (Linux):** dysk ze spacją w nazwie nie znika już z panelu bocznego po zamontowaniu, a dysk NTFS nie przeskakuje do sekcji „Sieć”. Dwuklik na dysku i dysk, który przed chwilą zamontował inny program, otwierają się, zamiast pokazywać błąd.
- **Własne akcje:** nazwa pliku nie może już wykonać się jako polecenie.
- **Ustawienia:** o uszkodzonym pliku ustawień albo bazy hostów program mówi od razu i zostawia jego kopię.
- **Windows:** usunięte pliki czekają 60 sekund na „Cofnij”, zanim trafią do Kosza. Okna wyższe niż ekran się przewijają.
- Zamknięcie programu w trakcie kopiowania, usuwania albo synchronizacji najpierw pyta.

## Co działa inaczej niż w 1.4.0

- **Limit usuwania 20% obejmuje też Twoje dotychczasowe zadania.** Gdy zadanie miałoby usunąć więcej plików w celu, zatrzyma się także z harmonogramu. W oknie wybierz „Usuń mimo to” albo zmień limit w zadaniu (0 = bez limitu).
- **Windows:** na dyskach sieciowych i pendrive'ach, które nie mają Kosza, synchronizacja przenosi usunięte pliki do folderu `.explorer3000-kosz` w celu i trzyma je 30 dni. Zajmują tam miejsce.
- **Folder wersji:** każde zadanie ma w nim teraz własny podfolder. Starsze wersje zostają na miejscu i nadal da się je przywrócić.
- „Cofnij” po kopiowaniu zostawia kopię, której oryginał zmienił się w międzyczasie.
- Przeciąganie z Ctrl+Shift tworzy skrót. Wcześniej kopiowało albo przenosiło.
- Wysyłanie na serwer SFTP i FTP potrzebuje na chwilę miejsca na starą i nową wersję pliku.
- Windows: plików z kropką albo spacją na końcu nazwy program nie rusza i mówi dlaczego. Wcześniej mógł je pomylić z innymi.
- Windows: własna akcja uruchamiana przez cmd nie przyjmuje nazwy pliku z `%ZMIENNĄ%`.

## Aktualizacja z 1.4.0

- **Windows, pakiet .deb i tar.gz we własnym folderze:** wystarczy przycisk „Zainstaluj” w programie.
- **Arch, Fedora, openSUSE i tar.gz w folderze administratora:** tę jedną wersję zainstaluj ręcznie, polecenia są w README. Następne zainstaluje już przycisk.
- Przejrzyj zadania zaimportowane kiedyś z FreeFileSync. Nietypowe ustawienia mogły dać tryb, który usuwa pliki.
- Sortowanie folderów na serwerach trzeba ustawić jeszcze raz.
- Zapamiętane klucze serwerów i sposoby logowania zostają bez zmian.

## Jeśli używasz wersji testowej 1.5

- Migawki btrfs: zainstaluj ponownie pomocnika roota, bez tego „Przerwij” nie zatrzyma kopii.
- Restic: migawek zrobionych przed wersją experimental.7 program już sam nie usuwa. Jeśli zajmują miejsce, usuń je ręcznie.
- Samba skonfigurowana na Archu przez wersję experimental.7 dopuszcza gości. Nowa konfiguracja ich nie wpuszcza, ale istniejącego `smb.conf` program sam nie zmienia.

---

# Explorer3000 2.0.0: what's new

The biggest release so far: color themes, archives as folders, thumbnails, WebDAV, backups, bug reports and a lot of new things on Linux. On top of that, a review of all the code that copies, moves, deletes and synchronizes files. If you have sync jobs from 1.4.0, also read “What works differently from 1.4.0”.

## Appearance

- **Color themes** (⚙ → Program settings → “Color theme”): eight built-in ones, including Christmas, Cat with paw prints in the background, Night Garden, Winter night, Sunset, Coffee and High contrast. Each has a dark and a light version.
- **Your own themes:** “Change colors…” lets you replace any of the program's 46 colors with a live preview, save the result, export it to a file and import it on another computer. Your themes are also part of the full program backup.
- **Colors from a `style.css` file:** the program picks up changes right away, so it works with tools like matugen or pywal.
- **Window background picture:** your own, with a dimming slider (⚙ → Program settings), with any theme. It can be one for the whole window or a small one repeated as tiles. Off by default. The program only remembers where the file is, so on another computer you have to choose the picture again: it is not part of a theme export or the full backup.

## Files and archives

- **Archives as folders:** zip, 7z, rar, tar, tar.gz, tar.xz, tar.bz2 and tar.zst open in the pane, also with a password. Copying and dragging extracts the files; the inside itself is read-only. “Compress…” creates zip and tar.gz, and with 7-Zip installed also 7z.
- **Thumbnails:** a grid with photos, videos and PDFs instead of the list. Turn it on in the pane header, separately for each folder, and change the size with the slider or Ctrl+wheel.
- **Search in file contents:** the results show the line number and a piece of the text. It works on drives and network shares, not on servers.
- **Duplicates** (right-click a folder → “Find duplicates…”): files with identical contents in groups. The selected copies go to the Recycle Bin / Trash, and one from each group always stays.
- **Disk usage report for Claude and other language models:** a button at the bottom of the disk usage analysis creates a text from which the model can suggest what to clean up. It has the largest folders and files, files not used for a long time, caches and backups. You can hide the names, and the program does not send it anywhere.
- **“Replace the older file”:** when you rename “pc (1).txt” to “pc.txt” and that name is taken, the program tells you which file is older and can move it to the Recycle Bin / Trash. Ctrl+Z undoes all of it.
- **Shortcuts to files and folders:** right-click → “Create shortcut” (Ctrl+M) puts one next to the original, and “Paste shortcut” (Ctrl+Shift+M) or dragging with Ctrl+Shift creates it in another folder. On Linux and on SFTP servers it is a symbolic link, on Windows a regular `.lnk` file, and a shortcut to a folder opens in the pane. Ctrl+Z removes the created shortcuts, and deleting a shortcut never touches the original.
- **Forward arrow** (also Alt+→ and the side mouse button) and a button for choosing columns, separately for each pane.
- **Total Commander-style shortcuts:** F3 view, F4 edit, F5 copy, F6 move, F7 new folder, F8 delete. Off by default, turn them on in ⚙ → Program settings.

## Servers and sharing

- **WebDAV:** browse Nextcloud, Synology, Hetzner Storage Box and other servers like a regular folder. “Connect as drive” makes them available to other programs too.
- **SFTP signs in like ssh:** new connections use `~/.ssh/config`, the SSH agent and keys from `~/.ssh` by default, and ask for a password last. The server key is checked in `~/.ssh/known_hosts`, as in the terminal.
- **One-time link** (right-click → “Share link…”): a file or folder for an hour, 24 hours or 7 days, with a QR code and no password to type. It works in the local network.
- **Drop box:** an upload-only folder. Others put files in, but do not see what is inside.
- **A TV** signs in on the share page with a 6-digit code instead of a password.
- An HTTPS share can be connected on another computer as a network drive.

## Synchronization and backups

- **Safeguards:** a job stops and waits for you when it would delete too many files or when a different disk is in the target's place. A new scheduled job starts only after its first run from the window, with the list of changes.
- **“Versions” window:** browse and restore previous versions of files, also a whole folder from a chosen day. You can keep 7 daily, 4 weekly and 6 monthly versions and set a size limit.
- **Checking copies:** after copying, the program can compare SHA-256 checksums (a sample or all files). A job without a successful copy for too long is marked as out of date.
- **New kinds of backup:** restic (Windows and Linux), btrfs snapshots and powered-off libvirt virtual machines (Linux).
- **Cloud through rclone** as a job folder. Jobs with sensitive data accept only an encrypted connection of the `crypt` type.
- **Commands before and after** a sync, with a time limit, and a **Jobs report** with the state of all backups in one place.
- Linux: a job can start by itself when you connect the backup drive.

## Linux

- **Trash in the sidebar:** the contents of the trash folders on all drives, with the original location and deletion date. You can restore, delete permanently and empty.
- **“Open with”** and choosing the default program for a file type, also in Properties. Other programs use this setting too.
- **Drives:** unmounted partitions are visible in the sidebar and a click mounts them. “Mount permanently…” adds the drive to fstab, and “Take over drive…” gives you write access to a drive created by root.
- **Clouds and servers as folders:** rclone connections mount with a click in `~/Chmura`, and SFTP servers through sshfs in `~/Serwery`.
- **Taildrop:** send and receive files between devices in your Tailscale network from the file menu.
- **AppImage files, programs and scripts** run from the file list. Scripts run in a terminal that does not close right after they finish.
- “Edit” and “Edit with” in the menu of text files, “Permissions” and “Owner” columns, Super+E in KDE Plasma.
- KDE Plasma: the window of the program that opens your file comes to the front.
- **Files from a Windows drive (NTFS, FAT, exFAT)** get ordinary permissions when copied, instead of execute permission on everything. Programs and scripts from such a drive do not have it either: you are asked about it when you start a program, and for a script you set it in Properties. For files copied earlier, right-click the folder → “Repair permissions…”.
- Recommended programs and Samba also install with a button on Arch, Fedora and openSUSE.
- The packages install on Debian 13, Ubuntu 26.10 and openSUSE.

## Program updates

- **One-click update on every Linux:** .deb, .rpm, the pacman package and tar.gz.
- **“When I close”:** the update downloads right away and installs after you close the program.
- **“What's new”** appears after an update, in the program's language.
- **Test versions are now in a private repository.** The program downloads them once you enter its address and a GitHub token (⚙ → Updates → “Access to test versions…”). Official releases arrive as before, without signing in.
- The program runs on .NET 10, supported until 2028.

## Reporting bugs

- **⚙ → “Report a bug…”** prepares a report with your description, the program and system version and the latest errors, then opens it in your browser on the program's GitHub page. You need a GitHub account to submit it.
- File, user and server names and addresses are replaced with numbers, and you see the whole text before submitting. The program does not send anything itself.
- The error log now also records errors shown in windows. It contains no passwords or tokens.

## Most important fixes

- **Renaming and deleting reach the right file.** F2 in search results could rename another file with the same name, on Windows sorting the results also selected such files from other folders, and on Linux the disk usage analysis jumped to the largest file by itself.
- **A connected disk is safe.** Deleting a folder with a disk or server connected inside it could delete the files on the other side. Now the program refuses and says what to disconnect.
- **Moving:** a file moved onto itself under another path (a link, a share of your own disk) no longer disappears. When a folder is moved to another disk and even one file cannot be copied, the whole source folder stays.
- **Sync does not take an unreadable folder or a link for a deleted one.** Right before deleting or replacing a file it checks the file again, and disconnecting the disk stops the run.
- **Servers:** a broken connection does not destroy the previous version of a file (SFTP, FTP). Deleting a link on SFTP deletes only the link, not what it points to.
- **FTPS sharing:** closed the ways to sign in without encryption and to write outside the shared folder.
- **Remote desktop (Linux):** an RDP connection with a remembered password works. Before, the server always refused the sign-in.
- **Sidebar (Linux):** a tooltip covering the next row no longer swallows the click.
- **USB drives (Linux):** a drive with a space in its name no longer disappears from the sidebar once mounted, and an NTFS drive no longer jumps to the “Network” section. A double-click on a drive, and a drive that another program has just mounted, open it instead of showing an error.
- **Custom actions:** a file name can no longer run as a command.
- **Settings:** the program tells you right away about a damaged settings file or hosts database and keeps a copy of it.
- **Windows:** deleted files wait 60 seconds for “Undo” before they go to the Recycle Bin. Windows taller than the screen scroll.
- Closing the program while it copies, deletes or synchronizes asks first.

## What works differently from 1.4.0

- **The 20% deletion limit also covers your existing jobs.** When a job would delete more of the files in the target, it stops, also when started by the schedule. In the window choose “Delete anyway” or change the limit in the job (0 = no limit).
- **Windows:** on network drives and USB drives, which have no Recycle Bin, sync moves deleted files to the `.explorer3000-kosz` folder in the target and keeps them for 30 days. They take up space there.
- **Versions folder:** each job now has its own subfolder in it. Older versions stay where they are and can still be restored.
- “Undo” after copying keeps a copy whose original has changed in the meantime.
- Dragging with Ctrl+Shift creates a shortcut. Before, it copied or moved.
- Uploading to an SFTP or FTP server needs room for the old and the new version of the file for a moment.
- Windows: the program does not touch files with a dot or a space at the end of the name and says why. Before, it could mistake them for others.
- Windows: a custom action run through cmd does not accept a file name with `%VARIABLE%`.

## Updating from 1.4.0

- **Windows, the .deb package and tar.gz in your own folder:** the “Install” button in the program is enough.
- **Arch, Fedora, openSUSE and tar.gz in an administrator's folder:** install this one version by hand, the commands are in the README. The button installs the next ones.
- Review jobs once imported from FreeFileSync. Unusual settings could give a mode that deletes files.
- Sorting of folders on servers has to be set once more.
- Remembered server keys and sign-in methods stay as they were.

## If you use a 1.5 test version

- btrfs snapshots: install the root helper again, otherwise “Stop” will not stop a backup.
- Restic: the program no longer removes snapshots made before experimental.7 by itself. If they take up space, remove them by hand.
- Samba set up on Arch by experimental.7 lets guests in. A new configuration does not, but the program does not change an existing `smb.conf` by itself.
