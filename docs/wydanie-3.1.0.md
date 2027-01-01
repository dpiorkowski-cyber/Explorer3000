# Explorer3000 3.1.0: co nowego

Najważniejsze: pliki zastąpione przy kopiowaniu nie przepadają, „Spakuj” ma hasło, a Porządki zaczynają od raportu. Do tego przerobione są prawie wszystkie okna. Nowości są w Linuksie i w Windows, wyjątki są opisane.

## Kopiowanie i usuwanie

- **Zastąpione pliki trafiają do kosza.** Do wersji 3.0.1, gdy przy kopiowaniu wybierało się „Zastąp”, stary plik przepadał i „Cofnij” go nie przywracało. Teraz leży w koszu, a Ctrl+Z przywraca go na miejsce. Wyłączysz to w oknie „Pliki już istnieją” albo na stałe w ustawieniach. Gdy na dysku jest mało miejsca albo dysk nie ma kosza, okno mówi przed kliknięciem, że stara wersja przepadnie.
- **Okno „Pliki już istnieją”** pokazuje obok siebie daty i rozmiary, mówi, który plik jest nowszy i ile miejsca zajmą stare wersje.
- **Trwałe usuwanie** (Shift+Delete) pokazuje listę nazw z rozmiarami i pozwala w ostatniej chwili wybrać kosz.
- **Przenoszenie na serwer** pomija dysk podłączony w środku folderu i mówi o tym. Jego zawartość zostaje na miejscu.

## Archiwa

- **Hasło w oknie „Spakuj”**: szyfrowanie AES-256 w plikach 7z (ukrywa też nazwy plików) i zip (nazwy widać). Robi to program 7-Zip, a gdy go nie ma, okno pomaga go zainstalować.
- **Trzy stopnie kompresji**: szybko i większy plik, zwykła, mały plik i dłużej.
- **„Spakuj” zaczyna od 7z**: plik jest mniejszy niż zip, ale pakuje się wyraźnie dłużej, a starszy Windows potrzebuje do niego 7-Zip albo podobnego programu. Inny format wybrany w oknie działa tylko ten jeden raz. „Ustaw jako domyślne” zapamiętuje bieżący format i kompresję na stałe. Bez programu 7-Zip okno zaczyna od zip.
- **„Spakuj” działa na serwerach**: SFTP, FTP i WebDAV. Serwer sam nie umie pakować, więc program pobiera pliki na ten komputer, pakuje je i wysyła archiwum do tego samego folderu. Dane idą więc przez sieć w obie strony.
- **Szybsze pakowanie zip i tar.gz**, bo na wszystkich rdzeniach procesora. W naszym pomiarze na 4 rdzeniach 660 MB spakowało się w 8 sekund zamiast 23.

## Porządki

- **Najpierw raport z propozycjami**: co masz już gdzie indziej, co jest pozostałością po systemie, których filmów i dużych plików dawno nie używasz, a co jest tylko tutaj. Przycisk „Pokaż te pliki” otwiera listę. Raport niczego nie usuwa ani nie zaznacza.
- **Pola wyboru na liście**: jedna decyzja dla wielu plików naraz.
- **„Zapisz raport…”** tworzy plik z podsumowaniem i tabelę ze wszystkimi plikami, tylko na Twoim komputerze.
- **Lokalny model AI**, jeśli go włączysz, dopisuje zdanie do wybranej propozycji po kliknięciu „Dopytaj model”. Liczby zawsze liczy program.

## Okna

- **Nic nie skacze.** Okna, listy i przyciski mają stałe miejsce i wielkość, także w trakcie pracy i przy długich nazwach.
- **Lista plików**: w wąskim panelu nazwa ma zawsze miejsce, chowają się dodatkowe kolumny.
- **Przyciski mówią, co zrobią**, na przykład „Usuń trwale” zamiast „Tak”. Enter w takim pytaniu rezygnuje, teraz także w Windows.
- **Niedostępna opcja jest szara i mówi dlaczego**, a komunikat o błędzie ma przycisk albo radę, co dalej.
- **Ustawienia programu** są podzielone na kategorie.
- **Udostępnianie** pyta najpierw, kto ma otworzyć folder, a adres, hasło i kod QR są od razu na wierzchu.
- **Synchronizacja**: podgląd zaczyna od najważniejszego, a starsze wersje wybierasz według pliku albo dnia.
- **Hosty i klucze SSH**: trzy najważniejsze pola na wierzchu, a wgranie klucza na serwery prowadzi krok po kroku.
- **Szukanie (Ctrl+F)** działa z każdego miejsca w oknie, a pole szukania ma lupę i kolorową ramkę. W Linuksie szuka też w koszu.
- **Linux, kilka monitorów**: menu, listy i okna otwierają się tam, gdzie klikasz, także gdy system źle podaje wielkość monitora.
- **Lepiej widoczne napisy** w kolorze motywu, także w gotowych motywach. Własny motyw wygląda jak dotąd.

## Drobniejsze

