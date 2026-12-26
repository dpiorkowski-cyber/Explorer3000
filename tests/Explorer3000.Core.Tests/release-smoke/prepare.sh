#!/usr/bin/env bash
# Kontener do testu wydania: wirtualny ekran (Xvfb), xwininfo, magistrala D-Bus i zwykły użytkownik „e3k”.
# Wykrywa menedżer pakietów (apt, dnf, zypper, pacman). Wywołuje ReleaseSmokeTests.
set -euo pipefail
if command -v apt-get >/dev/null; then
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq >/dev/null
  apt-get install -y -qq xvfb xauth x11-utils dbus passwd >/dev/null
elif command -v dnf >/dev/null; then
  # Ścieżki zamiast nazw pakietów: Fedora i RHEL / AlmaLinux dzielą te programy na różne pakiety.
  dnf install -y -q /usr/bin/Xvfb /usr/bin/xvfb-run /usr/bin/xwininfo /usr/bin/xauth /usr/bin/dbus-run-session /usr/sbin/useradd /usr/bin/su >/dev/null
elif command -v zypper >/dev/null; then
  # Główny serwer plików zamiast luster wybieranych przy każdym pliku (powód i Leap: ZypperSetup.cs).
  for f in /etc/zypp/repos.d/*.repo /usr/share/zypp/local/service/*/repo/*repoindex.xml; do
    if [ -f "$f" ]; then
      sed -i -E 's#https?://(download|cdn)[.]opensuse[.]org#https://downloadcontentcdn.opensuse.org#g' "$f"
    fi
  done
  zypper -q mr -d repo-update >/dev/null 2>&1 || true
  # zypper nie instaluje po ścieżce pliku; dbus-run-session jest w dbus-1-daemon (nie w dbus-1).
  # 106: pominięte repozytorium z błędnymi metadanymi, pakiety zainstalowane. Inny błąd serwera: kolejna próba.
  for _ in 1 2 3 4 5; do
    rc=0
    zypper -q --non-interactive install xvfb-run xwininfo xauth dbus-1-daemon shadow util-linux >/dev/null || rc=$?
    case $rc in 0|106) break ;; esac
    sleep 10
  done
  case $rc in 0|106) ;; *) exit "$rc" ;; esac
elif command -v pacman >/dev/null; then
  pacman -Sy --noconfirm --needed -q xorg-server-xvfb xorg-xwininfo xorg-xauth dbus >/dev/null
fi
id e3k >/dev/null 2>&1 || useradd -m e3k
