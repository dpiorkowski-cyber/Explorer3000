#!/usr/bin/env bash
# Pakiet .deb z gotowego folderu programu (układ archiwum tar.gz: explorer3000/ z programem, LICENSE, .desktop, portal/).
# Użycie: packaging/linux/build-deb.sh <wersja> <folder explorer3000> <folder wyjściowy>
# Wywołuje go build-linux.sh; testy budują nim pakiet w kontenerze Debiana (UpdatesRootInstallTests).
set -euo pipefail

VERSION="$1"
APP="$2"
OUT="$3"
# dpkg: „-” rozdziela wersję i rewizję Debiana (1.2.0-experimental.1 byłoby NOWSZE od 1.2.0).
# „~” sortuje przed wszystkim, więc 1.2.0~experimental.1 < 1.2.0 - wydanie pełne zastąpi testowe.
DEB_VERSION="${VERSION//-/\~}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
DEB="$WORK/deb"
mkdir -p "$DEB/DEBIAN" "$DEB/opt" "$DEB/usr/bin" "$DEB/usr/share/applications" \
         "$DEB/usr/share/icons/hicolor/512x512/apps" "$DEB/usr/share/doc/explorer3000" "$OUT"
cp -r "$APP" "$DEB/opt/explorer3000"
ln -s /opt/explorer3000/explorer3000 "$DEB/usr/bin/explorer3000"
cp "$ROOT/packaging/linux/explorer3000.desktop" "$DEB/usr/share/applications/"
cp "$ROOT/Assets/icon-512.png" "$DEB/usr/share/icons/hicolor/512x512/apps/explorer3000.png"
cp "$ROOT/LICENSE" "$DEB/usr/share/doc/explorer3000/copyright"
# Backend FileChooser: bez wpisu w portals.conf nic nie robi (włącza go użytkownik w ustawieniach).
install -Dm644 "$ROOT/packaging/linux/portal/explorer3000.portal" "$DEB/usr/share/xdg-desktop-portal/portals/explorer3000.portal"
install -Dm644 "$ROOT/packaging/linux/portal/org.freedesktop.impl.portal.desktop.explorer3000.service" "$DEB/usr/share/dbus-1/services/org.freedesktop.impl.portal.desktop.explorer3000.service"
SIZE_KB=$(du -sk "$DEB" | cut -f1)

cat > "$DEB/DEBIAN/control" <<CONTROL
Package: explorer3000
Version: $DEB_VERSION
Section: utils
Priority: optional
Architecture: amd64
Maintainer: dpiorkowski-cyber <dpiorkowski-cyber@users.noreply.github.com>
Installed-Size: $SIZE_KB
Depends: @DEPENDS@
Recommends: xdg-utils, plocate, libxtst6, libwayland-client0, libwayland-cursor0, libwayland-egl1, libxkbcommon0, pkexec | policykit-1
Suggests: samba, restic
Homepage: https://github.com/dpiorkowski-cyber/Explorer3000
Description: File explorer with workspaces and multiple panes (English and Polish)
 Workspaces in a tab bar, 12 pane layouts, a sidebar with pinned folders,
 trash with undo, search (also plocate), sync jobs, SFTP/FTP/FTPS hosts
 and an analyst view: hashes, entropy, file origin from xattr.
CONTROL
# libssl: .NET 8 obsługuje OpenSSL 1.1 i 3 - Ubuntu 26.10 ma domyślnie tylko OpenSSL 4 (bez tej zależności program
# się instaluje, ale nie uruchamia: „No usable version of libssl was found”).
DEPENDS="libc6, libfontconfig1, libx11-6, libice6, libsm6, libgnutls30, libsecret-tools, libssl3t64 | libssl3 | libssl1.1, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66"
sed -i "s/@DEPENDS@/$DEPENDS/" "$DEB/DEBIAN/control"

cat > "$DEB/DEBIAN/postinst" <<'POSTINST'
#!/bin/sh
set -e
update-desktop-database -q /usr/share/applications 2>/dev/null || true
gtk-update-icon-cache -q /usr/share/icons/hicolor 2>/dev/null || true
/opt/explorer3000/after-update.sh || true
POSTINST
cat > "$DEB/DEBIAN/postrm" <<'POSTRM'
#!/bin/sh
set -e
update-desktop-database -q /usr/share/applications 2>/dev/null || true
gtk-update-icon-cache -q /usr/share/icons/hicolor 2>/dev/null || true
POSTRM
chmod 755 "$DEB/DEBIAN/postinst" "$DEB/DEBIAN/postrm"
dpkg-deb --root-owner-group --build "$DEB" "$OUT/explorer3000_${VERSION}_amd64.deb"
