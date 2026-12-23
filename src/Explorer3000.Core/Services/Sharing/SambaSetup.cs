namespace Explorer3000.Services.Sharing;

/// <summary>
/// Samba pod udziały użytkowników (<c>net usershare</c>) na każdej rodzinie systemów: skrypt dla roota (pkexec),
/// komendy do terminala i to, czym rodziny się różnią. W Core, żeby testy w kontenerach uruchamiały ten sam skrypt.
/// </summary>
public static class SambaSetup
{
    public const string UsershareDir = "/var/lib/samba/usershares";
    public const string DefaultGroup = "sambashare";
    /// <summary>Serwer: Debian, Fedora i openSUSE w /usr/sbin, Arch w /usr/bin.</summary>
    public static readonly string[] SmbdPaths = ["/usr/sbin/smbd", "/usr/bin/smbd"];

    /// <summary>Kod skryptu: nazwa logowania to nazwa innego konta.</summary>
    public const int LoginTakenExit = 3;
    /// <summary>Kod skryptu: menedżer pakietów nie zainstalował Samby.</summary>
    public const int InstallFailedExit = 10;
    /// <summary>Kod skryptu: brak Samby, a tu program jej nie zainstaluje.</summary>
    public const int NoPackageManagerExit = 11;

    static string Argument(PackageFamily family) => family switch
    {
        PackageFamily.Apt => "apt",
        PackageFamily.Pacman => "pacman",
        PackageFamily.Dnf => "dnf",
        PackageFamily.Zypper => "zypper",
        _ => "-",
    };

