#!/usr/bin/env bash
# Testy wymagające szczególnego dysku: bez rozróżniania wielkości liter (jak exFAT / NTFS / CIFS), prawie pełnego,
# podłączonego w środku innego folderu (jak ~/Serwery/nas) oraz bez dodatkowych atrybutów (ramfs).
# tmpfs w prywatnej przestrzeni nazw - bez roota (casefold: Linux 6.13+). Bez tego skryptu te testy nic nie robią.
# Użycie: tools/test-fs.sh            - testy z E3K_CASEFOLD_DIR, E3K_SMALLFS_DIR, E3K_MOUNTED_DIR i E3K_NOXATTR_DIR
set -euo pipefail
cd "$(dirname "$0")/.."
[ -x "$HOME/.dotnet/dotnet" ] && export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
proj=tests/Explorer3000.Core.Tests
dotnet build "$proj" --nologo -v q -clp:ErrorsOnly
mnt=$(mktemp -d)
log=$(mktemp)
trap 'rm -f "$log"; rmdir "$mnt/casefold" "$mnt/small" "$mnt/tree" "$mnt/ramfs" "$mnt"' EXIT
mkdir "$mnt/casefold" "$mnt/small" "$mnt/tree" "$mnt/ramfs"
unshare -Urm sh -c '
  mount -t tmpfs -o casefold,size=64m tmpfs "$1/casefold" && mkdir "$1/casefold/d" && chattr +F "$1/casefold/d" &&
  mount -t tmpfs -o size=2m tmpfs "$1/small" &&
  mount -t tmpfs -o size=16m tmpfs "$1/tree" && mkdir -p "$1/tree/Serwery/nas" "$1/tree/Serwery 2" &&
  mount -t tmpfs -o size=16m tmpfs "$1/tree/Serwery/nas" &&
  mount -t ramfs ramfs "$1/ramfs" &&
  E3K_CASEFOLD_DIR="$1/casefold/d" E3K_SMALLFS_DIR="$1/small" E3K_MOUNTED_DIR="$1/tree" E3K_NOXATTR_DIR="$1/ramfs" exec dotnet test "$2" --no-build --nologo \
    --filter "FullyQualifiedName~case_insensitive|FullyQualifiedName~full_disk|FullyQualifiedName~mounted_disk|FullyQualifiedName~Disk_without_attributes"
' sh "$mnt" "$proj" | tee "$log"
# Filtr, który nic nie znalazł (np. zmienione nazwy testów), kończy dotnet test kodem 0.
grep -q '^Passed!' "$log" || { echo "BŁĄD: nie uruchomił się żaden test"; exit 1; }
