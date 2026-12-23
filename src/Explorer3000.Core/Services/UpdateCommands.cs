namespace Explorer3000.Services;

/// <summary>
/// Polecenia instalacji aktualizacji na Linuksie, uruchamiane przez pkexec (jako root). Tu, a nie w projekcie Linux,
/// żeby testy wykonywały dokładnie te same polecenia (dnf / zypper w kontenerach, skrypt podmiany folderu na dysku).
/// </summary>
public static class UpdateCommands
{
    public const string Dnf = "/usr/bin/dnf";
    public const string Zypper = "/usr/bin/zypper";
    public const string Pacman = "/usr/bin/pacman";

    /// <summary>
    /// Czy kod wyjścia polecenia instalacji oznacza powodzenie. zypper: 102 (potrzebny restart), 103 (zypper sam się
    /// zaktualizował), 106 (pominięto niedostępne repozytorium), 107 (skrypt po instalacji zgłosił błąd) - zainstalowane.
    /// </summary>
    public static bool Succeeded(string program, int code) =>
        code == 0 || program == Zypper && code is 102 or 103 or 106 or 107;

    /// <summary>
    /// <c>apt install -y</c> dla pakietów z repozytoriów albo plików .deb (pełna ścieżka - apt traktuje argument ze „/”
    /// jako plik). <paramref name="allowDowngrades"/>: powrót z wersji testowej na starsze wydanie pełne.
    /// </summary>
    public static string[] AptInstall(string apt, IEnumerable<string> packagesOrDebs, bool allowDowngrades)
    {
        var args = new List<string> { apt, "install", "-y" };
        if (allowDowngrades) args.Add("--allow-downgrades");
        foreach (var p in packagesOrDebs)
        {
            if (p.StartsWith('-')) throw new ArgumentException("package: " + p, nameof(packagesOrDebs));
            args.Add(p);
        }
        return args.ToArray();
    }

    /// <summary>Instalacja pakietu zbudowanego przez makepkg. pacman -U sam pozwala na starszą wersję (tylko ostrzega).</summary>
    public static string[] PacmanInstall(string pkg) =>
        Path.IsPathFullyQualified(pkg) ? new[] { Pacman, "-U", "--noconfirm", pkg } : throw new ArgumentException("pkg: " + pkg, nameof(pkg));

    /// <summary>
    /// Instalacja pobranego pliku .rpm. dnf (4 i 5) instaluje lokalny plik także jako starszą wersję, bez osobnego
    /// „downgrade”; zypper potrzebuje do tego --oldpackage. Pakiety z Releases nie są podpisane: dnf tylko ostrzega
    /// (lokalny plik), zypper bez --allow-unsigned-rpm odmawia.
    /// </summary>
    public static string[] RpmInstall(string tool, string rpm, bool downgrade)
    {
        if (!Path.IsPathFullyQualified(rpm)) throw new ArgumentException("rpm: " + rpm, nameof(rpm));
        return tool switch
        {
            Dnf => new[] { Dnf, "install", "-y", rpm },
            Zypper => downgrade
                ? new[] { Zypper, "--non-interactive", "install", "--allow-unsigned-rpm", "--oldpackage", rpm }
                : new[] { Zypper, "--non-interactive", "install", "--allow-unsigned-rpm", rpm },
            _ => throw new ArgumentException("tool: " + tool, nameof(tool)),
        };
    }

    /// <summary>Kod skryptów roota: plik ma inną treść niż sprawdzony po pobraniu.</summary>
    public const int ChangedFileExit = 65;

    /// <summary>Kod <see cref="SystemTarballScript"/>: w folderze o innej nazwie niż explorer3000* są też cudze pliki.</summary>
    public const int ForeignFilesExit = 6;