    // Skrypt dla roota: stały, konto i reszta tylko jako argumenty $1…, programy z katalogów systemowych.
    // $1 = konto, $2 = rodzina (apt / pacman / dnf / zypper / -), $3 = 1: udział dla gości.
    // smbd restartowany tylko po zmianie (instalacja, smb.conf) albo gdy nie działa - restart zrywa połączenia innych.
    // smb.conf: zmiany na kopii obok i podmiana jednym mv (przerwanie zostawia plik w całości), dowiązanie zostaje,
    // kopia sprzed pierwszej zmiany w smb.conf.explorer3000-kopia.
    // i18n: bez tłumaczenia (skrypt powłoki, komentarze nie trafiają na ekran)
    public const string FixScript = """
        set -e
        PATH=/usr/sbin:/usr/bin:/sbin:/bin
        export PATH
        U="$1"
        F="$2"
        GUEST="${3:-0}"
        R=0
        T=
        D=/var/lib/samba/usershares
        C=/etc/samba/smb.conf
        trap 'rm -f "$T"' EXIT

        # Fedora: katalog, grupę i ustawienia udziałów daje pakiet samba-usershares.
        need=0
        if { [ ! -x /usr/sbin/smbd ] && [ ! -x /usr/bin/smbd ]; } || ! command -v net >/dev/null 2>&1; then need=1; fi
        if [ "$F" = dnf ] && [ ! -d "$D" ]; then need=1; fi
        if [ "$need" = 1 ]; then
          rc=0
          case "$F" in
            apt) DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get install -y samba </dev/null || rc=$? ;;
            pacman) LC_ALL=C /usr/bin/pacman -S --needed --noconfirm samba </dev/null || rc=$? ;;
            dnf) /usr/bin/dnf install -y samba samba-usershares </dev/null || rc=$? ;;
            zypper) /usr/bin/zypper --non-interactive install samba </dev/null || rc=$?
              case "$rc" in 102|103|106|107) rc=0 ;; esac ;;
            *) exit 11 ;;
          esac
          [ "$rc" = 0 ] || exit 10
          R=1
        fi

        # Grupa katalogu udziałów: ta, którą system już ma (openSUSE bywa „users”, Fedora „usershares”).
        G=
        if [ -d "$D" ]; then G=$(stat -c %G "$D"); fi
        case "$G" in ''|root|UNKNOWN) G=sambashare ;; esac
        getent group "$G" >/dev/null || /usr/sbin/groupadd --system "$G"
        mkdir -p "$D"
        chown root:"$G" "$D"
        chmod 1770 "$D"
        id -nG "$U" | tr ' ' '\n' | grep -qx "$G" || /usr/sbin/usermod -aG "$G" "$U"

        if [ ! -e "$C" ] && [ ! -L "$C" ]; then
          # Arch: pakiet nie ma smb.conf. Bez gości: dopisuje je niżej dopiero udział „dla gości” (GUEST=1).
          mkdir -p /etc/samba
          T=$(mktemp "$C.XXXXXX")
          printf '%s\n' '# Created by Explorer3000 (the samba package ships no smb.conf).' '[global]' '   workgroup = WORKGROUP' '   server role = standalone server' '   load printers = no' '   disable spoolss = yes' '   usershare max shares = 100' > "$T"
          chmod 644 "$T"
          mv -f "$T" "$C"
          R=1
        fi

        C=$(readlink -f "$C")
        edit() { T=$(mktemp "$C.XXXXXX"); cp -p "$C" "$T"; }
        save() {
          if [ "$(cat "$T")" = "$(cat "$C")" ]; then rm -f "$T"; return 0; fi
          [ -e "$C.explorer3000-kopia" ] || cp -p "$C" "$C.explorer3000-kopia"
          mv -f "$T" "$C"
          R=1
        }
        # Wiersz w pierwszej sekcji [global]; bez takiej sekcji - nowa na górze pliku.
        add() {
          if grep -Eiq '^[[:space:]]*\[global\]' "$T"; then
            sed -i "0,/^[[:space:]]*\[global\]/I s#^[[:space:]]*\[global\].*#&\n   $1#I" "$T"
          else
            body=$(cat "$T")
            printf '[global]\n   %s\n%s\n' "$1" "$body" > "$T"
          fi
        }
        set_param() {
          if grep -Eiq "^[[:space:]]*$1[[:space:]]*=" "$T"; then
            sed -i -E "s#^([[:space:]]*$1[[:space:]]*=[[:space:]]*).*#\1$2#I" "$T"
          else
            add "$1 = $2"
          fi
        }
        # Wartość, którą Samba naprawdę widzi (także z plików „include” i domyślna).
        eff() { testparm -s --parameter-name="$1" "$C" 2>/dev/null || true; }

        edit
        if grep -Eiq '^[[:space:]]*usershare max shares[[:space:]]*=[[:space:]]*0[[:space:]]*$' "$T"; then
          sed -i -E 's/^([[:space:]]*usershare max shares[[:space:]]*=[[:space:]]*)0[[:space:]]*$/\1100/I' "$T"
        elif ! grep -Eiq '^[[:space:]]*usershare max shares' "$T"; then
          if [ "$F" = apt ] || [ "$(eff 'usershare max shares')" = 0 ]; then add 'usershare max shares = 100'; fi
        fi
        if [ "$GUEST" = 1 ]; then
          [ "$(eff 'usershare allow guests')" = Yes ] || set_param 'usershare allow guests' yes
          [ "$(eff 'map to guest')" != Never ] || set_param 'map to guest' 'Bad User'
        fi
        save

        # SELinux (Fedora, openSUSE): bez tego smbd nie czyta folderów w katalogu domowym.
        if command -v selinuxenabled >/dev/null 2>&1 && selinuxenabled; then
          case "$(getsebool samba_enable_home_dirs 2>/dev/null)" in
            *' on') ;;
            *) setsebool -P samba_enable_home_dirs on || true ;;
          esac
        fi

        # Usługa: smbd na Debianie, smb na Archu, Fedorze i openSUSE.
        S=
        for n in smbd smb; do
          for d in /etc/systemd/system /usr/lib/systemd/system /lib/systemd/system; do
            if [ -e "$d/$n.service" ]; then S=$n; break 2; fi
          done
        done
        if [ -z "$S" ]; then S=smb; [ "$F" != apt ] || S=smbd; fi
        systemctl enable "$S" 2>/dev/null || true
        if [ "$R" = 1 ] || ! systemctl is-active --quiet "$S"; then systemctl restart "$S"; fi
        """; // i18n: bez tłumaczenia

