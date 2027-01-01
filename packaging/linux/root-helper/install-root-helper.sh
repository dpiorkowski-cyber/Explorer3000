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
ME="sudo bash $HERE/install-root-helper.sh"
# stop <co się stało> [co zrobić]: nic nie zostało zmienione, bo wszystkie sprawdzenia są przed instalacją.
stop() { printf 'BŁĄD: %s\n' "$1" >&2; [[ -z "${2:-}" ]] || printf 'Co zrobić: %s\n' "$2" >&2; echo "Nic nie zostało zmienione." >&2; exit 1; }
HELPER=/usr/lib/explorer3000/explorer3000-root-helper
POLICY=/usr/share/polkit-1/actions/org.explorer3000.root-helper.policy
CONF=/etc/explorer3000/root-helper.conf
RULE=/etc/polkit-1/rules.d/49-explorer3000-root-helper.rules

R=""
if [[ $EUID -ne 0 ]]; then
  # Testy (tylko bez roota): wszystko pod E3K_INSTALL_TEST_ROOT, bez zmiany właścicieli.
  [[ -n "${E3K_INSTALL_TEST_ROOT:-}" ]] || stop "Ten skrypt zapisuje pliki systemowe i potrzebuje praw administratora." "to samo polecenie z sudo na początku, np. $ME --user $(id -un) --source / --target <folder na kopie>"
  R="$E3K_INSTALL_TEST_ROOT"
  chown() { :; }
  install() {
    local a=()
    while [[ $# -gt 0 ]]; do case "$1" in -o|-g) shift 2 ;; *) a+=("$1"); shift ;; esac; done
    command install "${a[@]}"
  }
fi
HELPER="$R$HELPER" POLICY="$R$POLICY" CONF="$R$CONF" RULE="$R$RULE"

if [[ "${1:-}" == "--uninstall" ]]; then
  rm -f -- "$HELPER" "$POLICY" "$RULE" "$CONF"
  rmdir --ignore-fail-on-non-empty "${HELPER%/*}" "${CONF%/*}" 2>/dev/null || true
  echo "Gotowe. Usunięto pomocnika migawek razem z jego uprawnieniami. Migawki i kopie zostają na dyskach."
  exit 0
fi

USER_NAME=""
SOURCES=()
TARGETS=()
LATER=() # foldery na dysku, którego teraz nie ma
while [[ $# -gt 0 ]]; do
  case "$1" in --user|--source|--target) [[ $# -ge 2 ]] || stop "Po $1 brakuje wartości." "np. $ME --user <login> --source / --target <folder na kopie>" ;; esac
  case "$1" in
    --user) USER_NAME="$2"; shift 2 ;;
    --source) SOURCES+=("$2"); shift 2 ;;
    --target) TARGETS+=("$2"); shift 2 ;;
    *) stop "Nieznany argument: $1" "$ME --user <login> --source / --target <folder na kopie> albo $ME --uninstall" ;;
  esac
done
[[ ${#SOURCES[@]} -gt 0 ]] || stop "Nie wiadomo, z czego robić migawki." "dopisz --source / (system) albo --source /home (foldery użytkowników)"

# Ścieżka trafia do pliku konfiguracji po wierszu: nowa linia, spacja na brzegu i „ #” zmieniłyby ją w inną.
for p in "${SOURCES[@]}" "${TARGETS[@]}"; do
  if [[ "$p" == *$'\n'* || "$p" == *$'\r'* || "$p" == [[:space:]]* || "$p" == *[[:space:]] || "$p" == *[[:space:]]\#* ]]; then
    stop "Ścieżka ze znakiem nowej linii, spacją na początku lub końcu albo „ #” nie może trafić do konfiguracji: $p" "zmień nazwę tego folderu albo wybierz inny"
  fi
done

for s in "${SOURCES[@]}"; do
  [[ "$s" == /* ]] || stop "--source musi zaczynać się od /: $s" "podaj pełną ścieżkę, np. /home"
  btrfs subvolume show -- "$s" >/dev/null 2>&1 || stop "To nie jest podwolumen btrfs, więc nie da się z niego zrobić migawki: $s" "listę podwolumenów pokaże: sudo btrfs subvolume list /"
  [[ "$(stat -c %u -- "$s")" == 0 ]] || stop "--source musi należeć do administratora (root): $s" "wybierz / albo /home"
done
for t in "${TARGETS[@]}"; do
  [[ "$t" == /* && "$t" != / ]] || stop "--target musi być pełną ścieżką do osobnego folderu: $t" "podaj np. /run/media/<login>/KOPIA/btrfs"
  if [[ -d "$t" ]]; then
    # Instalator oddaje ten folder rootowi, więc tylko osobny folder na kopie: nie dowiązanie, na btrfs, a jeśli
    # należy do użytkownika - pusty (inaczej przejęlibyśmy np. katalog domowy albo Dokumenty).
    [[ "$(realpath -e -- "$t")" == "${t%/}" ]] || stop "--target nie może prowadzić przez dowiązanie symboliczne: $t" "podaj prawdziwe miejsce: $(realpath -e -- "$t")"
    [[ "$(stat -f -c %T -- "$t")" == btrfs ]] || stop "Migawki da się zapisać tylko na dysku btrfs, a tu jest inny system plików: $t" "wybierz folder na dysku sformatowanym jako btrfs"
    if [[ "$(stat -c %u -- "$t")" != 0 && -n "$(ls -A -- "$t")" ]]; then
      stop "Folder na kopie nie jest pusty, a należy do użytkownika: $t" "podaj osobny, pusty folder. Skrypt oddaje go administratorowi (root), więc nie może to być folder z Twoimi plikami"
    fi
  else
    LATER+=("$t")
  fi
done
if [[ -n "$USER_NAME" ]]; then
  [[ "$USER_NAME" =~ ^[a-z_][a-z0-9_-]*\$?$ ]] && id -u -- "$USER_NAME" >/dev/null 2>&1 || stop "Na tym komputerze nie ma użytkownika: $USER_NAME" "swój login pokaże: id -un"
fi

echo "1/3 Pomocnik migawek i jego uprawnienie w systemie"
install -D -o root -g root -m 0755 "$HERE/explorer3000-root-helper" "$HELPER"
install -D -o root -g root -m 0644 "$HERE/org.explorer3000.root-helper.policy" "$POLICY"
# Dopiero po sprawdzeniu wszystkich argumentów. Pomocnik działa tylko w folderach roota, których nikt inny nie może
# zmieniać (inaczej podmiana wpisu na dowiązanie mogłaby skierować usuwanie migawek gdzie indziej).
for t in "${TARGETS[@]}"; do
  [[ -d "$t" ]] || continue
  if [[ "$(stat -c %u -- "$t")" == 0 ]]; then chmod go-w -- "$t"; else chown root:root -- "$t"; chmod 0755 -- "$t"; fi
done
echo "2/3 Dozwolone miejsca: $CONF"
install -d -o root -g root -m 0755 "${CONF%/*}"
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

echo "3/3 Pytanie o hasło"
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
else
  rm -f -- "$RULE" # reguła bez hasła z poprzedniej instalacji (z --user) nie może zostać po cichu
fi

echo
echo "Gotowe. Pomocnik migawek jest zainstalowany."
for s in "${SOURCES[@]}"; do echo "  Migawki wolno robić z: $s"; done
for t in "${TARGETS[@]}"; do echo "  Kopie wolno zapisywać w: $t"; done
if [[ -n "$USER_NAME" ]]; then echo "  Hasło: bez pytania dla użytkownika $USER_NAME, także z harmonogramu"
else echo "  Hasło: system zapyta o hasło administratora przy każdej operacji"; fi
for t in "${LATER[@]}"; do
  echo "  Zostało: tego folderu teraz nie ma (dysk odłączony?). Podłącz dysk i utwórz go: sudo install -d -o root -g root -m 0755 '$t'"
done
echo "Cofnięcie: $ME --uninstall"