    /// <summary>
    /// Root instaluje własną kopię pliku i dopiero po sprawdzeniu jej sumy: plik pobrany leży w folderze użytkownika
    /// i inaczej dałoby się go podmienić, gdy czeka okno hasła. <c>sh -c SKRYPT sh SUMA PLIK polecenie argumenty…</c>,
    /// kopia dopisywana na końcu polecenia.
    /// </summary>
    public const string VerifiedInstallScript = """
        set -eu
        sum=$1
        file=$2
        shift 2
        case "$file" in /*) ;; *) exit 2 ;; esac
        case "$sum" in ''|*[!0-9a-f]*) exit 2 ;; esac
        [ -f "$file" ] || exit 2
        umask 077
        dir=$(mktemp -d /var/tmp/explorer3000-install.XXXXXX)
        trap 'rm -rf "$dir"' EXIT
        copy="$dir/${file##*/}"
        cp -- "$file" "$copy"
        actual=$(sha256sum < "$copy")
        [ "${actual%% *}" = "$sum" ] || exit 65
        chmod 755 "$dir"
        chmod 644 "$copy"
        umask 022
        "$@" "$copy"
        """;

    /// <summary>Polecenie instalacji (plik jako ostatni argument) opakowane w <see cref="VerifiedInstallScript"/>.</summary>
    public static string[] Verified(string sha256, string[] command) =>
        ["/bin/sh", "-c", VerifiedInstallScript.Replace("\r", ""), "sh", sha256, command[^1], .. command[..^1]];

    /// <summary>
    /// Podmiana folderu programu z archiwum tar.gz, gdy folder należy do roota (np. /opt/explorer3000 rozpakowany
    /// przez sudo). Uruchamiane: <c>pkexec /bin/sh -c SKRYPT sh ARCHIWUM FOLDER SUMA</c>. Tak jak
    /// <see cref="TarballInstall.Apply"/>: kopia archiwum i jej suma, rozpakowanie obok (ten sam dysk), sprawdzenie
    /// układu i cudzych plików (w folderze o innej nazwie niż explorer3000*, np. ~/bin albo katalog domowy, podmiana
    /// skasowałaby wszystko, czego nie ma w archiwum), zamiana folderów w jednym kroku (<c>mv --exchange</c>, coreutils
    /// 9.5+), bez niego dwie zmiany nazw, a przy błędzie stary folder wraca. Pliki dostają właściciela
    /// root (--no-same-owner), nie UID z CI. Kody: 0 gotowe, 2 złe argumenty, 3 archiwum bez programu w oczekiwanym
    /// układzie, 4 błąd zamiany (cofnięty), <see cref="ForeignFilesExit"/>, <see cref="ChangedFileExit"/>.
    /// </summary>
    // i18n: bez tłumaczenia (skrypt powłoki; „do” w pętli to nie polski tekst)
    public const string SystemTarballScript = """
        set -eu
        archive=$1
        app=$2
        sum=$3
        case "$archive" in /*) ;; *) exit 2 ;; esac
        case "$app" in /*) ;; *) exit 2 ;; esac
        case "$sum" in ''|*[!0-9a-f]*) exit 2 ;; esac
        [ -f "$archive" ] && [ -d "$app" ] || exit 2
        parent=$(dirname "$app")
        name=$(basename "$app")
        stage="$parent/.$name-update"
        old="$parent/.$name-old"
        rm -rf "$stage" "$old"
        copy=$(umask 077; mktemp /var/tmp/explorer3000-update.XXXXXX)
        trap 'rm -rf "$stage" "$copy"' EXIT
        cp -- "$archive" "$copy"
        actual=$(sha256sum < "$copy")
        [ "${actual%% *}" = "$sum" ] || exit 65
        mkdir "$stage"
        tar -xzf "$copy" -C "$stage" --no-same-owner
        new="$stage/explorer3000"
        [ -f "$new/explorer3000" ] && [ -f "$new/LICENSE" ] && [ -f "$new/explorer3000.desktop" ] || exit 3
        case "$name" in
          explorer3000*|Explorer3000*) ;;
          *)
            for entry in "$app"/* "$app"/.[!.]* "$app"/..?*; do
              [ -e "$entry" ] || [ -L "$entry" ] || continue
              [ "${entry##*/}" = .directory ] || [ -e "$new/${entry##*/}" ] || exit 6
            done ;;
        esac
        chmod a+x "$new/explorer3000"
        if ! mv --exchange -T "$new" "$app" 2>/dev/null; then
          mv "$app" "$old"
          if ! mv "$new" "$app"; then
            mv "$old" "$app"
            exit 4
          fi
          rm -rf "$old"
        fi
        """;
}
