Explorer3000 jako okno otwierania i zapisu plików (xdg-desktop-portal)

Włączenie: Explorer3000 → ⚙ → „Okna otwierania i zapisu…” → „Używaj Explorer3000 jako okna
otwierania i zapisu plików”. Program sam zapisze swoje pliki w katalogu domowym
(~/.config/xdg-desktop-portal, ~/.local/share/dbus-1/services) i zaproponuje ponowne
uruchomienie usługi portalu.

Wersja tar.gz: xdg-desktop-portal starszy niż 1.20.1 (np. Linux Mint 22, Ubuntu 24.04)
czyta pliki portalu tylko z /usr/share. Okno ustawień ma wtedy przycisk
„Zainstaluj plik portalu (pkexec)”, który zrobi to samo co:

  sudo install -Dm644 explorer3000.portal /usr/share/xdg-desktop-portal/portals/explorer3000.portal

Plik .service z tego folderu jest dla pakietów (.deb, AUR): wskazuje /usr/bin/explorer3000.
W wersji tar.gz nie jest potrzebny, bo program tworzy własny ze swoją ścieżką.

Wyłączenie: w tym samym oknie albo w terminalu:  explorer3000 --portal-wylacz

----------------------------------------------------------------------

Explorer3000 as the open and save dialog (xdg-desktop-portal)

To turn it on: Explorer3000 → ⚙ → “Open and save dialogs…” → “Use Explorer3000 as the open
and save dialog”. The program writes its own files in your home folder
(~/.config/xdg-desktop-portal, ~/.local/share/dbus-1/services) and offers to restart the
portal service.

tar.gz version: xdg-desktop-portal older than 1.20.1 (e.g. Linux Mint 22, Ubuntu 24.04)
reads portal files only from /usr/share. The settings window then has a button
“Install the portal file (pkexec)”, which does the same as:

  sudo install -Dm644 explorer3000.portal /usr/share/xdg-desktop-portal/portals/explorer3000.portal

The .service file in this folder is for packages (.deb, AUR): it points to /usr/bin/explorer3000.
The tar.gz version does not need it, because the program creates its own with its own path.

To turn it off: in the same window or in a terminal:  explorer3000 --portal-wylacz
