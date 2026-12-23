# Tłumaczenie na angielski: zasady i słowniczek

Kluczem w słowniku jest polski tekst z kodu (`L.T("…")`), wartością tekst angielski. Słowniki: `en/<obszar>.json`
(jeden na obszar programu, ładowane wszystkie; ten sam klucz w dwóch plikach - wygrywa pierwszy alfabetycznie,
więc tłumaczenia wspólnych napisów trzymaj w `common.json`).

Gdy tłumaczenie zależy od systemu (np. „Ten komputer”: This PC / Computer, „Dysk lokalny”: Local Disk / Local drive),
wpis idzie do `en/windows/*.json` i `en/linux/*.json`. Te pliki są ładowane tylko na swoim systemie i przed wspólnymi.
`tools/I18n check` sprawdza plik z projektu Windows ze słownikiem Windows, plik Linuksa ze słownikiem Linuksa, a plik z Core z oboma.
Ten sam polski tekst ma jedno tłumaczenie. Jeśli znaczenia się różnią, zmień polski tekst (np. „Połącz” / „Połącz grupy”).

## Zasady

- Styl jak w Windows 11 / GNOME po angielsku: krótko, rzeczowo, bez wykrzykników. Przyciski i pozycje menu
  wielką literą tylko na początku („Copy path”, nie „Copy Path”). Pozycja, która otwiera okno, kończy się „…”.
- Zachowuj: skróty klawiszowe (Ctrl+Shift+A, F2, Super+E), symbole (⚙ → ▾ ★ ⇄), nazwy programów i protokołów
  (SFTP, FTPS, Remmina, xdg-desktop-portal, Windows Terminal), polecenia i flagi (`explorer3000 --przywroc-menedzer`),
  nazwy plików i folderów technicznych (`.explorer3000-kosz`, `.e3k-part`, `bledy.log`, `config.json`).
- Polskie cudzysłowy „…” → angielskie “…”. Myślnik jak w źródle.
- Wzorce: `{0}`, `{1:N0}` muszą zostać (kolejność można zmienić). Liczebniki `Pl(n, "plik", "pliki", "plików")`:
  wartość `"file|files"` (jeden|wiele). Gdy polskie formy czasownika różnią się tylko liczbą, też `"x|y"`.
- Polski tekst budowany z kawałków (`"Usunięto " + n + " plików"`) przerób na `L.T($"Usunięto {n} plików")`,
  żeby po angielsku dało się ułożyć zdanie.
- Celowo bez tłumaczenia: komentarz `// i18n: bez tłumaczenia` w tej samej linii albo linię wyżej.

## Słowniczek

| Polski | English |
|---|---|
| obszar roboczy | workspace |
| panel (lista plików) | pane |
| układ paneli | pane layout |
| pasek boczny / Miejsca | sidebar / Places |
| Ten komputer | This PC (Windows), Computer (Linux) |
| folder domowy | home folder |
| Pobrane, Dokumenty, Pulpit, Obrazy | Downloads, Documents, Desktop, Pictures |
| Przypięte | Pinned |
| skrót (do pliku albo folderu) | shortcut |
| Ulubione | Favorites |
| Sieć | Network |
| Chmura | Cloud |
| Hosty / host | Hosts / host |
| baza hostów | host database |
| hasło główne | master password |
| zablokowana / odblokuj | locked / unlock |
| kopia zapasowa | backup |
| sposób połączenia | connection method |
| Programy połączeń | Connection programs |
| rodzaj (połączenia) | connection type |
| klucz serwera (SSH) | server key (host key w opisach technicznych) |
| odcisk klucza | fingerprint |
| klucze SSH | SSH keys |
| pęk kluczy | keyring |
| Menedżer poświadczeń | Credential Manager |
| Synchronizacja / zadanie / grupa | Sync / job / group |
| Panel synchronizacji | Sync dashboard |
| harmonogram | schedule |
| obustronna (synchronizacja) | two-way |
| podgląd (planu synchronizacji) | preview |
| Kosz | Recycle Bin (Windows), Trash (Linux i Core) |
| okno postępu kopiowania | copy progress window |
| kreator pierwszego uruchomienia | first-run wizard |
| Ustawienia | Settings |
| okienko podglądu | preview pane |
| Widok analityka | Analyst view |
| analiza zajętości | disk usage analysis |
| rozmiary folderów | folder sizes |
| porównanie folderów | folder comparison |
| zmiana nazw wielu plików | batch rename |
| menu kontekstowe | context menu |
| własne akcje menu | custom menu actions |
| okna otwierania i zapisu | open and save dialogs |
| pasek folderów | folder bar |
| domyślny eksplorator / menedżer plików | default file explorer / default file manager |
| działaj w tle | run in background |
| zasobnik / ikona przy zegarze | system tray / tray icon |
| Zawsze na wierzchu | Always on top |
| wersja testowa / kanał testowy | test version / test channel |
| oficjalne wydanie | official release |
| pliki ukryte / rozszerzenia nazw | hidden files / file name extensions |
| atrybuty / entropia / podpis | attributes / entropy / signature |
