#!/usr/bin/env bash
# Uruchamia zainstalowany program jako użytkownik e3k na wirtualnym ekranie i czeka na główne okno „Explorer3000”.
# Wypisuje WINDOW-OK albo WINDOW-MISSING z końcem dziennika programu. Wywołuje ReleaseSmokeTests (po prepare.sh).
set -uo pipefail
EXE="${1:-/usr/bin/explorer3000}"
cat > /tmp/e3k-inner.sh <<INNER
"$EXE" >/tmp/e3k.log 2>&1 &
pid=\$!
for i in \$(seq 90); do
  if xwininfo -root -tree 2>/dev/null | grep -q '"Explorer3000":'; then echo WINDOW-OK; kill \$pid; exit 0; fi
  kill -0 \$pid 2>/dev/null || break
  sleep 0.5
done
echo WINDOW-MISSING; tail -30 /tmp/e3k.log; kill \$pid 2>/dev/null; exit 1
INNER
chmod 755 /tmp/e3k-inner.sh
su e3k -s /bin/bash -c 'cd ~ && dbus-run-session -- xvfb-run -a -s "-screen 0 1600x1000x24" /tmp/e3k-inner.sh'
