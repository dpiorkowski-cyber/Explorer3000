#!/bin/sh
# Po aktualizacji pakietu (deb, rpm, pacman): program otwarty wcześniej działa dalej ze starego pliku, a .NET dociąga
# z niego kolejne części dopiero przy użyciu, więc przeciąganie czy kopiowanie zaczyna zawodzić. Tylko komunikat:
# zamknięcie programu stąd mogłoby przerwać kopiowanie albo synchronizację.
for exe in /proc/[0-9]*/exe; do
  [ "$(readlink "$exe" 2>/dev/null)" = "/opt/explorer3000/explorer3000 (deleted)" ] || continue
  case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in
    pl*) echo "Explorer3000 jest otwarty w starej wersji i część funkcji przestanie w nim działać. Gdy nic nie kopiuje, zamknij go i otwórz ponownie." ;;
    *) echo "Explorer3000 is still running the old version and some of its features will stop working. When it is not copying anything, close it and open it again." ;;
  esac
  break
done
exit 0
