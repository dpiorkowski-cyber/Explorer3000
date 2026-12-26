# Explorer3000 2.0.1: co nowego

Poprawki zgłoszone zaraz po 2.0.0 i tło w motywach.

## Linux

- **„Pokaż w folderze” z przeglądarki** nie przechodzi już do innego menedżera plików. Dolphin otwarty w chwili, gdy Explorer3000 uruchamiał się ponownie, przejmował te prośby i nie oddawał ich do zamknięcia. Teraz nowy proces przejmuje je prosto od starego. Gdy mimo to odbiera je inny program, powie to powiadomienie i Ustawienia programu.
- Explorer3000 dopiero co ustawiony jako domyślny menedżer plików od razu uruchamia się na „Pokaż w folderze”. Wcześniej, jeśli był zamknięty, działało to dopiero po ponownym zalogowaniu.
- **Program, w którym otwierasz plik, znowu wychodzi na wierzch (KDE Plasma)**, także gdy jego okno nazywa się inaczej niż sam program. Tak ma na przykład Obsidian od wersji 1.16.
- Gdy zaraz po otwarciu pliku wrócisz do Explorer3000, okno tamtego programu już go nie zasłoni.
- **Dysk używany przez inny program:** kliknięcie dysku, który jest właśnie kopiowany albo sprawdzany, mówi, który program go używa, i pyta, czy mimo to montować. Wcześniej program czekał bez słowa. Przy wolnym montowaniu pasek stanu mówi, że trwa.
- Widok analityka nie zapisuje już setek zbędnych wpisów w dzienniku systemu.

## Motywy

- Motyw Świąteczny ma w tle okna zimowy krajobraz.
- Motyw może mieć własny obrazek w tle, razem z układem i przyciemnieniem. Jest w tym samym pliku `.e3ktheme`, więc działa też po wysłaniu motywu komuś innemu. Przy eksporcie można dołączyć obrazek, który masz teraz w tle okna.
- „Importuj…” i „Eksportuj…” są od razu pod listą motywów w Ustawieniach programu.
- Tło okna wybiera się z listy: z motywu, własny obrazek albo bez obrazka.
- Własne i zaimportowane motywy leżą w folderze `themes` obok ustawień. Plik wrzucony tam ręcznie też pojawi się na liście. Własne motywy z 2.0.0 przechodzą tam same przy pierwszym uruchomieniu, a po powrocie do 2.0.0 nie będzie ich na liście.

---

# Explorer3000 2.0.1: what's new

Fixes for problems reported right after 2.0.0, and backgrounds in themes.

## Linux

- **“Show in folder” from the browser** no longer goes to another file manager. If Dolphin was open while Explorer3000 was restarting, it took these requests over and kept them until it was closed. Now the new process takes them straight from the old one. If another program still receives them, a notification and Program settings tell you which one.
- Explorer3000 that has just been set as the default file manager starts on “Show in folder” right away. Before, if it was closed, this worked only after you signed in again.
- **The program you open a file in comes to the front again (KDE Plasma)**, also when its window has a different name than the program itself. Obsidian has been like that since version 1.16.
- If you go back to Explorer3000 right after opening a file, the window of the other program no longer covers it.
- **A disk used by another program:** clicking a disk that is being copied or checked tells you which program is using it and asks whether to mount it anyway. Before, the program waited without a word. When mounting is slow, the status bar says so.
- The analyst view no longer writes hundreds of needless entries to the system log.

## Themes

- The Christmas theme has a winter landscape in the window background.
- A theme can have its own background picture, with its layout and dimming. It is stored in the same `.e3ktheme` file, so it also works after you send the theme to someone. When exporting, you can include the picture you have in the window background.
- “Import…” and “Export…” are right below the theme list in Program settings.
- You choose the window background from a list: from the theme, your own picture, or no picture.
- Your own and imported themes are kept in the `themes` folder next to the settings. A file you put there by hand also appears on the list. Your own themes from 2.0.0 move there by themselves on the first start, and if you go back to 2.0.0 they will not be on the list.
