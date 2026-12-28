# Explorer3000 3.0.1: co nowego

Mała poprawka po 3.0.0: wygodniejszy skrót palety poleceń i pewniejsze powiadomienia. Działa tak samo w Linuksie i w Windows, wyjątki są opisane.

- **Paleta poleceń pod Ctrl+K**, tak jak w wielu innych programach. Ctrl+Shift+P dalej działa. Jeśli Ctrl+K masz przypisany do czegoś innego, zostaje Twój skrót.
- **Powiadomienie o nowych wspólnych ustawieniach** przychodzi teraz także wtedy, gdy baza hostów jest zablokowana, a plik z drugiego komputera dotarł z opóźnieniem. Wcześniej program czasem milczał aż do odblokowania bazy. Zadziała po pierwszej synchronizacji w nowej wersji.
- **Powiadomienie nie przepada**, gdy system akurat nie mógł go pokazać, na przykład przy ponownym uruchamianiu Plasmy albo gdy plik był zajęty przez program chmury. Program próbuje jeszcze raz, coraz rzadziej. Gdy system odmówił, powód jest w dzienniku błędów.
- **Linux: powiadomienia o skryptach, synchronizacji i zaległych zadaniach** zostają w historii powiadomień Plasmy, tak jak te o dyskach.
- **Ulubione: plik, który już tam jest.** Gdy przeciągniesz go drugi raz, program pokaże go na liście, także w zwiniętej grupie, i napisze, gdzie leży. Wcześniej nie działo się nic.
- **Linux: skrypt bez prawa wykonywania w Ulubionych.** Po kliknięciu program mówi, czego brakuje, i pyta: nadać prawo i uruchomić, czy otworzyć w edytorze.
- **Linux: skrypty `.sh` bez KDE i GNOME**, na przykład w Hyprlandzie: otwierają się w Twoim domyślnym edytorze tekstu. Na nowszych systemach program pytał o wybór programu.

---

# Explorer3000 3.0.1: what's new

A small update after 3.0.0: a handier shortcut for the command palette and more reliable notifications. It works the same on Linux and Windows, exceptions are noted.

- **Command palette on Ctrl+K**, as in many other programs. Ctrl+Shift+P still works. If you assigned Ctrl+K to something else, your shortcut stays.
- **The notification about new shared settings** now also comes when the host vault is locked and the file from the other computer arrived late. Before, the program sometimes stayed silent until the vault was unlocked. It takes effect after the first sync in the new version.
- **A notification no longer gets lost** when the system could not show it at that moment, for example while Plasma was restarting or while the cloud program was using the file. The program tries again, less and less often. If the system refused, the reason is in the error log.
- **Linux: notifications about scripts, sync and overdue jobs** stay in Plasma's notification history, like the ones about drives.
- **Favorites: a file that is already there.** If you drag it in again, the program shows it on the list, also inside a collapsed group, and says where it is. Before, nothing happened.
- **Linux: a script without execute permission in Favorites.** When you click it, the program says what is missing and asks: grant the permission and run it, or open it in an editor.
- **Linux: `.sh` scripts without KDE or GNOME**, for example on Hyprland, open in your default text editor. On newer systems the program asked you to pick an application.
