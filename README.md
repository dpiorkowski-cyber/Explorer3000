# Explorer3000

Eksplorator plików dla Windows zbudowany wokół **obszarów roboczych**. Każdy obszar to zakładka na górnym pasku z własnym układem paneli, np. „Pobrane | Do wrzucenia | Backup” obok siebie. Jedno kliknięcie przełącza cały zestaw folderów. Nie ma drzewa po lewej, nie ma okienek otwierających się raz w karcie, a raz w nowym oknie.

## Funkcje

- **Obszary robocze na pasku zakładek.** Każdy obszar pamięta, gdzie byłeś w każdym panelu, także po zamknięciu aplikacji. Przycisk ⌂ wraca do folderu domowego panelu.
- **Szablony układu:** 2 kolumny, 3 kolumny, siatka 2x2, 1 duży + 2 mniejsze. Granice paneli przesuwasz myszką, układ się zapisuje.
- **Lista ze szczegółami:** foldery na górze, domyślnie najnowsze pliki pierwsze, kliknięcie w nagłówek zmienia sortowanie.
- **Przeciąganie między panelami:** zawsze przenosi, **Ctrl = kopiuj**. Przy kursorze widać etykietę „Przenieś do: …” / „Kopiuj do: …”. Upuszczenie na folder z listy wrzuca do tego folderu. Działa też z Explorerem i innymi programami.
- **Konflikty nazw w jednym oknie** dla całej operacji: Zastąp / Pomiń / Zachowaj oba / **Zastąp tylko starsze**. Przy przeciąganiu folderu do istniejącego folderu zawartość jest scalana.
- **Usuwanie:** Delete idzie do Kosza bez pytania, z paskiem „Cofnij” (Ctrl+Z działa przez 60 s). Shift+Delete usuwa trwale z potwierdzeniem. Na dyskach bez Kosza (sieciowe, pendrive'y) aplikacja zawsze pyta.
- **Motyw** jasny/ciemny jak w systemie (albo na sztywno), akcent #007063.

## Skróty

| Skrót | Akcja |
|---|---|
| Enter / dwuklik | Otwórz |
| Backspace, Alt+↑ | W górę |
| Alt+←, boczny przycisk myszy | Wstecz |
| Ctrl+C / Ctrl+X / Ctrl+V | Kopiuj / wytnij / wklej (zgodne z Explorerem) |
| Ctrl+Shift+C | Kopiuj ścieżkę jako tekst |
| Delete / Shift+Delete | Do Kosza / trwale |
| Ctrl+Z | Cofnij ostatnie usunięcie |
| F2 | Zmień nazwę |
| Ctrl+Shift+N | Nowy folder |
| F5 | Odśwież |
| Ctrl+1…9, Ctrl+Tab | Przełącz obszar roboczy |

Zakładki obszarów: **dwuklik** zmienia nazwę, **prawy klik** otwiera opcje (edycja układu i folderów domowych, duplikowanie, usuwanie), **przeciąganie** zmienia kolejność. Gdy przytrzymasz przeciągany plik nad zakładką, obszar się przełączy.

## Budowanie

Wymagany [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) i Windows 10/11.

```powershell
dotnet run
```

Jeden plik `.exe`:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

`--self-contained false` daje mały plik, ale wymaga zainstalowanego .NET 8 Desktop Runtime. Z `--self-contained true` exe działa wszędzie, ale waży ~150 MB.

## Konfiguracja

`%APPDATA%\Explorer3000\config.json` to czytelny JSON z obszarami, układami i folderami. Łatwo go zbackupować albo przenieść na inny komputer. Folder otworzysz z menu ⚙.

## Stack

C# / WPF (.NET 8) + [WPF-UI](https://github.com/lepoco/wpfui) (MIT).

## Licencja

MIT, zobacz [LICENSE](LICENSE).
