# Explorer3000 2.1.1: co nowego

Bezpieczniejsze przenoszenie plików, szybkie kopie i wygodniejsze dyski USB. Większość zmian dotyczy Linuksa.

Wersja 2.1.0 ukazała się tylko z plikami dla Windows. 2.1.1 to ten sam program, z plikami dla Windows i Linuksa.

## Ważne: przenoszenie na inny dysk

- **Linux: oryginał znika dopiero, gdy kopia jest zapisana na dysku.** Wcześniej program usuwał go zaraz po skopiowaniu, gdy część danych mogła być jeszcze tylko w pamięci. Zanik prądu albo psujący się dysk mógł wtedy zabrać plik bez żadnego komunikatu. Teraz, gdy dysk zgłosi błąd zapisu, przenoszenie się zatrzymuje, oryginały, które jeszcze nie zostały usunięte, zostają na miejscu, a program o tym mówi.
- **Windows: tej ochrony jeszcze nie ma.** Przenoszenie na inny dysk działa tak jak w 2.0.1.
- **Cofanie (Ctrl+Z) i ponawianie (Ctrl+Y) przenoszenia też jej jeszcze nie mają**, także na Linuksie. Pliki są kopiowane z powrotem, a z poprzedniego miejsca znikają od razu, bez czekania na zapis.

W tych przypadkach ważne dane lepiej skopiować, sprawdzić i dopiero potem usunąć stare.

## Linux

- **Szybkie kopie na btrfs i XFS:** kopia na tym samym dysku powstaje od razu (w naszej próbie 2 GB w 0,07 s zamiast 4,8 s) i nie zajmuje miejsca, dopóki pliki się nie zmienią. Synchronizacja i kopie zapasowe dalej zapisują pełne dane.
- **Dużo małych plików** kopiuje się około dwa razy szybciej.
- Pliki rzadkie, na przykład obrazy maszyn wirtualnych, nie rosną przy kopiowaniu, a dodatkowe atrybuty i uprawnienia (ACL) idą razem z plikiem.
- **„Bezpiecznie odłącz”** dla dysków USB: przycisk ⏏ przy dysku albo prawy klik. Odmontowuje wszystkie partycje, zamyka szyfrowanie i wyłącza zasilanie dysku. Gdy dysku używa jakiś program, okno mówi który i nic nie jest odłączane.
- **Powiadomienie o podłączonym dysku USB** z przyciskiem, który go montuje i otwiera. Wyłączysz je w Ustawieniach programu.
- **Zaszyfrowany dysk (LUKS) z kluczem w `/etc/crypttab`** otwiera się bez pytania o hasło. Bez klucza hasło podajesz w terminalu, a dysk otwiera się potem sam.
- **Listy sum kontrolnych:** otwarcie pliku `SHA256SUMS`, `.sha256`, `.md5` i podobnych sprawdza, czy pliki się nie zmieniły i czy żadnego nie brakuje. Prawy klik → „Utwórz listę sum” tworzy nową listę SHA-256.
- Zmiana harmonogramu synchronizacji nie zatrzymuje już okna na kilka sekund.

## Windows

- „Zapisz” w oknie udostępniania zaraz po anulowaniu hasła głównego nie zatrzymuje już działającego udostępniania.

## Linux i Windows

- **FTPS:** zerwane połączenie nie zatrzymuje już programu na minutę. Program raz ponawia odczyt, a gdy to nie pomoże, mówi o tym po polsku.
- Archiwa tar z plikami rzadkimi wypakowują się poprawnie. Bardzo starego rodzaju takich archiwów program nie wypakuje, ale podpowie polecenie, które to zrobi. Wcześniej wychodził z niego niepełny plik.
- Delete w Analizie zajętości nie zaznacza już sąsiedniego pliku.
- „Co nowego” po aktualizacji czeka na opis wydania, zamiast pokazywać sam link.

---

# Explorer3000 2.1.1: what's new

Safer moving of files, fast copies and easier USB drives. Most of the changes are for Linux.

Version 2.1.0 came out with files for Windows only. 2.1.1 is the same program, with files for both Windows and Linux.

## Important: moving to another drive

- **Linux: the original is removed only once the copy is written to the drive.** Before, the program removed it right after copying, when some of the data could still be only in memory. A power cut or a failing drive could then take the file without any message. Now, if the drive reports a write error, the move stops, the originals that have not been removed yet stay in place, and the program tells you.
- **Windows: this protection isn't there yet.** Moving to another drive works as in 2.0.1.
- **Undoing (Ctrl+Z) and redoing (Ctrl+Y) a move don't have it yet either**, on Linux too. The files are copied back and disappear from the previous place right away, without waiting for the write.

In these cases it's better to copy important data, check it, and only then delete the old files.

## Linux

- **Fast copies on btrfs and XFS:** a copy on the same drive is instant (2 GB in 0.07 s instead of 4.8 s in our test) and takes no space until the files change. Sync and backups still write the full data.
- **Lots of small files** copy about twice as fast.
- Sparse files, such as virtual machine images, don't grow when copied, and extra attributes and permissions (ACL) travel with the file.
- **“Safely remove”** for USB drives: the ⏏ button next to the drive, or right-click. It unmounts all partitions, locks the encryption and powers the drive off. If a program is using the drive, a window tells you which one and nothing is removed.
- **A notification when you plug in a USB drive**, with a button that mounts and opens it. You can turn it off in Program settings.
- **An encrypted drive (LUKS) with its key in `/etc/crypttab`** opens without asking for a password. Without a key you type the password in a terminal, and the drive then opens by itself.
- **Checksum lists:** opening a `SHA256SUMS`, `.sha256`, `.md5` or similar file checks that the files haven't changed and none are missing. Right-click → “Create checksum list” makes a new SHA-256 list.
- Changing a sync schedule no longer freezes the window for a few seconds.

## Windows

- “Save” in the sharing window right after cancelling the master password no longer stops sharing that is running.

## Linux and Windows

- **FTPS:** a dropped connection no longer freezes the program for a minute. The program retries reading once, and if that doesn't help, it tells you clearly.
- Tar archives with sparse files extract correctly. The program won't extract a very old kind of these archives, but it suggests a command that will. Before, you got an incomplete file.
- Delete in Disk usage analysis no longer selects the neighbouring file.
- “What's new” after an update waits for the release notes instead of showing just a link.
