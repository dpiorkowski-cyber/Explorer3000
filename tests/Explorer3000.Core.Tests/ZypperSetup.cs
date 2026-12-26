namespace Explorer3000.Core.Tests;

/// <summary>
/// Przygotowanie kontenera openSUSE. Domyślne repozytoria kierują każdy plik na inny serwer lustrzany. Gdy sieć blokuje
/// jeden z nich i podstawia własną stronę, zypper zgłasza błędną sumę kontrolną i raz pomija repozytorium, a raz nie.
/// Dlatego kontenery pobierają wszystko z głównego serwera plików openSUSE, a chwilowy błąd kończy się kolejną próbą.
/// Kod 106 (pominięte jedno repozytorium, pakiety zainstalowane) program też uznaje za powodzenie
/// (<see cref="Explorer3000.Services.UpdateCommands.Succeeded"/>). To, czy pakiety naprawdę są, sprawdza dalej sam test.
/// </summary>
static class ZypperSetup
{
    /// <summary>
    /// Repozytoria z głównego serwera plików zamiast z luster. Leap trzyma adres w repoindex.xml i z niego odtwarza pliki
    /// .repo. To samo jest w <c>release-smoke/prepare.sh</c>.
    /// </summary>
    public const string MainServer =
        "for f in /etc/zypp/repos.d/*.repo /usr/share/zypp/local/service/*/repo/*repoindex.xml; do if [ -f \"$f\" ]; then " +
        "sed -i -E 's#https?://(download|cdn)[.]opensuse[.]org#https://downloadcontentcdn.opensuse.org#g' \"$f\"; fi; done; ";

    /// <summary>Polecenie: <c>Install + "pakiet pakiet" + Retry</c> (stałe, żeby pasowały do InlineData).</summary>
    public const string Install = MainServer + "for i in 1 2 3 4 5; do rc=0; zypper --non-interactive --gpg-auto-import-keys install ";

    public const string Refresh = MainServer + "for i in 1 2 3 4 5; do rc=0; zypper --non-interactive --gpg-auto-import-keys refresh";

    public const string Retry = " >/dev/null || rc=$?; case $rc in 0|106) break ;; esac; sleep 10; done; case $rc in 0|106) ;; *) exit $rc ;; esac";
}
