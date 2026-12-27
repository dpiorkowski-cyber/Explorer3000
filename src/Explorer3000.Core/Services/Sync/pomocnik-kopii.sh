#!/usr/bin/env bash
# Pomocnik kopii aplikacji w Podmanie (Explorer3000). Tylko odczyt: nic na tym komputerze nie zapisuje ani nie zmienia
# (wyjątek: bazy SQLite w trybie WAL dostają swoje pliki -wal / -shm, jak przy każdym czytającym programie).
#
#   pomocnik-kopii.sh <polecenie> [argumenty w base64...]     - z programu (lokalnie albo przez zwykłe ssh)
#   pomocnik-kopii.sh --klucz                                 - jedyne polecenie klucza kopii w authorized_keys:
#       restrict,command="/home/konto/.local/lib/explorer3000/pomocnik-kopii.sh --klucz" ssh-ed25519 AAAA...
# W trybie klucza polecenie pochodzi z SSH_ORIGINAL_COMMAND i wolno czytać tylko projekty z listy dozwolonych
# (~/.config/e3k-kopie/dozwolone, jeden w wierszu). Nic od klienta nie trafia do powłoki, a wartości zmiennych
# środowiska kontenerów (są w nich hasła) nigdy nie są wypisywane.
#
# Polecenia: wersja | projekty | wykryj P | zmienne P USŁUGA | bazy P USŁUGA RODZAJ(pg|maria) UŻYTKOWNIK | sqlite-szukaj P
#   | zrzut-pg P USŁUGA BAZA UŻYTKOWNIK | role-pg P USŁUGA UŻYTKOWNIK | zrzut-mariadb P USŁUGA BAZA
#   | role-mariadb P USŁUGA | zrzut-sqlite P RODZAJ(wolumen|bind) NAZWA ŚCIEŻKA
#   | pliki P RODZAJ NAZWA OD [pomijane...] | konfiguracja P [dodatkowe pliki...]
# Kod 64 = odmowa albo błąd pomocnika. Wiersze „e3k-…” na stderr to dane dla programu (liczby wierszy, kod zrzutu).
set -uo pipefail
export LC_ALL=C
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"
L=com.docker.compose
WERSJA=2

blad() { printf 'pomocnik: %s\n' "$*" >&2; exit 64; }

klucz=0
DOZWOLONE=""
if [[ "${1-}" == --klucz ]]; then
  klucz=1
  DOZWOLONE="$HOME/.config/e3k-kopie/dozwolone"
  polecenie="${SSH_ORIGINAL_COMMAND-}"
  [[ "$polecenie" != *[$'\n\r']* ]] || blad "niedozwolone znaki"
  read -r -a surowe <<<"$polecenie"
else
  surowe=("$@")