    // Kreator logowania: hasło z pierwszej linii stdin (przed instalacją, która nie dostaje stdin), potem naprawa
    // i konto Samby z tym hasłem (-a dodaje albo zmienia, -e włącza wyłączone).
    // $4 = nazwa logowania (inna niż konto = wiersz „konto = nazwa” w pliku username map; ta sama = wiersz usunięty).
    // Plik: ten z „username map” w smb.conf, a bez takiego wpisu własny programu (dopisany do [global], restart).
    // Nazwa innego konta tego komputera odrzucona (kod 3) - mapowanie zabrałoby mu logowanie do Samby.
    // $5 = 1: rozłączenie zalogowanych tym kontem (Samba nie zrywa sesji po zmianie hasła - Windows dalej by wchodził
    // starym), po zmianie hasła albo nazwy.
    public const string SetupScript = "IFS= read -r P\n" + FixScript + """

        L="${4:-$U}"
        if [ "$L" != "$U" ] && getent passwd "$L" >/dev/null; then exit 3; fi
        M=$(sed -n -E 's/^[[:space:]]*username map[[:space:]]*=[[:space:]]*(.*[^[:space:]])[[:space:]]*$/\1/Ip' "$C" | head -n 1)
        if [ -z "$M" ] && [ "$L" != "$U" ]; then
          M=/etc/samba/explorer3000-users.map
          edit
          add "username map = $M"
          save
          systemctl restart "$S"
        fi
        if [ -n "$M" ]; then
          [ -e "$M" ] || { : > "$M"; chmod 644 "$M"; }
          M=$(readlink -f "$M")
          T=$(mktemp "$M.XXXXXX")
          cp -p "$M" "$T"
          {
            while IFS= read -r line || [ -n "$line" ]; do
              case "$line" in "$U = "*) ;; *) printf '%s\n' "$line" ;; esac
            done < "$M"
            if [ "$L" != "$U" ]; then printf '%s\n' "$U = $L"; fi
          } > "$T"
          mv -f "$T" "$M"
        fi
        printf '%s\n%s\n' "$P" "$P" | /usr/bin/smbpasswd -a -s "$U" >/dev/null
        /usr/bin/smbpasswd -e "$U" >/dev/null
        if [ "${5:-0}" = 1 ]; then
          smbstatus -p 2>/dev/null | while read -r pid user rest; do
            case "$pid" in ''|*[!0-9]*) continue ;; esac
            if [ "$user" = "$U" ]; then kill "$pid" 2>/dev/null || true; fi
          done
        fi
        exit 0
        """; // i18n: bez tłumaczenia

    // Źródło zbudowane z końcami linii CRLF (checkout na Windows) dałoby skrypt z \r - powłoka by go nie przyjęła.
    static string[] Shell(string script, string user, PackageFamily family, params string[] args) =>
        ["/bin/sh", "-c", script.Replace("\r", ""), "sh", user, Argument(family), .. args];

    /// <summary>Naprawa udziałów (argumenty dla pkexec).</summary>
    public static string[] FixCommand(string user, PackageFamily family, bool guest) =>
        Shell(FixScript, user, family, guest ? "1" : "0");

    /// <summary>Kreator logowania (argumenty dla pkexec); hasło idzie na stdin.</summary>
    public static string[] SetupCommand(string user, PackageFamily family, string login, bool disconnect) =>
        Shell(SetupScript, user, family, "0", login, disconnect ? "1" : "0");

    /// <summary>Grupa właściciela katalogu udziałów nadaje się na grupę udziałów (nie root, znana z nazwy).</summary>
    public static bool IsUsershareGroup(string owner) => owner.Length > 0 && owner is not ("root" or "UNKNOWN");

    /// <summary>
    /// Polecenie z grupą, do której konto należy, ale ta sesja jej jeszcze nie ma (bez ponownego logowania);
    /// null, gdy system tego nie umie.
    /// </summary>
    public static (string Program, string[] Args)? AsGroup(string group, string command, Func<string, bool> exists) =>
        exists("/usr/bin/sg") ? ("/usr/bin/sg", [group, "-c", command])
        // Arch i CachyOS nie mają sg, ale newgrp uruchomiony pod nazwą „sg” zachowuje się jak ono.
        : exists("/usr/bin/newgrp") && exists("/usr/bin/bash")
            ? ("/usr/bin/bash", ["-c", "exec -a sg /usr/bin/newgrp \"$1\" -c \"$2\"", "bash", group, command]) // i18n: bez tłumaczenia
            : null;

