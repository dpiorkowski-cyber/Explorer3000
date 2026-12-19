#!/usr/bin/env bash
# Buduje Explorer3000 na Linuxa: archiwum tar.gz, pakiety .deb i .rpm oraz PKGBUILD dla AUR.
# Użycie: packaging/linux/build-linux.sh 1.5.0   (wersja testowa: 1.5.0-experimental.1)
set -euo pipefail

VERSION="${1:-1.5.0}"
# dpkg: „-” rozdziela wersję i rewizję Debiana (1.2.0-experimental.1 byłoby NOWSZE od 1.2.0).
# „~” sortuje przed wszystkim, więc 1.2.0~experimental.1 < 1.2.0 - wydanie pełne zastąpi testowe.
DEB_VERSION="${VERSION//-/\~}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/dist"
WORK="$ROOT/obj/linux-package"
rm -rf "$WORK"
mkdir -p "$OUT" "$WORK"

echo "==> Publikacja (linux-x64, self-contained, jeden plik)"
dotnet publish "$ROOT/src/Explorer3000.Linux/Explorer3000.Linux.csproj" -c Release -r linux-x64 \
  --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:Version="$VERSION" -o "$WORK/explorer3000"

cp "$ROOT/packaging/linux/explorer3000.desktop" "$WORK/explorer3000/"
cp "$ROOT/LICENSE" "$WORK/explorer3000/"
# Okno otwierania i zapisu (xdg-desktop-portal): pliki dla pakietów i opis dla wersji tar.gz.
cp -r "$ROOT/packaging/linux/portal" "$WORK/explorer3000/portal"
# Pomocnik migawek btrfs (D33): tylko pliki - instaluje go świadomie właściciel (sudo bash root-helper/install-root-helper.sh).
cp -r "$ROOT/packaging/linux/root-helper" "$WORK/explorer3000/root-helper"
rm -f "$WORK/explorer3000/"*.pdb

echo "==> Archiwum tar.gz"
TARBALL="Explorer3000-$VERSION-linux-x64.tar.gz"
tar -C "$WORK" -czf "$OUT/$TARBALL" explorer3000

echo "==> Pakiet .deb"
DEB="$WORK/deb"
mkdir -p "$DEB/DEBIAN" "$DEB/opt" "$DEB/usr/bin" "$DEB/usr/share/applications" \
         "$DEB/usr/share/icons/hicolor/512x512/apps" "$DEB/usr/share/doc/explorer3000"
cp -r "$WORK/explorer3000" "$DEB/opt/explorer3000"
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
Depends: libc6, libfontconfig1, libx11-6, libice6, libsm6, libgnutls30, libsecret-tools, libicu74 | libicu72 | libicu70 | libicu67 | libicu66
Recommends: xdg-utils, plocate, libxtst6
Suggests: samba
Homepage: https://github.com/dpiorkowski-cyber/Explorer3000
Description: File explorer with workspaces and multiple panes (English and Polish)
 Workspaces in a tab bar, 12 pane layouts, a sidebar with pinned folders,
 trash with undo, search (also plocate), sync jobs, SFTP/FTP/FTPS hosts
 and an analyst view: hashes, entropy, file origin from xattr.
CONTROL

cat > "$DEB/DEBIAN/postinst" <<'POSTINST'
#!/bin/sh
set -e
update-desktop-database -q /usr/share/applications 2>/dev/null || true
gtk-update-icon-cache -q /usr/share/icons/hicolor 2>/dev/null || true
POSTINST
cat > "$DEB/DEBIAN/postrm" <<'POSTRM'
#!/bin/sh
set -e
update-desktop-database -q /usr/share/applications 2>/dev/null || true
gtk-update-icon-cache -q /usr/share/icons/hicolor 2>/dev/null || true
POSTRM
chmod 755 "$DEB/DEBIAN/postinst" "$DEB/DEBIAN/postrm"
dpkg-deb --root-owner-group --build "$DEB" "$OUT/explorer3000_${VERSION}_amd64.deb"

if command -v rpmbuild >/dev/null 2>&1; then
  echo "==> Pakiet .rpm"
  "$ROOT/packaging/rpm/build-rpm.sh" "$VERSION" "$OUT/$TARBALL" "$OUT" rpm
else
  echo "==> Brak rpmbuild - bez pakietu .rpm (Ubuntu / Mint: sudo apt install rpm)"
fi

if [[ "$VERSION" == *-* ]]; then
  # Wersje testowe nie idą do AUR (pkgver nie może mieć „-”, a AUR dostaje tylko wydania pełne).
  echo "==> Wersja testowa $VERSION: bez PKGBUILD dla AUR"
  ls -la "$OUT"
  exit 0
fi

echo "==> PKGBUILD dla AUR (explorer3000-bin)"
SHA=$(sha256sum "$OUT/$TARBALL" | cut -d' ' -f1)
mkdir -p "$OUT/aur"
sed -e "s/@VERSION@/$VERSION/g" -e "s/@SHA256@/$SHA/g" "$ROOT/packaging/aur/PKGBUILD.in" > "$OUT/aur/PKGBUILD"
sed -e "s/@VERSION@/$VERSION/g" -e "s/@SHA256@/$SHA/g" "$ROOT/packaging/aur/SRCINFO.in" > "$OUT/aur/.SRCINFO"
tar -C "$OUT" -czf "$OUT/explorer3000-bin-aur-$VERSION.tar.gz" aur

echo "==> Gotowe:"
ls -la "$OUT"
