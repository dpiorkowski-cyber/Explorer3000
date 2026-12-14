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
