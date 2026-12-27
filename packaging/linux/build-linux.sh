#!/usr/bin/env bash
# Buduje Explorer3000 na Linuxa: archiwum tar.gz, pakiety .deb i .rpm oraz PKGBUILD dla AUR.
# Użycie: packaging/linux/build-linux.sh 2.0.0   (wersja testowa: 2.0.0-experimental.1)
set -euo pipefail

VERSION="${1:-2.0.0}"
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
# Komunikat po aktualizacji pakietu, gdy program jest otwarty (wołają go skrypty deb i rpm oraz hook pacmana).
install -m755 "$ROOT/packaging/linux/after-update.sh" "$WORK/explorer3000/after-update.sh"
rm -f "$WORK/explorer3000/"*.pdb

echo "==> Archiwum tar.gz"
TARBALL="Explorer3000-$VERSION-linux-x64.tar.gz"
tar -C "$WORK" -czf "$OUT/$TARBALL" explorer3000

echo "==> Pakiet .deb"
"$ROOT/packaging/linux/build-deb.sh" "$VERSION" "$WORK/explorer3000" "$OUT"

if command -v rpmbuild >/dev/null 2>&1; then
  echo "==> Pakiet .rpm"
  "$ROOT/packaging/rpm/build-rpm.sh" "$VERSION" "$OUT/$TARBALL" "$OUT" rpm
else
  echo "==> Brak rpmbuild - bez pakietu .rpm (Ubuntu / Mint: sudo apt install rpm)"
fi

# PKGBUILD (explorer3000-bin) dla każdego wydania: pełne trafiają też do AUR (publish-repos.yml), testowe tylko do
# Releases - ręczna instalacja na Archu: rozpakować, makepkg -si. pkgver bez „-” jak PacmanPackage.PkgVer:
# 1.5.0-experimental.4 → 1.5.0experimental.4 (vercmp: starsza od 1.5.0, nowsza od 1.4.0).
echo "==> PKGBUILD (explorer3000-bin)"
PKGVER="${VERSION/-experimental./experimental.}"
SHA=$(sha256sum "$OUT/$TARBALL" | cut -d' ' -f1)
mkdir -p "$OUT/aur"
sed -e "s/@VERSION@/$PKGVER/g" -e "s/@RELEASE@/$VERSION/g" -e "s/@SHA256@/$SHA/g" "$ROOT/packaging/aur/PKGBUILD.in" > "$OUT/aur/PKGBUILD"
sed -e "s/@VERSION@/$PKGVER/g" -e "s/@RELEASE@/$VERSION/g" -e "s/@SHA256@/$SHA/g" "$ROOT/packaging/aur/SRCINFO.in" > "$OUT/aur/.SRCINFO"
tar -C "$OUT" -czf "$OUT/explorer3000-bin-aur-$VERSION.tar.gz" aur

echo "==> Gotowe:"
ls -la "$OUT"