- **„Przypięte”** przyjmują też foldery z serwerów (SFTP, FTP, WebDAV): przeciągnij folder na pasek albo użyj prawego kliku. Kliknięcie łączy z serwerem, a hasło nie trafia do zapisanego adresu.
- **Wspólne ustawienia**: ścieżka klucza SSH może być inna na każdym komputerze.
- **Pliki otwierane z serwera** leżą na dysku, a nie w `/tmp`. Kopia z niewysłanymi zmianami zostaje także po ponownym uruchomieniu programu.
- **Linux: aktualizacja w terminalu** przy otwartym programie pokazuje pasek „Uruchom ponownie”.
- „Hash” nazywa się teraz wszędzie „suma kontrolna”, a „Folder domowy panelu” to „Folder startowy panelu”.

Okna w Windows sprawdziliśmy pod Wine, a nie na prawdziwym Windows. Gdy coś wygląda źle, użyj ⚙ → „Zgłoś błąd…”.

---

# Explorer3000 3.1.0: what's new

The highlights: files replaced while copying are no longer lost, “Compress” has a password, and tidying starts with a report. Almost every window has been reworked too. It's all in both Linux and Windows, exceptions are noted.

## Copying and deleting

- **Replaced files go to the Trash.** Up to version 3.0.1, when you chose “Replace” while copying, the old file was gone and “Undo” did not bring it back. Now it is in the Trash (the Recycle Bin on Windows), and Ctrl+Z puts it back. You can turn this off in the “Files already exist” window or permanently in the settings. When the disk is short on space or has no Trash, the window tells you before you click that the old version will be gone.
- **The “Files already exist” window** shows dates and sizes side by side, tells you which file is newer and how much space the old versions will take.
- **Permanent deletion** (Shift+Delete) shows a list of names with sizes and lets you choose the Trash at the last moment.
- **Moving to a server** skips a drive connected inside the folder and tells you about it. Its contents stay where they are.

## Archives

- **A password in the “Compress” window**: AES-256 encryption in 7z files (which also hides file names) and zip files (names stay visible). The 7-Zip program does the work, and if it's missing, the window helps you install it.
- **Three compression levels**: fast with a larger file, normal, small file but slower.
- **“Compress” starts with 7z**: the file is smaller than a zip, but compressing takes clearly longer, and older Windows needs 7-Zip or a similar program to open it. A different format chosen in the window applies only that one time. “Set as default” keeps the current format and compression for good. Without the 7-Zip program the window starts with zip.
- **“Compress” works on servers**: SFTP, FTP and WebDAV. A server can't compress files by itself, so the program downloads them to this computer, packs them and uploads the archive to the same folder. That means the data goes over the network both ways.
- **Faster zip and tar.gz**, because all processor cores are used. In our measurement on 4 cores, 660 MB took 8 seconds instead of 23.

## Tidying

- **A report with proposals comes first**: what you already have elsewhere, what is left over from the system, which videos and large files you haven't used for long, and what is only here. “Show these files” opens the list. The report doesn't delete or select anything.
- **Checkboxes in the list**: one decision for many files at once.
- **“Save report…”** creates a file with a summary and a table with every file, only on your computer.
- **A local AI model**, if you turn it on, adds a sentence to a chosen proposal when you click “Ask the model”. The program always does the counting.

## Windows and dialogs

- **Nothing jumps around.** Windows, lists and buttons keep their place and size, also while working and with long names.
- **File list**: in a narrow pane the name always has room, extra columns are hidden.
- **Buttons say what they do**, for example “Delete permanently” instead of “Yes”. Enter cancels such a question, now on Windows too.
- **An unavailable option is grey and says why**, and an error message has a button or advice on what to do next.
- **Program settings** are divided into categories.
- **Sharing** first asks who should open the folder, and the address, password and QR code are visible right away.
- **Sync**: the preview starts with what matters most, and you choose earlier versions by file or by day.
- **Hosts and SSH keys**: the three most important fields come first, and copying a key to servers goes step by step.
- **Search (Ctrl+F)** works from anywhere in the window, and the search box has a magnifier and a colored frame. On Linux it also searches the Trash.
- **Linux, several monitors**: menus, lists and windows open where you click, also when the system reports the wrong monitor size.
- **Text in the theme color is easier to read**, also in the built-in themes. Your own theme looks the same as before.

## Smaller things

- **“Pinned”** now takes folders from servers too (SFTP, FTP, WebDAV): drag a folder to the sidebar or right-click it. Clicking it connects to the server, and the password is never stored in the saved address.
- **Shared settings**: the SSH key path can be different on each computer.
- **Files opened from a server** are kept on the disk, not in `/tmp`. A copy with changes that were not sent yet stays there after the program restarts.
- **Linux: updating in the terminal** while the program is open shows a “Restart” bar.
- “Hash” is now called “checksum” everywhere, and a pane's “home folder” is now its “start folder”.

We checked the Windows dialogs under Wine, not on real Windows. If something looks wrong, use ⚙ → “Report a bug…”.