fi
((${#surowe[@]})) || blad "brak polecenia"
cmd="${surowe[0]}"
[[ "$cmd" =~ ^[a-z-]+$ ]] || blad "nieznane polecenie"
arg=()
for ((i = 1; i < ${#surowe[@]}; i++)); do
  [[ "${surowe[i]}" == = ]] && { arg+=(""); continue; } # pusty argument
  [[ "${surowe[i]}" =~ ^[A-Za-z0-9+/]*={0,2}$ ]] || blad "argument nie jest w base64"
  # Znak „x” na końcu chroni końcowe znaki nowego wiersza, które powłoka by obcięła (i tak są odrzucane).
  v="$(printf '%s' "${surowe[i]}" | base64 -d && printf x)" || blad "argument nie jest w base64"
  v="${v%x}"
  [[ "$v" != *[$'\n\r\t']* ]] || blad "niedozwolony argument"
  arg+=("$v")
done
n=${#arg[@]}

nazwa() { [[ "$1" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]*$ && "$1" != *..* ]] || blad "niedozwolona nazwa: $1"; }
# Nazwa bazy albo roli: dowolne znaki, ale nie opcja (-x) i nie adres połączenia (host=… albo postgresql://…).
baza() { [[ -n "$1" && "$1" != -* && "$1" != *=* && "$1" != *://* ]] || blad "niedozwolona nazwa bazy"; }
# Ścieżka względna bez wychodzenia w górę.
wzgledna() { [[ -n "$1" && "$1" != /* && "$1" != -* && "/$1/" != */../* ]] || blad "niedozwolona ścieżka"; }
ile() { ((n >= $1 && n <= ${2:-$1})) || blad "zła liczba argumentów"; }

dozwolony() {
  nazwa "$1"
  ((klucz)) || return 0
  [[ -f "$DOZWOLONE" ]] && grep -qxF -- "$1" "$DOZWOLONE" || blad "projekt spoza listy dozwolonych"
}
widoczny() { ((klucz == 0)) || { [[ -f "$DOZWOLONE" ]] && grep -qxF -- "$1" "$DOZWOLONE"; }; }

kontenery() { podman ps -a -q --filter "label=$L.project=$1"; }
# Kontener usługi projektu (po etykietach compose), nigdy po nazwie od klienta.
kontener() {
  local c
  nazwa "$2"
  c="$(podman ps -a -q --filter "label=$L.project=$1" --filter "label=$L.service=$2" | head -n 1)"
  [[ -n "$c" ]] || blad "brak kontenera usługi $2"
  printf '%s' "$c"
}
dziala() { [[ "$(podman inspect --format '{{.State.Running}}' "$1")" == true ]] || blad "kontener bazy jest zatrzymany"; }
# Wolumeny projektu: założone przez compose (etykieta) i podłączone do jego kontenerów. Założony ręcznie, przeniesiony
# z innego komputera albo „external” nie ma etykiety tego projektu, a są w nim dane aplikacji. Bez wolumenów bez nazwy
# (64 znaki szesnastkowe, z VOLUME w obrazie): compose zakłada je od nowa pod inną nazwą.
wolumeny() {
  local lista
  lista="$(kontenery "$1")"
  {
    podman volume ls -q --filter "label=$L.project=$1"
    # shellcheck disable=SC2086
    [[ -z "$lista" ]] || podman inspect --format '{{range .Mounts}}{{if eq .Type "volume"}}{{.Name}}{{"\n"}}{{end}}{{end}}' $lista
  } | grep -vxE '([0-9a-f]{64})?' | sort -u
}
etykieta() { podman inspect --format "{{index .Config.Labels \"$L.$2\"}}" "$1"; }

# Katalog na serwerze dla wolumenu albo bind mounta - tylko należący do tego projektu.
katalog() {
  local p="$1" rodzaj="$2" nazwa_="$3" c lista
  case "$rodzaj" in
    wolumen)
      nazwa "$nazwa_"
      lista="$(wolumeny "$p")"
      grep -qxF -- "$nazwa_" <<<"$lista" || blad "wolumen spoza projektu"
      podman volume inspect --format '{{.Mountpoint}}' "$nazwa_" ;;
    bind)
      [[ "$nazwa_" == /* ]] || blad "bind to pełna ścieżka"
      for c in $(kontenery "$p"); do
        # Wynik najpierw w całości: „podman … | grep -q” przy pipefail bywa błędem, choć folder pasuje (grep kończy
        # po pierwszym trafieniu, a podman dostaje SIGPIPE).
        lista="$(podman inspect --format '{{range .Mounts}}{{if eq .Type "bind"}}{{.Source}}{{"\n"}}{{end}}{{end}}' "$c")"
        if grep -qxF -- "$nazwa_" <<<"$lista"; then
          printf '%s' "$nazwa_"
          return 0
        fi
      done
      blad "folder nie jest podłączony do żadnego kontenera projektu" ;;
    *) blad "nieznany rodzaj" ;;
  esac
}

# Hasło root serwera MariaDB / MySQL ze zmiennej, którą kontener już ma (także *_FILE) - zostaje w kontenerze.
HASLO='p="${MARIADB_ROOT_PASSWORD:-${MYSQL_ROOT_PASSWORD:-}}"; f="${MARIADB_ROOT_PASSWORD_FILE:-${MYSQL_ROOT_PASSWORD_FILE:-}}"
[ -z "$p" ] && [ -n "$f" ] && p="$(cat "$f")"
export MYSQL_PWD="$p"
klient="$(command -v mariadb || command -v mysql)"'

[[ "$cmd" == wersja ]] || command -v podman >/dev/null || blad "brak programu podman"

case "$cmd" in
  wersja)
    ile 0
    printf 'e3k-kopie\t%s\t%s\n' "$WERSJA" "$(date +%s)" ;;

  projekty)
    ile 0
    lista="$(podman ps -a -q --filter "label=$L.project")"
    [[ -n "$lista" ]] || exit 0
    # shellcheck disable=SC2086
    podman inspect --format "{{index .Config.Labels \"$L.project\"}}"$'\t'"{{.State.Status}}"$'\t'"{{index .Config.Labels \"$L.project.working_dir\"}}" $lista |
      awk -F'\t' '{ w[$1]++; if ($2 == "running") r[$1]++; d[$1] = $3 } END { for (p in w) printf "%s\t%d\t%d\t%s\n", p, r[p], w[p], d[p] }' |
      sort | while IFS=$'\t' read -r p r w d; do if widoczny "$p"; then printf 'projekt\t%s\t%s\t%s\t%s\n' "$p" "$r" "$w" "$d"; fi; done ;;

  wykryj)
    ile 1; p="${arg[0]}"; dozwolony "$p"
    lista="$(kontenery "$p")"
    [[ -n "$lista" ]] || blad "brak kontenerów projektu $p"
    for c in $lista; do
      podman inspect "$c" --format "kontener"$'\t'"{{index .Config.Labels \"$L.service\"}}"$'\t'"{{.ImageName}}"$'\t'"{{.ImageDigest}}"$'\t'"{{.State.Status}}"$'\t'"{{.Config.User}}"$'\t'"{{index .Config.Labels \"$L.project.working_dir\"}}"$'\t'"{{index .Config.Labels \"$L.project.config_files\"}}"$'\t'"{{range .Mounts}}{{.Type}}"$'\x1f'"{{if eq .Type \"volume\"}}{{.Name}}{{else}}{{.Source}}{{end}}"$'\x1f'"{{.Destination}}"$'\x1e'"{{end}}"$'\t'"{{range .Config.Env}}{{index (split . \"=\") 0}},{{end}}"$'\t'"{{range .Config.Secrets}}{{.Name}},{{end}}" || blad "podman inspect"
    done
    # Nazwa z compose tylko z etykiety tego projektu (wolumen „external” może mieć etykiety innego).
    wolumeny "$p" | while read -r v; do
      printf 'wolumen\t%s\t%s\n' "$v" "$(podman volume inspect --format "{{if eq (index .Labels \"$L.project\") \"$p\"}}{{index .Labels \"$L.volume\"}}{{end}}" "$v")"
    done ;;

  zmienne)
    ile 2; p="${arg[0]}"; dozwolony "$p"; c="$(kontener "$p" "${arg[1]}")" || exit
    # Tylko te cztery zmienne (nazwy kont i baz, nie hasła).
    podman inspect --format '{{range .Config.Env}}{{.}}{{"\n"}}{{end}}' "$c" |
      grep -E '^(POSTGRES_USER|POSTGRES_DB|PGDATA|MARIADB_DATABASE|MYSQL_DATABASE)=' || true ;;

  bazy)
    ile 4; p="${arg[0]}"; dozwolony "$p"; c="$(kontener "$p" "${arg[1]}")" || exit; dziala "$c"
    case "${arg[2]}" in
      pg) baza "${arg[3]}"
        exec podman exec "$c" psql -XqAt -U "${arg[3]}" -d postgres -c "select datname from pg_database where not datistemplate order by 1" ;;
      maria)
        exec podman exec "$c" sh -c "$HASLO"'
          "$klient" -uroot -N -B -e "show databases" | grep -vxE "information_schema|performance_schema|mysql|sys" || true' ;;
      *) blad "nieznany serwer bazy" ;;
    esac ;;

  zrzut-pg)
    ile 4; p="${arg[0]}"; dozwolony "$p"; c="$(kontener "$p" "${arg[1]}")" || exit; dziala "$c"
    baza "${arg[2]}"; baza "${arg[3]}"
    # Liczby wierszy z tej samej migawki, którą czyta pg_dump (pg_export_snapshot); potem od razu sprawdzenie zrzutu
    # przez pg_restore w kontenerze. Dane idą na stdout, liczby i kod na stderr.
    exec podman exec "$c" sh -c '
      export PGDATABASE="$1" PGUSER="$2"
      psql -XqAt -v ON_ERROR_STOP=1 <<\SQL
BEGIN ISOLATION LEVEL REPEATABLE READ;
SELECT pg_export_snapshot() AS snap \gset
\o |cat >&2
SELECT E'"'"'e3k-wiersze\t'"'"' || format('"'"'%I.%I'"'"', schemaname, tablename) || E'"'"'\t'"'"' ||
  (xpath('"'"'/row/c/text()'"'"', query_to_xml(format('"'"'select count(*) as c from %I.%I'"'"', schemaname, tablename), false, true, '"'"''"'"')))[1]::text
  FROM pg_tables WHERE schemaname NOT IN ('"'"'pg_catalog'"'"', '"'"'information_schema'"'"') ORDER BY 1;
\o
\setenv E3K_SNAP :snap
\! exec 4>&1; k=$( { { { pg_dump -Fc -Z0 --snapshot="$E3K_SNAP"; echo "d$?" >&3; } | tee /proc/self/fd/4 | pg_restore -f /dev/null; echo "r$?" >&3; } 3>&1; } ); case "$k" in *d0*) ;; *) echo "e3k-kod 1" >&2; exit ;; esac; case "$k" in *r0*) echo "e3k-kod 0" >&2 ;; *) echo "e3k-kod 1" >&2 ;; esac
COMMIT;
SQL' sh "${arg[2]}" "${arg[3]}" ;;

  role-pg)
    ile 3; p="${arg[0]}"; dozwolony "$p"; c="$(kontener "$p" "${arg[1]}")" || exit; dziala "$c"; baza "${arg[2]}"
    exec podman exec "$c" pg_dumpall --globals-only -U "${arg[2]}" ;;

  zrzut-mariadb)
    ile 3; p="${arg[0]}"; dozwolony "$p"; c="$(kontener "$p" "${arg[1]}")" || exit; dziala "$c"; baza "${arg[2]}"
    exec podman exec "$c" sh -c "$HASLO"'
      # -r: bez tego tryb wsadowy wypisuje tabulator w wyniku jako dwa znaki „\t” i program nie czyta tych wierszy.
      "$klient" -uroot -N -B -r -e "select concat(\"e3k-uwaga\tmyisam\t\", count(*)) from information_schema.tables where table_schema = database() and engine = \"MyISAM\"" "$1" >&2
      # Zapytania liczące układa serwer (quote i podwojone ` w nazwie): nazwa tabeli nigdy nie trafia do SQL przez powłokę.
      "$klient" -uroot -N -B -r -e "set session sql_mode = 0; select concat(\"select concat_ws(char(9 using utf8mb4), \", quote(\"e3k-tabela\"), \", \", quote(table_name), \", exists(select 1 from \`\", replace(table_name, \"\`\", \"\`\`\"), \"\`));\") from information_schema.tables where table_schema = database() and table_type = \"BASE TABLE\"" "$1" |
        "$klient" -uroot -N -B -r --init-command="set session sql_mode = 0" "$1" >&2
      k="$(command -v mariadb-dump || command -v mysqldump)"
      "$k" -uroot --single-transaction --routines --triggers --events --hex-blob --databases "$1"; echo "e3k-kod $?" >&2' sh "${arg[2]}" ;;

  role-mariadb)
    ile 2; p="${arg[0]}"; dozwolony "$p"; c="$(kontener "$p" "${arg[1]}")" || exit; dziala "$c"
    # Konta poza systemowymi i root (nowy kontener ma własne), z uprawnieniami.
    exec podman exec "$c" sh -c "$HASLO"'
      "$klient" -uroot -N -B -e "select concat(quote(user), \"@\", quote(host)) from mysql.user where user not in (\"root\", \"mysql\", \"mariadb.sys\", \"mysql.sys\", \"mysql.session\", \"mysql.infoschema\", \"\", \"healthcheck\")" | while IFS= read -r u; do
        "$klient" -uroot -N -B -r -e "show create user $u" | sed "s/^CREATE USER /CREATE USER IF NOT EXISTS /; s/\$/;/"
        "$klient" -uroot -N -B -r -e "show grants for $u" | sed "s/\$/;/"
      done' ;;

  sqlite-szukaj)
    ile 1; p="${arg[0]}"; dozwolony "$p"
    # find -type f nie idzie za dowiązaniami; z pliku czytane jest tylko 15 bajtów nagłówka.
    szukaj() { # rodzaj nazwa katalog
      K="$3" podman unshare find "$3" -xdev -maxdepth 5 -type f -size +0c -exec sh -c \
        'for f; do [ "$(head -c 15 "$f" 2>/dev/null | tr -d "\0")" = "SQLite format 3" ] && printf "sqlite\t%s\t%s\n" "$0" "${f#"$K"/}"; done; :' "$1"$'\t'"$2" {} + 2>/dev/null || true # nieczytelny podfolder nie psuje wykrywania
    }
    wolumeny "$p" | while read -r v; do
      d="$(podman volume inspect --format '{{.Mountpoint}}' "$v")" || continue
      szukaj wolumen "$v" "$d"
    done
    for c in $(kontenery "$p"); do
      wd="$(etykieta "$c" project.working_dir)"
      podman inspect --format '{{range .Mounts}}{{if eq .Type "bind"}}{{.Source}}{{"\n"}}{{end}}{{end}}' "$c" |
        while IFS= read -r s; do
          # Tylko foldery w katalogu projektu - reszta serwera to nie dane aplikacji.
          if [[ -n "$s" && -d "$s" && "$s/" == "$wd"/* ]]; then printf '%s\n' "$s"; fi
        done
    done | sort -u | while IFS= read -r s; do szukaj bind "$s" "$s"; done ;;

  zrzut-sqlite)
    ile 4; p="${arg[0]}"; dozwolony "$p"; wzgledna "${arg[3]}"
    d="$(katalog "$p" "${arg[1]}" "${arg[2]}")" || exit
    # W przestrzeni nazw Podmana proces jest „rootem”: czyta pliki użytkowników kontenera, a SQLite nadaje nowym
    # -wal / -shm właściciela bazy. chroot w folderze danych: dowiązanie z kontenera nie wyprowadzi na pliki serwera.
    exec podman unshare python3 -I - "$d" "${arg[3]}" <<'PY'
import os, sqlite3, stat, sys, urllib.parse
folder, name = sys.argv[1], sys.argv[2]
try:
    copy = sqlite3.connect(":memory:")
    if not hasattr(copy, "serialize"):
        raise RuntimeError("potrzebny Python 3.11 albo nowszy, jest %d.%d" % sys.version_info[:2])
    with open("/proc/meminfo") as f:
        free = next((int(line.split()[1]) >> 10 for line in f if line.startswith("MemAvailable:")), None)
    os.chroot(folder)
    os.chdir("/")
    st = os.stat("/" + name, follow_symlinks=False)
    if not stat.S_ISREG(st.st_mode):
        raise RuntimeError("to nie jest zwykły plik")
    # Kopia powstaje w pamięci (na serwerze nic nie zapisujemy), na końcu dwa razy. Lepszy błąd niż zabita aplikacja.
    need = st.st_size * 5 // 2 >> 20
    if free is not None and need > free:
        raise RuntimeError("baza ma %d MB, do kopii potrzeba %d MB wolnej pamięci, a jest %d MB" % (st.st_size >> 20, need, free))
    # mode=rw: brak pliku to błąd, a nie nowa pusta baza.
    source = sqlite3.connect("file:/" + urllib.parse.quote(name.lstrip("/")) + "?mode=rw", uri=True, timeout=30)
    copy.execute("PRAGMA page_size = %d" % source.execute("PRAGMA page_size").fetchone()[0])
    source.backup(copy)  # całość w jednym kroku: zapisy aplikacji nie zaczynają kopii od nowa
    source.close()
    result = copy.execute("PRAGMA integrity_check").fetchone()[0]
    if result != "ok":
        raise RuntimeError("kopia uszkodzona: " + result)
    out = sys.stderr.buffer
    for (table,) in copy.execute("select name from sqlite_master where type = 'table' and name not like 'sqlite\\_%' escape '\\' order by 1").fetchall():
        try:
            count = copy.execute('select count(*) from "%s"' % table.replace('"', '""')).fetchone()[0]
        except sqlite3.Error:
            continue  # tabela modułu, którego tu nie ma (np. fts, rtree)
        out.write(("e3k-wiersze\t%s\t%d\n" % (table.replace("\t", " ").replace("\n", " "), count)).encode())
    out.write(("e3k-wlasciciel\t%d\t%d\t%o\n" % (st.st_uid, st.st_gid, stat.S_IMODE(st.st_mode))).encode())
    out.flush()
    sys.stdout.buffer.write(copy.serialize())
except Exception as e:
    print("pomocnik: zrzut SQLite: " + str(e), file=sys.stderr)
    sys.exit(64)
PY
    ;;

  pliki)
    ile 4 999; p="${arg[0]}"; dozwolony "$p"
    od="${arg[3]}"; [[ "$od" =~ ^[0-9]+$ ]] || blad "czas to sekundy od 1970"
    d="$(katalog "$p" "${arg[1]}" "${arg[2]}")" || exit
    opcje=()
    ((od > 0)) && opcje+=(--newer="@$od")
    for ((i = 4; i < n; i++)); do
      wzgledna "${arg[i]}"
      opcje+=(--exclude="./${arg[i]}")
    done
    # tar z serwera w przestrzeni nazw Podmana: nie potrzebuje obrazu i widzi właścicieli jak kontener.
    # --newer patrzy też na ctime, więc łapie pliki wgrane ze starą datą. Kod 1 = plik zmieniał się w trakcie odczytu.
    if [[ -f "$d" ]]; then
      podman unshare tar --numeric-owner -C "$(dirname "$d")" "${opcje[@]}" -cf - -- "$(basename "$d")"
    else
      podman unshare tar --numeric-owner --anchored --no-wildcards -C "$d" "${opcje[@]}" -cf - .
    fi
    k=$?
    ((k == 1)) && k=0
    exit "$k" ;;

  konfiguracja)
    ile 1 999; p="${arg[0]}"; dozwolony "$p"
    lista="$(kontenery "$p")"
    [[ -n "$lista" ]] || blad "brak kontenerów projektu"
    c="$(head -n 1 <<<"$lista")"
    d="$(etykieta "$c" project.working_dir)"
    [[ "$d" == /* && -d "$d" ]] || blad "brak katalogu projektu"
    real="$(realpath -- "$d")"
    pliki=()
    dodaj() { # ścieżka względna albo pełna; tylko zwykłe pliki wewnątrz katalogu projektu
      local f="$1" r
      [[ -n "$f" ]] || return 0
      [[ "$f" == /* ]] || f="$d/$f"
      [[ -f "$f" ]] || return 0
      r="$(realpath -- "$f")"
      [[ "$r" == "$real"/* ]] || { printf 'e3k-uwaga\tpoza\t%s\n' "$1" >&2; return 0; }
      f="${f#"$d"/}"
      [[ "$f" != /* ]] || f="${r#"$real"/}" # ten sam plik inną drogą (dowiązanie w ścieżce)
      [[ " ${pliki[*]-} " == *" $f "* ]] || pliki+=("$f")
    }
    IFS=, read -r -a compose <<<"$(etykieta "$c" project.config_files)"
    for f in "${compose[@]}"; do dodaj "$f"; done
    for f in .env compose.yaml compose.yml docker-compose.yaml docker-compose.yml; do dodaj "$f"; done
    # env_file z plików compose (najczęstsze zapisy: wartość w wierszu albo lista pod spodem).
    for f in "${compose[@]}"; do
      [[ -f "$f" ]] || continue
      while IFS= read -r e; do dodaj "$e"; done < <(awk '
        function czysc(s) { sub(/^[ \t]*-?[ \t]*/, "", s); sub(/^path:[ \t]*/, "", s); sub(/[ \t]+#.*$/, "", s); gsub(/["'\''\[\]]/, "", s); sub(/[ \t]+$/, "", s); sub(/^\.\//, "", s); return s }
        /^[ \t]*env_file:[ \t]*[^ \t#]/ { s = $0; sub(/^[ \t]*env_file:/, "", s); k = split(s, t, ","); for (i = 1; i <= k; i++) print czysc(t[i]); blok = 0; next }
        /^[ \t]*env_file:/ { match($0, /^[ \t]*/); wc = RLENGTH; blok = 1; next }
        blok { match($0, /^[ \t]*/); if ($0 ~ /^[ \t]*-/ && RLENGTH >= wc) print czysc($0); else if ($0 ~ /^[ \t]*path:/) print czysc($0); else if (RLENGTH <= wc && $0 !~ /^[ \t]*$/) blok = 0 }
      ' "$f")
    done
    for ((i = 1; i < n; i++)); do
      wzgledna "${arg[i]}"
      [[ -f "$d/${arg[i]}" ]] || blad "brak pliku ${arg[i]}"
      dodaj "${arg[i]}"
    done
    ((${#pliki[@]})) || blad "brak plików compose"
    exec tar -C "$d" -h -cf - -- "${pliki[@]}" ;;

  *) blad "nieznane polecenie" ;;
esac