    /// <summary>
    /// Komendy do terminala, które robią to samo co naprawa. <paramref name="group"/>: grupa istniejącego katalogu
    /// udziałów (null - katalogu jeszcze nie ma).
    /// </summary>
    public static string FixCommands(PackageFamily family, string user, string? group, bool guest, bool selinux)
    {
        const string conf = "/etc/samba/smb.conf";
        bool fedora = family is PackageFamily.Dnf or PackageFamily.Ostree; // katalog i grupę zakłada samba-usershares
        var g = group ?? (fedora ? "usershares" : DefaultGroup);
        // Dopisanie pod [global], tylko gdy takiego ustawienia jeszcze nie ma.
        string Missing(string name, string value) =>
            $"grep -qi '^[[:space:]]*{name}' {conf} || sudo sed -i '/^\\[global\\]/a \\   {name} = {value}' {conf}"; // i18n: bez tłumaczenia

        var lines = new List<string>();
        switch (family)
        {
            case PackageFamily.Apt: lines.Add("sudo apt install samba"); break;
            case PackageFamily.Pacman: lines.Add("sudo pacman -S --needed samba"); break;
            case PackageFamily.Dnf: lines.Add("sudo dnf install samba samba-usershares"); break;
            case PackageFamily.Zypper: lines.Add("sudo zypper install samba"); break;
            case PackageFamily.Ostree:
                lines.Add("sudo rpm-ostree install samba samba-usershares");
                lines.Add("systemctl reboot");
                break;
            default:
                lines.Add("# " + L.T("Zainstaluj Sambę (pakiet samba) narzędziem swojego systemu, potem:"));
                break;
        }
        if (!fedora)
        {
            lines.Add($"sudo groupadd -f {g}");
            lines.Add($"sudo mkdir -p {UsershareDir}");
            lines.Add($"sudo chown root:{g} {UsershareDir}");
            lines.Add($"sudo chmod 1770 {UsershareDir}");
        }
        lines.Add($"sudo usermod -aG {g} {user}");
        if (family == PackageFamily.Pacman)
            lines.Add($"test -f {conf} || printf '%s\\n' '[global]' '   workgroup = WORKGROUP' '   server role = standalone server' '   load printers = no' '   disable spoolss = yes' | sudo tee {conf} >/dev/null"); // i18n: bez tłumaczenia
        if (family == PackageFamily.Apt)
            lines.Add($"sudo sed -i '/^\\[global\\]/a \\   usershare max shares = 100' {conf}"); // i18n: bez tłumaczenia
        else if (!fedora)
            lines.Add(Missing("usershare max shares", "100"));
        if (guest && family != PackageFamily.Apt)
        {
            if (!fedora) lines.Add(Missing("usershare allow guests", "yes"));
            lines.Add(Missing("map to guest", "Bad User"));
        }
        if (selinux) lines.Add("sudo setsebool -P samba_enable_home_dirs on");
        var service = family == PackageFamily.Apt ? "smbd" : "smb";
        lines.Add($"sudo systemctl enable {service}");
        lines.Add($"sudo systemctl restart {service}");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// SELinux (Fedora, openSUSE): komendy, bez których serwer Samby nie wejdzie do folderu - null, gdy nic nie trzeba.
    /// Katalog domowy: boolean samba_enable_home_dirs (włącza go też naprawa). Dysk bez etykiet (FUSE, NFS, NTFS,
    /// exFAT): właściwy boolean. Inny folder: etykieta samba_share_t. <paramref name="boolean"/> zwraca null, gdy
    /// stanu nie da się odczytać; <paramref name="label"/> to etykieta folderu (pusta - nieznana).
    /// </summary>
    public static string? SelinuxCommands(string path, string home, string fsType, string label, Func<string, bool?> boolean)
    {
        static bool Under(string p, string dir) => p == dir || p.StartsWith(dir + "/", StringComparison.Ordinal);
        if (path.Length > 1) path = path.TrimEnd('/');
        if (boolean("samba_export_all_rw") == true) return null;
        var need = fsType.StartsWith("fuse", StringComparison.Ordinal) ? "samba_share_fusefs"
            : fsType.StartsWith("nfs", StringComparison.Ordinal) ? "samba_share_nfs"
            : fsType is "ntfs" or "ntfs3" or "exfat" or "vfat" or "msdos" ? "samba_export_all_rw"
            : home.Length > 1 && Under(path, home.TrimEnd('/')) ? "samba_enable_home_dirs"
            : null;
        if (need != null) return boolean(need) == false ? $"sudo setsebool -P {need} on" : null;
        if (label.Length == 0 || label.Contains("samba_share_t", StringComparison.Ordinal) || label.Contains("public_content", StringComparison.Ordinal))
            return null;
        // Folderów systemu nie przeetykietowujemy - zepsułoby to inne usługi.
        if (path == "/" || path == "/home" || new[] { "/boot", "/dev", "/etc", "/proc", "/root", "/sys", "/usr", "/var" }.Any(d => Under(path, d)))
            return null;
        static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
        var pattern = System.Text.RegularExpressions.Regex.Replace(path, @"[.^$*+?()\[\]{}|\\]", @"\$0") + "(/.*)?";
        return $"sudo semanage fcontext -a -t samba_share_t {Quote(pattern)}\nsudo restorecon -R {Quote(path)}";
    }
}
