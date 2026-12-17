#!/usr/bin/env bash
# Pakiet RPM z archiwum tar.gz wydania: binarny .rpm (do Releases) i/lub źródłowy .src.rpm (dla Fedora COPR).
# Użycie: packaging/rpm/build-rpm.sh <wersja> <Explorer3000-<wersja>-linux-x64.tar.gz> <folder wyjściowy> [rpm|srpm|all]
# Wymaga rpmbuild (Ubuntu / Mint: sudo apt install rpm).
set -euo pipefail

VERSION="$1"
TARBALL="$2"
OUT="$3"
MODE="${4:-rpm}"
# Jak w .deb: „~” sortuje przed wszystkim, więc 1.3.0~experimental.1 < 1.3.0 (RPM nie dopuszcza „-” w Version).
RPM_VERSION="${VERSION//-/\~}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"

case "$MODE" in
  rpm) FLAG=-bb ;;
  srpm) FLAG=-bs ;;
  all) FLAG=-ba ;;
  *) echo "Nieznany tryb: $MODE (rpm, srpm albo all)" >&2; exit 2 ;;
esac

TOP="$(mktemp -d)"
trap 'rm -rf "$TOP"' EXIT
mkdir -p "$TOP/SOURCES" "$TOP/SPECS" "$OUT"
cp "$TARBALL" "$TOP/SOURCES/Explorer3000-$VERSION-linux-x64.tar.gz"
sed -e "s/@VERSION@/$VERSION/g" -e "s/@RPM_VERSION@/$RPM_VERSION/g" -e "s/@DATE@/$(LC_ALL=C date -u '+%a %b %d %Y')/g" \
  "$ROOT/packaging/rpm/explorer3000.spec.in" > "$TOP/SPECS/explorer3000.spec"

rpmbuild --define "_topdir $TOP" "$FLAG" "$TOP/SPECS/explorer3000.spec"

# Nazwy jak przy .deb: z wersją taga (z „-”), bo „~” w nazwie pliku źle wygląda w Releases.
for f in "$TOP"/RPMS/x86_64/*.rpm; do
  [ -e "$f" ] && cp "$f" "$OUT/explorer3000-$VERSION-1.x86_64.rpm"
done
for f in "$TOP"/SRPMS/*.src.rpm; do
  [ -e "$f" ] && cp "$f" "$OUT/explorer3000-$VERSION-1.src.rpm"
done
ls -la "$OUT"/explorer3000-"$VERSION"-1.*rpm
