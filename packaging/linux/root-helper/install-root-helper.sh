#!/bin/bash
# Explorer3000 - instalacja pomocnika migawek btrfs (D33). Do przejrzenia przed uruchomieniem.
#
#   sudo bash install-root-helper.sh --user <login> --source / [--source /home] --target /run/media/<login>/KOPIA/btrfs
#   sudo bash install-root-helper.sh --uninstall
#
# Instaluje:
#   /usr/lib/explorer3000/explorer3000-root-helper            pomocnik (root:root 0755)
#   /usr/share/polkit-1/actions/org.explorer3000.root-helper.policy   akcja polkit (domyślnie hasło administratora)
#   /etc/explorer3000/root-helper.conf                         dozwolone źródła i cele (root:root 0644)
#   /etc/polkit-1/rules.d/49-explorer3000-root-helper.rules    (z --user) ta akcja bez hasła tylko dla tego użytkownika,
#                                                              tylko w aktywnej sesji albo z harmonogramu (systemd --user)
# Nic nie jest uruchamiane ani włączane na stałe.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
HELPER=/usr/lib/explorer3000/explorer3000-root-helper
POLICY=/usr/share/polkit-1/actions/org.explorer3000.root-helper.policy
CONF=/etc/explorer3000/root-helper.conf
RULE=/etc/polkit-1/rules.d/49-explorer3000-root-helper.rules

[[ $EUID -eq 0 ]] || { echo "Uruchom przez sudo."; exit 1; }

if [[ "${1:-}" == "--uninstall" ]]; then
  rm -f -- "$HELPER" "$POLICY" "$RULE" "$CONF"
  rmdir --ignore-fail-on-non-empty /usr/lib/explorer3000 /etc/explorer3000 2>/dev/null || true
  echo "Usunięto pomocnika, akcję i regułę polkit. Migawki i kopie zostają na dyskach."
  exit 0
fi

USER_NAME=""
SOURCES=()
TARGETS=()
while [[ $# -gt 0 ]]; do
  case "$1" in
    --user) USER_NAME="$2"; shift 2 ;;
    --source) SOURCES+=("$2"); shift 2 ;;
    --target) TARGETS+=("$2"); shift 2 ;;
    *) echo "Nieznany argument: $1"; exit 1 ;;
  esac
done
[[ ${#SOURCES[@]} -gt 0 ]] || { echo "Podaj co najmniej jedno --source (podwolumen btrfs, np. / albo /home)."; exit 1; }

for s in "${SOURCES[@]}"; do
  [[ "$s" == /* ]] || { echo "Źródło musi być ścieżką bezwzględną: $s"; exit 1; }
  btrfs subvolume show -- "$s" >/dev/null 2>&1 || { echo "To nie jest podwolumen btrfs: $s"; exit 1; }
  [[ "$(stat -c %u -- "$s")" == 0 ]] || { echo "Źródło musi należeć do roota (np. / albo /home): $s"; exit 1; }
done
for t in "${TARGETS[@]}"; do
  [[ "$t" == /* ]] || { echo "Cel musi być ścieżką bezwzględną: $t"; exit 1; }
  if [[ -d "$t" ]]; then
    # Pomocnik działa tylko w folderach roota, których nikt inny nie może zmieniać (inaczej podmiana wpisu na
    # dowiązanie mogłaby skierować usuwanie migawek gdzie indziej).
    chown root:root -- "$t"
    chmod 0755 -- "$t"
  else
    echo "Uwaga: cel $t nie istnieje teraz (dysk odłączony?). Po podłączeniu dysku: sudo install -d -o root -g root -m 0755 '$t'"
  fi
done
if [[ -n "$USER_NAME" ]]; then
  [[ "$USER_NAME" =~ ^[a-z_][a-z0-9_-]*\$?$ ]] && id -u -- "$USER_NAME" >/dev/null 2>&1 || { echo "Nie ma użytkownika: $USER_NAME"; exit 1; }
fi

install -D -o root -g root -m 0755 "$HERE/explorer3000-root-helper" "$HELPER"
install -D -o root -g root -m 0644 "$HERE/org.explorer3000.root-helper.policy" "$POLICY"
install -d -o root -g root -m 0755 /etc/explorer3000
{
  echo "# Explorer3000 - pomocnik migawek btrfs. Zmiany tylko jako root (sudoedit)."
  echo "# source= podwolumen, z którego wolno robić migawki i wysyłać migawki snappera (.snapshots)"
  echo "# target= folder na dysku btrfs, do którego wolno odbierać migawki (btrfs receive)"
  for s in "${SOURCES[@]}"; do echo "source=$s"; done
  for t in "${TARGETS[@]}"; do echo "target=$t"; done
} > "$CONF.new"
chown root:root "$CONF.new"
chmod 0644 "$CONF.new"
mv -f -- "$CONF.new" "$CONF"

if [[ -n "$USER_NAME" ]]; then
  cat > "$RULE.new" <<RULES
// Explorer3000: migawki btrfs bez hasła dla $USER_NAME (także z harmonogramu). Usuń plik, żeby wrócić do pytania o hasło.
polkit.addRule(function(action, subject) {
    if (action.id == "org.explorer3000.root-helper" && subject.user == "$USER_NAME") {
        return polkit.Result.YES;
    }
});
RULES
  chown root:root "$RULE.new"
  chmod 0644 "$RULE.new"
  mv -f -- "$RULE.new" "$RULE"
fi

echo "Zainstalowano. Konfiguracja: $CONF"
cat -- "$CONF"
[[ -n "$USER_NAME" ]] && echo "Reguła bez hasła dla: $USER_NAME ($RULE)" || echo "Bez reguły: przy każdej operacji pytanie o hasło administratora."
