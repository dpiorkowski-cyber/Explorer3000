#!/usr/bin/env bash
# Długie szukanie audytu (losowe przypadki przez zadany czas, różne błędy zapisywane do plików).
# Użycie: tests/Explorer3000.Core.Tests/Audit/szukaj.sh <filtr> [sekundy=300] [pierwsze ziarno=losowe] [folder wyników]
#   np.   tests/Explorer3000.Core.Tests/Audit/szukaj.sh AuditTransfer 600 2000000000
# - <filtr> = tekst z nazwy klasy / testu (jak w tools/test-core.sh); każdy pasujący test szuka przez podany czas.
# - Uruchamia kopię zbudowanych testów, więc następna kompilacja jej nie psuje i nie trzyma blokady test-core.sh.
# - Najwyżej 3 szukania naraz na komputerze (wspólne rdzenie): czwarte czeka na wolne miejsce. Priorytet nice 15.
# - Wyniki: <folder wyników>/<obszar>-<niezmiennik>-<ziarno>.txt (zmniejszony przypadek i ślad) oraz
#   <obszar>-<pierwsze ziarno>.stats (liczba przebiegów). Domyślnie bin/audyt/wyniki (poza gitem).
# - E3K_AUDIT_ALL=1 w środowisku: generatory nie omijają znanych, nienaprawionych znalezisk.
set -uo pipefail
cd "$(dirname "$0")/../../.."
filter=${1:?podaj filtr, np. AuditTransfer}
seconds=${2:-300}
seed=${3:-$(( (RANDOM * 32768 + RANDOM) * 1000 + 1000000000 ))}
out=${4:-bin/audyt/wyniki}
[ -x "$HOME/.dotnet/dotnet" ] && export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
proj=tests/Explorer3000.Core.Tests
mkdir -p "$out"; out=$(realpath "$out")
if [ -z "${E3K_AUDIT_NOBUILD:-}" ]; then dotnet build "$proj" --nologo -v q -clp:ErrorsOnly >/dev/null || { echo "kompilacja nie przeszła"; exit 1; }; fi
run=bin/audyt/run-$$-$seed
rm -rf "$run"; mkdir -p "$run"
cp -r "$proj/bin/Debug/net10.0/." "$run/"
trap 'rm -rf "$run"' EXIT

lockdir=${XDG_RUNTIME_DIR:-/tmp}
while :; do
  for i in 1 2 3; do
    exec 8>"$lockdir/explorer3000-audyt-szukanie-$i.lock"
    if flock -n 8; then break 2; fi
    exec 8>&-
  done
  sleep 3
done

echo "szukanie: filtr=$filter sekundy=$seconds ziarno=$seed wyniki=$out"
# E3K_AUDIT_CASEFOLD=1: drugim „dyskiem” jest folder bez rozróżniania wielkości liter (tmpfs w prywatnej przestrzeni
# nazw, bez roota - jak tools/test-fs.sh).
wrap=()
if [ "${E3K_AUDIT_CASEFOLD:-}" = 1 ]; then
  fold=$(mktemp -d)
  trap 'rm -rf "$run"; rmdir "$fold"' EXIT
  wrap=(unshare -Urm sh -c 'mount -t tmpfs -o casefold,size=256m tmpfs "$0" && mkdir "$0/d" && chattr +F "$0/d" && u=$1 g=$2 && shift 2 && E3K_AUDIT_FS2="$0/d" exec unshare -U --map-user="$u" --map-group="$g" "$@"' "$fold" "$(id -u)" "$(id -g)")
fi
E3K_AUDIT_SECONDS=$seconds E3K_AUDIT_SEED=$seed E3K_AUDIT_OUT=$out \
  "${wrap[@]}" nice -n 15 dotnet test "$run/Explorer3000.Core.Tests.dll" --nologo --filter "FullyQualifiedName~$filter" 8>&- 2>&1 \
  | grep -E '^(Passed|Failed)!|AUDYT|ziarno:|najmniejszy przypadek|liczba porażek' | cut -c1-300
echo "statystyki:"; cat "$out"/*-"$seed".stats 2>/dev/null
