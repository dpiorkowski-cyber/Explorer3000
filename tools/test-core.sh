#!/usr/bin/env bash
# Pełne testy Core: jedna kompilacja, potem niezależne części naraz (szybciej niż jeden przebieg, te same testy).
# Użycie: tools/test-core.sh            - wszystko
#         tools/test-core.sh Archives   - tylko klasy / testy z tym tekstem w nazwie
# Blokada: jeden przebieg na raz na komputerze (testy używają portów, maszyn virsh i sshd) - kolejny czeka.
set -uo pipefail
cd "$(dirname "$0")/.."
[ -x "$HOME/.dotnet/dotnet" ] && export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
proj=tests/Explorer3000.Core.Tests
logs=$(mktemp -d); trap 'rm -rf "$logs"' EXIT

dotnet build "$proj" --nologo -v q -clp:ErrorsOnly || exit 1
exec 9>"${XDG_RUNTIME_DIR:-/tmp}/explorer3000-testy.lock"; flock 9

n=FullyQualifiedName
if [ $# -gt 0 ]; then parts=("$n~$1")
else
  # Osobno najwolniejsze testy (każdy na wolnych portach i własnych nazwach, więc mogą iść naraz).
  # Ostatnia część = wszystko, czego nie ma w poprzednich: nowe testy trafiają tam same.
  slow=(Real_restic Real_libvirt AppBackupRealTests AuditRandomTransfer UpdatesPacman RecoveredShareLinks Tv_code_login "RecoveredHosts|SftpLogin|RecoveredSshKeys")
  parts=(); rest=
  for s in "${slow[@]}"; do
    parts+=("$n~${s//|/|$n~}")
    rest+="&$n!~${s//|/"&$n!~"}" # cudzysłów: gołe & w podmianie = dopasowany tekst (bash 5.2)
  done
  parts+=("${rest#&}")
fi
pids=()
for i in "${!parts[@]}"; do
  dotnet test "$proj" --no-build --nologo --filter "${parts[$i]}" >"$logs/$i" 2>&1 9>&- & pids+=($!)
done
dotnet test "$proj" --no-build --nologo --list-tests >"$logs/lista" 2>&1 9>&- & list=$!
bad=0
for i in "${!pids[@]}"; do
  if wait "${pids[$i]}" && grep -q '^Passed!' "$logs/$i"; then grep '^Passed!' "$logs/$i"
  else
    bad=1; echo "BŁĄD w części: ${parts[$i]}"; grep -v 'warning' "$logs/$i" | tail -60
    echo "Nieudane testy:"; grep -P '^  Failed ' "$logs/$i" | sort -u # wszystkie, także spoza końcówki wyżej
  fi
done
wait "$list"
total=$(cat "$logs"/[0-9]* | grep -oP '^(Passed|Failed)!.*Total: *\K\d+' | awk '{s+=$1} END {print s+0}')
all=$(grep -c '^    ' "$logs/lista")
echo "Razem uruchomione: $total z $all"
# Części mają dać dokładnie pełną listę: ani testu mniej (dziura w filtrach), ani dwa razy.
[ $# -gt 0 ] || [ "$total" -eq "$all" ] || { echo "BŁĄD: części nie pokrywają pełnej listy testów"; bad=1; }
exit $bad
