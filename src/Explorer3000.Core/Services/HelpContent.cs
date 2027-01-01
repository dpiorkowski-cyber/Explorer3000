namespace Explorer3000.Services;

/// <summary>
/// Treść okna Pomoc (⚙ → Pomoc): najważniejsze funkcje i jak z nich korzystać. Wspólna dla Windows i Linuxa,
/// różnice wybiera <paramref name="windows"/>. Każdy temat to tytuł i punkty; skróty osobno jako tabela.
/// </summary>
public static class HelpContent
{
    public sealed record Topic(string Title, IReadOnlyList<string> Points);

    public static IReadOnlyList<Topic> Topics(bool windows)
    {
        var list = new List<Topic>
        {
            new(L.T("Obszary robocze"), new[]
            {
                L.T("Każda zakładka na górnym pasku to obszar z własnym układem paneli i folderami, np. „Pobrane | Do wrzucenia | Backup”. Jedno kliknięcie przełącza cały zestaw."),
                L.T("Dwuklik na zakładce zmienia nazwę, prawy klik otwiera opcje (układ, foldery domowe, duplikowanie, usuwanie), przeciąganie zmienia kolejność."),
                L.T("Przytrzymaj przeciągany plik nad zakładką, a obszar się przełączy."),
                L.T("⌂ w panelu wraca do jego folderu domowego. Obszary pamiętają, gdzie byłeś, także po zamknięciu aplikacji."),
            }),
            new(L.T("Układ paneli"), new[]
            {
                L.T("12 szablonów (od 1 panelu do 3x3) wybierasz z miniaturek albo skrótem Ctrl+Shift+← / →."),
                L.T("Granice paneli przesuwasz myszką. Panele odłożone przy zmianie na mniejszy układ wracają ze swoimi folderami."),
            }),
            new(L.T("Pasek boczny i przypięte foldery"), new[]
            {
                L.T("Ten komputer (dyski i pendrive'y), folder użytkownika i sekcja Przypięte. Kliknięcie otwiera folder w aktywnym panelu."),
                L.T("Folder przypinasz prawym klikiem (Przypnij do paska bocznego) albo przeciągając go na „Przypięte”. Kolejność zmieniasz przeciąganiem."),
                L.T("Pliki można upuszczać prosto na foldery z paska. Ctrl+B chowa i pokazuje pasek."),
            }),
            new(L.T("Kopiowanie, przenoszenie, cofanie"), new[]
            {
                L.T("Przeciąganie w obrębie jednego dysku albo jednego serwera przenosi (z Ctrl kopiuje), na inny dysk, udział sieciowy albo serwer kopiuje (z Shift przenosi). Etykieta przy kursorze mówi, co się stanie."),
                L.T("Skrót do pliku albo folderu: prawy klik → „Utwórz skrót” (Ctrl+M) tworzy go obok. W innym folderze: skopiuj plik i wybierz tam „Wklej skrót” (Ctrl+Shift+M) albo przeciągnij go z Ctrl+Shift. Usunięcie skrótu nie rusza oryginału, a Ctrl+Z usuwa utworzone skróty."),
                windows
                    ? L.T("Skrót to plik .lnk, taki sam jak z Eksploratora. Skrót do folderu otwiera się w panelu. Na serwerze SFTP powstaje dowiązanie symboliczne.")
                    : L.T("Skrót to dowiązanie symboliczne, więc działa w każdym programie, także na serwerze SFTP. Możesz go przenieść gdzie indziej, ale po przeniesieniu oryginału przestanie działać. Dyski FAT i exFAT nie mają dowiązań."),
                L.T("Konflikty nazw rozstrzygasz raz dla całej operacji: Zastąp / Pomiń / Zachowaj oba / Zastąp tylko starsze."),
                L.T("Przeniesienie na inny dysk folderu, w którym jest podłączony inny dysk albo serwer, najpierw o to pyta: można przenieść resztę (punkt podłączenia i foldery na drodze do niego zostają) albo anulować. Na podłączonym dysku nic nie jest ruszane."),
                windows
                    ? L.T("Delete przenosi do Kosza bez pytania, Shift+Delete usuwa trwale (z potwierdzeniem).")
                    : L.T("Delete przenosi do Kosza (tego samego co w Dolphinie, Nautilusie i Nemo) bez pytania, Shift+Delete usuwa trwale (z potwierdzeniem). „Kosz” w panelu bocznym (pod folderami użytkownika) pokazuje zawartość: Przywróć, Usuń trwale (Delete), Opróżnij kosz; pliki upuszczone na Kosz trafiają do kosza."),
                L.T("Ctrl+Z cofa przeniesienie, kopiowanie, usunięcie i zmianę nazwy (do 20 operacji wstecz). Ctrl+Y ponawia cofniętą."),
                L.T("F2 przy kilku zaznaczonych otwiera zmianę nazw: wzór z numerem {n} i datą {date}, znajdź i zamień, wielkość liter, podgląd na żywo. Gdy nowa nazwa jest zajęta przez inny plik (np. „pc (1).txt” → „pc.txt”), w kolumnie Uwagi jest „nazwa zajęta, zastąp starszy”: starszy z dwóch idzie do kosza, nowszy zostaje pod tą nazwą (Ctrl+Z cofa). To samo pytanie pojawia się przy zmianie nazwy jednego pliku."),
                L.T("Oko na górnym pasku (Ctrl+H) pokazuje pliki ukryte, przygaszone. Tam też schowasz rozszerzenia nazw i włączysz okienko podglądu (Alt+P): obraz, tekst, miniatura PDF lub filmu, liczba elementów folderu. „Rozmiary folderów” liczy w tle rozmiar każdego folderu na liście (F5 liczy od nowa)."),
                L.T("Windows: gdy inny program otworzy okno wyboru pliku (np. „Prześlij plik” w przeglądarce), nad nim pojawia się pasek z folderami otwartymi w Explorer3000 i przypiętymi. Klik przenosi okno do tego folderu. Wyłączysz go w ustawieniach (⚙)."),
                L.T("Porównanie folderów: przycisk ⇄ na górnym pasku porównuje foldery dwóch ostatnio klikniętych paneli (▾ obok: wybór na miniaturze układu), a prawy klik → Porównaj… dwa zaznaczone foldery (albo pliki) albo element zaznaczony w jednym panelu z zaznaczonym w drugim. Lista pokazuje, co jest tylko po lewej, tylko po prawej i co się różni (rozmiar, data, na życzenie zawartość)."),
            }),
            new(L.T("Duże operacje, sumy i wcześniejsze wersje"), new[]
            {
                L.T("Ctrl+J otwiera okno operacji: postęp, prędkość, „Wstrzymaj” i „Wznów”. Kilka dużych kopiowań na ten sam wolny dysk (USB, talerzowy) czeka na siebie w kolejce, małe ruszają od razu."),
                L.T("Kopiowanie albo przenoszenie przerwane przez zamknięcie programu lub zanik prądu można dokończyć: po starcie program pyta o nie i pomija to, co już jest na miejscu."),
                L.T("Sumy kontrolne: „Utwórz listę sum” w menu prawego przycisku zapisuje plik SHA256SUMS dla zaznaczonych, a otwarcie takiej listy sprawdza, czy pliki się nie zmieniły i czy żadnego nie brakuje."),
                windows
                    ? L.T("„Wcześniejsze wersje…” (prawy klik) pokazują ten plik albo folder z kopii restic i z synchronizacji, która zachowuje wersje. Wersję można obejrzeć (Spacja), przywrócić obok albo zastąpić nią obecny plik: obecny trafia wtedy do kosza i wraca po Ctrl+Z.")
                    : L.T("„Wcześniejsze wersje…” (prawy klik) pokazują ten plik albo folder z migawek btrfs, z kopii restic i z synchronizacji, która zachowuje wersje. Wersję można obejrzeć (Spacja), przywrócić obok albo zastąpić nią obecny plik: obecny trafia wtedy do kosza i wraca po Ctrl+Z."),
            }.Concat(windows ? Array.Empty<string>() : new[]
            {
                L.T("Na btrfs i XFS kopia na tym samym dysku powstaje od razu i nie zajmuje miejsca, dopóki pliki się nie zmienią. Pliki rzadkie (np. obrazy maszyn wirtualnych) nie rosną przy kopiowaniu."),
                L.T("Gdy brakuje uprawnień, „Zrób to jako administrator” wykonuje tę jedną operację po podaniu hasła."),
                L.T("Dwuklik na obrazie dysku (.img, .dd, .raw) otwiera go w panelu tylko do odczytu, bez hasła."),
            }).ToArray()),
            new(L.T("Porządki na starym dysku"), new[]
            {
                L.T("„Porządki w tym folderze…” (prawy klik) zaczynają od raportu z kilkoma propozycjami: co masz już gdzie indziej, co jest śmieciem po systemie, których filmów i dużych plików dawno nie używasz, a co jest tylko tutaj. „Pokaż te pliki” otwiera listę do propozycji. „Porównaj z” wskazuje miejsca, w których masz pliki uporządkowane."),
                L.T("Na liście wybierasz: zostaw (1), przenieś albo skopiuj (2), do kwarantanny (3), bez decyzji (0), a Spacja pokazuje podgląd. Decyzja obejmuje zaznaczone pola po lewej (klawisz X), a gdy żadne nie jest zaznaczone, podświetlone wiersze. Nic się nie dzieje, dopóki nie klikniesz „Wykonaj plan…”. Decyzje są zapamiętane, więc można skończyć innego dnia."),
                L.T("Usunięte pliki idą do kwarantanny w tym samym folderze i da się je stamtąd przywrócić. Miejsce na dysku zwalnia dopiero „Opróżnij kwarantannę…”. Przy przenoszeniu na inny dysk program porównuje kopię z oryginałem, zanim go usunie, a na koniec zapisuje raport."),
                L.T("„Zapisz raport…” tworzy krótki tekst i obok tabelę ze wszystkimi plikami. „Dopytaj model” prosi lokalny model AI (np. Lemonade, llama.cpp, Ollama) o jedno zdanie do każdej propozycji. Jest wyłączony, dopóki go nie włączysz, i dostaje liczby oraz nazwy największych folderów i plików, nigdy treść."),
            }),
            new(L.T("Archiwa jak foldery"), new[]
            {
                L.T("Dwuklik na archiwum (zip, 7z, rar, tar, tar.gz, tar.xz, tar.bz2) otwiera je w panelu jak folder; z zainstalowanym 7-Zip także iso, cab, wim i inne. Archiwum w archiwum też się otwiera."),
                L.T("Archiwa są tylko do odczytu: kopiowanie, przeciąganie i Ctrl+C / Ctrl+V z archiwum wypakowują pliki (konflikty, postęp i Ctrl+Z jak zwykle). Do środka archiwum nie da się nic dodać, usunąć ani zmienić nazwy."),
                L.T("Archiwum z hasłem (zip AES, 7z) pyta o hasło od razu przy wejściu i pamięta je tylko do zamknięcia programu. Plik otwierany z archiwum to kopia tymczasowa."),
                L.T("Prawy klik w archiwum: Wypakuj do drugiego panelu, Wypakuj całe archiwum obok, Zamknij archiwum. Na zwykłych plikach: „Spakuj…” (zip, tar.gz, a z 7-Zip także 7z) i „Wypakuj do folderu”. Archiwum na serwerze najpierw się pobiera."),
                L.T("„Spakuj…” tworzy archiwum z zaznaczonych plików. Kompresja wybiera między szybkością a wielkością pliku. Z programem 7-Zip można ustawić hasło: w zip nazwy plików dalej widać, w 7z są ukryte. Zapomnianego hasła nie da się odzyskać."),
                L.T("Gdy w zaznaczonych folderach są skróty do innych plików (dowiązania symboliczne), okno „Spakuj” pokazuje opcję „Dodaj też skróty”. Do archiwum trafia sam skrót, a nie plik, do którego prowadzi. Przy wypakowywaniu program odtwarza tylko te skróty, które prowadzą do plików z tego samego archiwum."),
            }),
            new(L.T("Widok miniatur"), new[]
            {
                L.T("Przycisk obok lupy w nagłówku panelu przełącza listę i miniatury. Wybór program pamięta dla każdego folderu osobno, domyślnie wszędzie jest lista."),
                windows
                    ? L.T("Miniatury jak w Eksploratorze Windows: zdjęcia, PDF, filmy; inne pliki mają ikonę typu. Rozmiar 64-256 px suwakiem w nagłówku, Ctrl+kółkiem myszy albo Ctrl +/-, jeden dla całego programu.")
                    : L.T("Miniatury z bufora pulpitu (te same co w Nemo, także filmy i PDF), a obrazy program zmniejsza sam; inne pliki mają ikonę typu. Rozmiar 64-256 px suwakiem w nagłówku, Ctrl+kółkiem myszy albo Ctrl +/-, jeden dla całego programu. Folder z ponad 4000 elementów zostaje listą."),
                L.T("Na serwerze miniatury obrazów wymagają pobrania plików, więc są wyłączone; włącza je prawy klik → „Pobieraj miniatury obrazów w tym folderze” (obrazy do 25 MB, zapamiętane dla folderu)."),
                L.T("Menu, skróty, przeciąganie i upuszczanie na foldery działają w siatce tak jak w liście; zmiana nazwy otwiera okienko z nazwą."),
            }),
            new(L.T("Ulubione pliki"), new[]
            {
                L.T("Gwiazdka przy prawej krawędzi okna (Ctrl+Shift+B) pokazuje panel ulubionych i synchronizacji."),
                L.T("Plik dodajesz prawym klikiem (Dodaj do ulubionych), skrótem Ctrl+D albo przeciągając go na panel. Kliknięcie otwiera plik, a skrypt uruchamia (▶)."),
                L.T("Domyślnie to tylko link do oryginału. „Zachowaj kopię” (prawy klik na pozycji) trzyma kopię zapasową, odświeżaną po zmianie pliku. Gdy oryginał zniknie, otworzy się kopia."),
                L.T("Kolejność zmieniasz przeciąganiem. Nagłówek „Ulubione” zostaje na górze przy przewijaniu."),
                L.T("Grupy: przycisk „Nowa grupa” po prawej w nagłówku (albo prawy klik na nagłówku) tworzy grupę, a „Przenieś do grupy” w menu pliku przenosi go bez przeciągania. Plik przeciągnięty na grupę trafia do niej, grupa przeciągnięta na środek innej grupy staje się podgrupą, a na jej górną lub dolną krawędź - staje przed nią albo za nią. Kliknięcie grupy ją zwija, strzałki w nagłówku zwijają i rozwijają wszystkie. Usunięcie grupy nie usuwa plików z ulubionych."),
            }),
            new(L.T("Synchronizacja folderów"), new[]
            {
                L.T("Dół panelu ulubionych: uproszczony FreeFileSync. Zielona belka zmienia podział, kliknięcie w „Synchronizacja” zwija sekcję."),
                L.T("Rodzaje: lustrzana → (prawy folder staje się kopią lewego), obustronna ⇄ (zmiany i usunięcia z obu stron, wygrywa nowszy), scalanie ⇉ (brakujące pliki w obie strony, wygrywa nowszy, nic nie jest usuwane) i uaktualnij ↗ (tylko nowe i nowsze pliki z lewej, nic nie jest usuwane)."),
                L.T("Kliknięcie w zadanie otwiera edycję, ▶ pokazuje podgląd zmian i synchronizuje. Kolejność zmieniasz przeciąganiem."),
                L.T("Prawy klik na folderze → Dodaj do synchronizacji tworzy zadanie z kopią do domyślnego katalogu (dwa takie katalogi ustawiasz w „Więcej” w nagłówku sekcji → Ustawienia synchronizacji)."),
                L.T("Po synchronizacji „Pokaż raport” wyświetla podsumowanie i dziennik (co po kolei zrobiono, błędy na górze). Prawy klik na zadaniu → Pokaż log: wszystkie uruchomienia, też z harmonogramu, najnowsze na górze (plik Markdown)."),
                L.T("„+” → Importuj z FreeFileSync przenosi zadania z plików .ffs_gui / .ffs_batch."),
                L.T("Folder po każdej stronie pary może leżeć na serwerze (SFTP, FTP, FTPS): „…” przy polu → Serwer, potem dopisz ścieżkę. Usunięte i nadpisane pliki na serwerze trafiają do .explorer3000-kosz/<data> w folderze pary (czyszczone po 30 dniach). Harmonogram łączy się tylko z zapamiętanym hasłem i potwierdzonym kluczem serwera. Serwer FTP bez poleceń MLSD i MFMT jest porównywany tylko po rozmiarze."),
                windows
                    ? L.T("Harmonogram: dowolnie wiele terminów (codziennie, co tydzień, co X godzin / minut, przy logowaniu). Zadanie trafia do Harmonogramu zadań Windows (folder \\Explorer3000\\) i biegnie bez okna.")
                    : L.T("Harmonogram: dowolnie wiele terminów (codziennie, co tydzień, co X godzin / minut, przy logowaniu). Zadanie trafia do timerów systemd użytkownika - termin przegapiony, gdy komputer był wyłączony, wykona się raz po włączeniu (bez systemd: crontab, bez nadrabiania); „przy logowaniu” do autostartu. Biegnie bez okna."),
                (windows ? L.T("Usunięte i nadpisane pliki trafiają do Kosza.") + " " + L.T("Gdy Kosz dysku jest wyłączony albo plik jest większy niż jego limit, Windows usuwa go na stałe: podgląd mówi, ile plików to dotyczy.") : L.T("Usunięte i nadpisane pliki trafiają do Kosza (tego samego co w Nemo/Nautilusie).")) + " " + L.T("Gdy jedna strona jest nagle pusta (np. odłączony dysk), synchronizacja się wstrzymuje. Jeśli to zamierzone, w oknie podglądu jest „Synchronizuj mimo to”. Harmonogram w takiej sytuacji zawsze pomija parę."),
                L.T("Wersjonowanie: w oknie zadania „Usunięte i zastąpione pliki → Do folderu wersji” - zamiast do kosza każda stara wersja trafia do folderu wersji z datą w nazwie (np. plan.xlsx 2026-12-17 153012.xlsx), obok poprzednich. Puste pole folderu = .explorer3000-wersje w synchronizowanym folderze; wersje starsze niż podana liczba dni są usuwane. We wskazanym folderze każde zadanie ma własny podfolder, więc jeden folder może służyć kilku zadaniom."),
                L.T("„Uwzględnij tylko”: synchronizowane są tylko pasujące pliki i foldery (np. *.jpg albo \\Dokumenty\\), reszta nie jest ani kopiowana, ani usuwana. Pusta lista = wszystko; wykluczenia działają dalej."),
            }),
            new(L.T("Kopie zapasowe"), new[]
            {
                L.T("Polecenia przed i po (okno zadania): program z argumentami, bez powłoki, z limitem czasu. Błąd „przed” wstrzymuje przebieg; „po” dostaje wynik w zmiennej E3K_RESULT (ok / errors / held / cancelled). Hasła podawaj przez plik albo zmienną środowiska, nie w argumentach - argumenty trafiają do raportu."),
                L.T("Raport zadań (Panel synchronizacji → Raport zadań): wszystkie zadania z ustawieniami, ostatnią udaną kopią i wynikiem, zapisywany jako zadania.md."),
                L.T("Remote rclone jako folder pary: ☁ przy polu folderu wpisuje rclone:nazwa:ścieżka - program woła rclone bez montowania, z limitami zapytań. „Dane wrażliwe”: do chmury tylko przez remote typu crypt (inny = para wstrzymana)."),
                L.T("Lista „Zadanie:” w oknie zadania wybiera rodzaj: synchronizacja folderów albo kopia - repozytorium restic") + (windows ? "." : L.T(", migawki btrfs (snapper) i maszyna wirtualna libvirt.")) + " " + L.T("Kopie korzystają z harmonogramu, historii, raportu i poleceń przed / po; ▶ uruchamia je od razu, bez podglądu. Stare kopie: 7 dziennych, 4 tygodniowe, 6 miesięcznych (do zmiany)."),
                L.T("Kopia restic: wybierasz foldery, miejsce na kopię (folder, sftp:, rclone:, s3:…) i hasło, które trafia do magazynu haseł systemu. Kopia jest zaszyfrowana, więc zapisz hasło także poza komputerem. Prawy klik na zadaniu → „Przywróć z kopii…” przywraca wybraną kopię do folderu."),
            }.Concat(windows ? Array.Empty<string>() : new[]
            {
                L.T("Migawki btrfs wymagają pomocnika roota: raz sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user <login> --source / --target <folder na dysku kopii> (skrypt do przejrzenia). Pomocnik robi tylko operacje na migawkach w miejscach z /etc/explorer3000/root-helper.conf; z --user działa też z harmonogramu bez hasła."),
                L.T("„Migawki btrfs (snapper)”: najnowsza migawka snappera trafia na dysk kopii (btrfs send / receive), przyrostowo od poprzedniej. „Czytaj źródło z migawki btrfs” (opcja zadania folderowego, lustro i aktualizacja): kopia stanu z jednej chwili, migawka znika po przebiegu."),
                L.T("„Maszyna wirtualna (libvirt)”: tylko wyłączona maszyna - definicja, dyski i NVRAM do <folder>/<maszyna>/<data>. Wyłączenie i ponowne włączenie: polecenia przed / po, np. virsh shutdown --mode acpi i virsh start."),
            }).ToArray()),
            new(L.T("Wyszukiwanie"), new[]
            {
                L.T("Ctrl+F albo po prostu zacznij pisać: filtr w bieżącym folderze, a dalej szukanie w podfolderach."),
                windows
                    ? L.T("Z uruchomionym Everything szukanie obejmuje natychmiast cały komputer.")
                    : L.T("Z zainstalowanym plocate szukanie obejmuje cały komputer."),
                L.T("Zasięg „W treści plików” szuka tekstu w zawartości plików bieżącego folderu i podfolderów, bez rozróżniania wielkości liter. Szuka sam od 3 znaków, chwilę po ostatnim naciśnięciu klawisza; krótszy tekst - po naciśnięciu Enter (Enter zawsze startuje od razu). Czyta pliki tekstowe do 20 MB (kodowanie UTF-8, UTF-16 albo Windows-1250; binarne są pomijane) i dokumenty docx, xlsx, pptx, odt, ods i odp do 100 MB, gdzie linia to akapit albo wiersz arkusza. Wyniki pojawiają się w trakcie, kolumna „Trafienie” pokazuje numer linii i fragment. Na serwerach (SFTP, FTP, WebDAV) niedostępne - trzeba by pobrać wszystkie pliki."),
            }.Concat(windows ? Array.Empty<string>() : new[]
            {
                L.T("PDF też jest przeszukiwany, jeśli są pakiety poppler i bubblewrap; obcy plik czyta się w piaskownicy bez sieci."),
            }).Append(
                L.T("Obok nazwy można wpisać filtry, np. typ:pdf rozmiar:>100MB data:tydzień (także typ:obraz, typ:kod, data:2026-03, data:<2025-01-01). Przycisk „Filtry” dopisuje je z menu, a „Zapisz wyszukiwanie…” w tym samym menu dodaje je do paska bocznego (prawy klik: zmień nazwę albo usuń)."))
            .Concat(windows ? Array.Empty<string>() : new[]
            {
                L.T("Etykiety i komentarz pliku (menu prawego przycisku → „Etykiety i komentarz…”) są te same co w Dolphinie. Widać je przy nazwie i w okienku podglądu, a filtr etykieta:praca (albo etykieta:praca,dom - którakolwiek) zostawia pasujące."),
            }).ToArray()),
            new(L.T("Widok analityka"), new[]
            {
                L.T("Ctrl+Shift+A: sumy kontrolne, podpis cyfrowy, pochodzenie pliku, entropia i inne kolumny. Kolumny wybierasz przyciskiem z kolumnami w nagłówku panelu albo prawym klikiem na nagłówku listy - osobno dla każdego panelu. W wąskim panelu Data modyfikacji i Typ chowają się same (w menu: „ukryta - panel za wąski”)."),
                L.T("Liczone w tle tylko dla widocznych plików, bez zapytań do internetu. F9 liczy dla zaznaczonych, także dużych plików."),
                L.T("Prawy klik na folderze albo dysku → Analizuj zajętość…: drzewo folderów od największego (liczone na żywo), dwuklik zagłębia się w folder, pod spodem największe pliki i typy plików."),
                L.T("Analiza zajętości → „Raport do czatu AI…” (na dole okna albo prawy klik na folderze): tekst do wklejenia w Claude albo inny model językowy, który podpowie, co posprzątać. Zawiera drzewo największych folderów, największe i dawno nieużywane pliki oraz rozpoznane node_modules, cache, pliki tymczasowe, kopie, kosz, maszyny i archiwa w Pobranych. Najpierw widać podgląd - można w nim zmienić długość i głębokość drzewa i włączyć szukanie duplikatów - potem „Kopiuj” albo „Zapisz .md…”; program nigdzie go nie wysyła."),
                L.T("Raport do czatu AI zawiera nazwy plików i folderów, ale nie ich treść. „Anonimizuj nazwy” zamienia je na numery i zostawia rozszerzenia oraz nazwy techniczne. Datę ostatniego otwarcia plików raport podaje tylko wtedy, gdy dysk ją zapisuje (nie z opcją noatime ani przy wyłączonym zapisie w Windows)."),
                L.T("Duplikaty: prawy klik na folderze (także na kilku zaznaczonych) → Znajdź duplikaty…, albo przycisk analizy zajętości na górnym pasku → Duplikaty. W oknie można dodać więcej folderów. Pliki o identycznej treści (ten sam rozmiar i SHA-256) są w grupach z miejscem do odzyskania; puste pliki, dowiązania i foldery chmury są pomijane. Pliki ukryte są pomijane, chyba że zaznaczysz „Uwzględnij pliki ukryte” (niezależnie od „Pokaż ukryte”; działa przy następnym szukaniu). Twarde dowiązania (kilka nazw tego samego pliku na dysku) to jeden plik, nie duplikat - w grupie jest tylko jedna z tych nazw."),
                L.T("Domyślnie zostaje najstarszy plik z grupy, a kopie są zaznaczone; do wyboru „zostaw najnowszy” i „zostaw w wybranym folderze”, pola wyboru zmienisz też ręcznie (spacja). Zaznaczone trafiają tylko do Kosza (Ctrl+Z cofa), a z każdej grupy zawsze zostaje co najmniej jedna kopia."),
            }),
            new(L.T("Serwery SFTP i FTP"), new[]
            {
                L.T("Pasek boczny → Hosty → Nowy host…: adres, użytkownik, plik klucza i sposoby połączenia - pliki (SFTP, FTPS, FTP), terminal SSH, pulpit zdalny (RDP), VNC, strona WWW, własny program. Folder serwera otwiera się w panelu jak zwykły folder."),
                L.T("Hosty: grupy z ukośnikiem w nazwie (np. Klienci/ACME) zwijają się kliknięciem, pole „Szukaj hosta…” filtruje po nazwie, adresie, użytkowniku, grupie i notatkach. Kliknięcie hosta otwiera pliki, a bez nich terminal SSH; prawy klik pokazuje wszystkie sposoby, edycję, duplikat i usuwanie. Zielona kropka = połączono."),
                (windows
                    ? L.T("Terminal SSH otwiera nową kartę Windows Terminal (bez niego konsolę z ssh.exe).")
                    : L.T("Terminal SSH otwiera terminal systemu (gnome-terminal, konsole, xfce4-terminal…).")) + " " +
                L.T("O hasło pyta ssh w terminalu, zna serwery z własnego known_hosts. W panelu serwera SFTP prawy klik → „Terminal SSH tutaj” otwiera ssh od razu w tym folderze."),
                (windows
                    ? L.T("Import hostów: prawy klik na „Hosty” → z ~/.ssh/config albo z PuTTY (klucze .ppk trzeba wyeksportować w PuTTYgen).")
                    : L.T("Import hostów: prawy klik na „Hosty” → z ~/.ssh/config albo z Remminy.")) + " " +
                L.T("Podgląd z polami wyboru; hosty trafiają do grupy „Import”, hasła nie są importowane. Połączenia zapisane przed wersją z sekcją Hosty przenoszą się do niej same."),
                L.T("WebDAV (Nextcloud, Synology, Hetzner Storage Box, dysk WebDAV z udostępnienia Explorer3000): sposób „Pliki (WebDAV)”, adres https://…, a w „Folder startowy” ścieżka, np. /remote.php/dav/files/użytkownik dla Nextcloud. Adres https:// wpisany w pasek ścieżki proponuje zapisanie takiego połączenia. Po zwykłym HTTP hasło idzie metodą Digest, a jawnym tekstem (Basic) tylko do serwera w sieci lokalnej."),
                L.T("SFTP (SSH) i FTPS są szyfrowane. Zwykły FTP przesyła hasło i pliki jawnym tekstem - tylko w zaufanej sieci domowej. FTP i FTPS pozwalają też logować się anonimowo."),
                L.T("Logowanie SFTP „Automatycznie” działa jak ssh: ~/.ssh/config (alias uzupełnia adres, port, użytkownika i klucz), klucze z agenta SSH (SSH_AUTH_SOCK - klucz z hasłem bez pytania), klucze z ~/.ssh, na końcu hasło konta. Można też wybrać sam „Agent SSH”, „Klucz z pliku” albo „Hasło”. Hasła do kluczy program zapisuje tylko na życzenie, w pęku kluczy."),
                L.T("Klucz serwera SFTP jest sprawdzany w ~/.ssh/known_hosts, jak w terminalu. Nieznany: porównaj odcisk SHA256 - po zgodzie trafi do known_hosts. Zmieniony: ostrzeżenie ze starym i nowym odciskiem, zgoda dopiero po zaznaczeniu, że nowy odcisk sprawdzono na serwerze."),
                L.T("FTPS: certyfikat zaufany przez system przechodzi bez pytań. Samopodpisany (np. na NAS-ie) - porównaj odcisk SHA256 z serwerem; po zaufaniu zostaje zapamiętany, a inny certyfikat zablokuje połączenie."),
                windows
                    ? L.T("Hasła są w Menedżerze poświadczeń Windows, nigdy w pliku konfiguracji. Prawy klik na hoście: zapomnij hasło, rozłącz, edytuj.")
                    : L.T("Hasła są w pęku kluczy systemu (Secret Service), nigdy w pliku konfiguracji. Prawy klik na hoście: zapomnij hasło, rozłącz, edytuj."),
                L.T("Kopiowanie i przenoszenie między dyskiem a serwerem: Ctrl+C / Ctrl+V albo przeciąganie (domyślnie kopia, z Shift przeniesienie). Usuwanie z serwera jest trwałe."),
                L.T("Długie kopiowanie, usuwanie i pobieranie pliku pokazują kartę postępu w prawym dolnym rogu. „Przerwij” zatrzymuje operację bez połówek plików; jeśli przerwano zastępowanie istniejącego pliku, program o tym powie. Przerwane przenoszenie zostawia oryginały na miejscu."),
                L.T("Plik z serwera otwiera się jako kopia; po zapisaniu zmian aplikacja zapyta, czy wysłać go z powrotem."),
                L.T("Klucze SSH: prawy klik na „Hosty” albo na hoście → Klucze SSH…, albo „Klucze…” w oknie hosta. Lista kluczy z folderu .ssh (rodzaj, odcisk, czy jest hasło), nowy klucz ed25519 (systemowy ssh-keygen), import pliku klucza z uprawnieniami tylko dla Ciebie (PuTTY .ppk trzeba najpierw wyeksportować w PuTTYgen), kopiowanie i zapis klucza publicznego."),
                L.T("„Wgraj klucz na serwery…” prowadzi w dwóch krokach. Najpierw zaznaczasz serwery, a program loguje się na nie po kolei tak jak dotąd i dopisuje klucz do ~/.ssh/authorized_keys (jak ssh-copy-id). W kolumnie „Klucz” widać wynik przy każdym serwerze, nieudane można ponowić. O hasło program pyta przy każdym serwerze osobno, z możliwością użycia tego samego dla pozostałych (tylko w pamięci, do końca wgrywania). Potem ten sam przycisk przełącza je na logowanie kluczem. Hasła do kluczy program nie zapisuje na dysku."),
            }),
            new(L.T("Menu kontekstowe i ustawienia"), new[]
            {
                windows
                    ? L.T("⚙ → Ustawienia programu → Okna i menu → Edytuj menu kontekstowe: kolejność, wybrane pozycje z menu Windows (7-Zip, VS Code…) i własne akcje z parametrami {path}, {dir}… Reszta menu Windows jest w „Wszystkie opcje Windows ▸”.")
                    : L.T("⚙ → Ustawienia programu → Okna i menu → Własne akcje menu: kolejność i własne akcje z parametrami {path}, {dir}… (także w terminalu albo przez pkexec)."),
                windows
                    ? L.T("⚙ → Ustawienia programu: motyw, język, domyślny eksplorator (Win+E i foldery z innych programów), praca w tle, pasek folderów przy oknach otwierania i zapisu. W samym ⚙: polecane programy, aktualizacje, folder konfiguracji.")
                    : L.T("⚙ → Ustawienia programu: motyw, język, domyślny menedżer plików i Super+E, praca w tle z ikoną w zasobniku, okna otwierania i zapisu. W samym ⚙: polecane programy, aktualizacje, folder konfiguracji."),
                windows
                    ? L.T("Plik otwiera się programem domyślnym Windows; „Otwórz za pomocą” jest w menu Windows (prawy klik).")
                    : L.T("Plik otwiera się tym samym programem co w Dolphinie czy Nemo. Prawy klik → Otwórz za pomocą: programy dla tego typu pliku (domyślny oznaczony) i „Inny program…” z wyszukiwaniem i opcją „Zawsze otwieraj pliki tego typu tym programem” - zapisaną tak, że widzą ją też inne programy. Program domyślny bez otwierania pliku: „Wybierz program domyślny…” w tym podmenu albo „Zmień…” we Właściwościach (Alt+Enter). Gdy system nie ma programu dla pliku, zamiast ciszy pojawia się to okno."),
            }),
            new(L.T("Kolory i motywy"), new[]
            {
                L.T("⚙ → Ustawienia programu → Motyw kolorów: gotowe motywy, każdy w ciemnej i jasnej wersji. „Importuj…” pod listą dodaje motyw z pliku, a „Eksportuj…” zapisuje wybrany, żeby przenieść go na inny komputer. „Zmień kolory…” pozwala podmienić każdy kolor i zapisać własny motyw pod nazwą. Własne i zaimportowane motywy leżą w folderze themes obok ustawień: plik .e3ktheme wrzucony tam ręcznie też pojawi się na liście. Są też w pełnej kopii zapasowej programu."),
                L.T("Plik style.css w folderze konfiguracji podmienia wybrane kolory i działa od razu po zapisaniu, więc może go tworzyć inny program. Przycisk „Utwórz przykładowy plik” na dole okna „Kolory programu” robi plik z nazwami wszystkich kolorów i szablonami dla programów matugen i pywal."),
                L.T("Obrazek w tle okna (tamże): z motywu, własny plik albo bez obrazka. Własny może być jeden na całe okno albo mały, powtarzany w kafelkach, a suwak go przyciemnia. Motyw Świąteczny ma w tle zimowy krajobraz, a Koci ślady łapek. Program zapamiętuje tylko, gdzie własny plik leży, więc nie ma go w kopii zapasowej. Przy eksporcie motywu można go dołączyć: kto zaimportuje motyw, zobaczy ten sam obrazek. Gdy pliku nie da się wczytać, okno wygląda jak bez niego."),
            }),
            new(L.T("Hosty: pulpit zdalny, VNC, WWW, własny program"), new[]
            {
                windows
                    ? L.T("Pulpit zdalny otwiera wbudowany mstsc. Zapamiętane hasło program przekazuje przez Menedżera poświadczeń (TERMSRV/host), nigdy w linii poleceń; bez niego Pulpit zdalny pyta sam.")
                    : L.T("Pulpit zdalny: Remmina (rdp://), a bez niej xfreerdp. Hasło dla xfreerdp idzie przez standardowe wejście, nigdy w linii poleceń; certyfikat serwera zostaje zapamiętany przy pierwszym połączeniu."),
                windows
                    ? L.T("VNC: TightVNC Viewer (z Program Files) albo inny program, np. RealVNC czy UltraVNC, z argumentami „{host}::{port}”. O hasło pyta przeglądarka VNC.")
                    : L.T("VNC: Remmina (vnc://), vncviewer (TigerVNC) albo gvncviewer, albo inny program z argumentami „{host}::{port}”. O hasło pyta przeglądarka VNC."),
                L.T("Programy połączeń (wybór i ścieżki) są w ustawieniach sekcji Hosty; okno pokazuje, co znaleziono, i podpowiada, co doinstalować."),
                L.T("Strona WWW: adres z ustawień sposobu połączenia albo https://adres[:port] (http dla portu 80). Tylko http i https."),
                L.T("Własny program: program i argumenty ze zmiennymi {host} (adres), {address} (to samo), {name} (nazwa hosta z listy), {port}, {user}, {key}. Najpierw podział argumentów (\"…\" grupuje), potem podstawienie, więc wartość nigdy nie tworzy nowego argumentu. Adres i użytkownik nie mogą zaczynać się od „-” ani mieć spacji (wyjątek: użytkownik RDP, np. „Jan Kowalski”)."),
                L.T("Przy pierwszym uruchomieniu programu z bazy hostów i po każdej jego zmianie widać dokładny program i argumenty i trzeba się zgodzić - baza od kogoś innego mogłaby zawierać szkodliwe polecenie. Zgody są ważne tylko na tym komputerze."),
            }),
            new(L.T("Udostępnianie folderów w sieci lokalnej"), new[]
            {
                L.T("Prawy klik na folderze → „Udostępnij w sieci…” albo „+” w sekcji „Udostępnione” na pasku bocznym. Kropka przy udostępnieniu: zielona działa, pomarańczowa startuje, czerwona błąd, puste kółko zatrzymane. Klik uruchamia albo pokazuje adresy, hasło, kod QR i dziennik połączeń."),
                L.T("FTPS - dla komputerów: FileZilla („Wymagaj jawnego FTP przez TLS”), WinSCP, Explorer3000 (Hosty), menedżer plików Linuksa. Port 2121 i porty danych 50000-50100. Przy pierwszym połączeniu klient pokaże certyfikat tego komputera - porównaj odcisk z oknem szczegółów."),
                windows
                    ? L.T("SMB - udział systemowy Windows (dysk sieciowy, \\\\KOMPUTER\\nazwa). Tworzenie i usuwanie wymaga okna administratora. Logowanie kontem Windows tego komputera (konto Microsoft: e-mail i hasło, nie PIN). Działa także po zamknięciu programu - do zatrzymania.")
                    : L.T("SMB - udział Samby (net usershare, jak w Nemo), smb://komputer.local/nazwa. Wymaga Samby - okno potrafi ją zainstalować i włączyć udziały (z oknem hasła) albo podpowie komendy. Logowanie kontem Samby (sudo smbpasswd -a użytkownik) albo gość. Działa także po zamknięciu programu - do zatrzymania."),
                L.T("HTTPS - strona dla telefonów i telewizorów: lista plików, filmy z przewijaniem, zdjęcia, pobieranie folderu jako zip, wysyłanie plików przy „odczyt i zapis”. Kod QR w oknie szczegółów loguje telefon bez wpisywania hasła (do zatrzymania udostępnienia). Przeglądarka ostrzeże o certyfikacie - to normalne, połączenie jest szyfrowane."),
                L.T("Dysk sieciowy (WebDAV): to samo udostępnienie HTTPS da się podłączyć jak dysk pod adresem https://komputer:port/dav - na Linuksie davs:// w menedżerze plików, na Windows „Mapuj dysk sieciowy” zawsze z nazwą komputera, nie z adresem IP (najpierw trzeba zaufać certyfikatowi tego komputera - instrukcja i plik certyfikatu są w oknie szczegółów). Windows pobiera tą drogą pliki tylko do 50 MB (limit zmienia administrator tamtego komputera) - na Windows lepiej dodać udostępnienie w Explorer3000 jako host „Pliki (WebDAV)” (bez limitu) albo udostępnić folder przez FTPS lub SMB."),
                L.T("„Tylko wysyłanie do mnie”: inni mogą wrzucać pliki, ale nie widzą zawartości folderu ani nie nadpiszą istniejących (plik o zajętej nazwie dostaje „ (2)”). Tylko HTTPS z hasłem."),
                L.T("Kod dla telewizora: w szczegółach udostępnienia HTTPS z hasłem - 6 cyfr do wpisania na stronie logowania zamiast hasła, ważny 10 minut i jednorazowy."),
                L.T("Na telewizorze (po zalogowaniu kodem albo z „?tv=1” na końcu adresu) strona pokazuje duże kafelki ze zdjęciami i „Pokaz zdjęć”; do obsługi wystarczą strzałki i OK na pilocie. „Zwykły widok” wraca do listy."),
                L.T("Jednorazowy link: prawy klik na pliku albo folderze → „Udostępnij link…”. Ważność 1 godzina, 24 godziny albo 7 dni, jedno pobranie albo bez limitu, kod QR; folder pobiera się jako zip. Link działa bez hasła dla każdego w sieci lokalnej, kto go zna; aktywne linki są w pasku bocznym („Jednorazowe linki”), tam też je unieważnisz. Adres linku program trzyma w magazynie haseł (jak hasła udostępnień; w ustawieniach tylko jego skrót), więc także po ponownym uruchomieniu skopiujesz go z listy aktywnych linków. Gdy magazyn jest niedostępny (np. baza haseł zablokowana hasłem głównym), link działa, tylko „Kopiuj” jest wyszarzone."),
                L.T("Bezpiecznie domyślnie: tylko sieć lokalna, tylko szyfrowane połączenia, domyślnie tylko odczyt, gość nigdy nie zapisuje. Losowe hasło w magazynie haseł (przy haśle głównym w zaszyfrowanej bazie). Po 5 złych hasłach adres jest blokowany na 15 minut; wszystko widać w dzienniku połączeń."),
                L.T("FTPS i HTTPS działają, dopóki działa Explorer3000 (także w tle); „Uruchamiaj razem z Explorer3000” włącza udostępnienie przy starcie programu."),
                windows
                    ? L.T("Zapora: instalator dodaje regułę dla sieci prywatnych; bez niej program zapyta o jej dodanie. W sieci z profilem „Publiczna” wbudowane serwery nie startują - okno wyjaśni, jak zmienić profil.")
                    : L.T("Zapora: przy włączonym ufw albo firewalld okno szczegółów pokazuje komendę otwierającą port tylko dla sieci lokalnej, do skopiowania do terminala."),
            }),
            new(L.T("Skróty w stylu Total Commandera"), new[]
            {
                L.T("⚙ → Ustawienia programu → Klawiatura (domyślnie wyłączone): F3 podgląd, F4 edycja, F5 kopiuj i F6 przenieś zaznaczone do drugiego panelu, Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń (Shift+F8 trwale). Odświeżanie jest wtedy pod Ctrl+R."),
                L.T("Drugi panel to ostatnio aktywny inny panel obszaru (przy dwóch panelach - po prostu ten drugi). F5 i F6 działają bez okna potwierdzenia, jak przeciąganie: konflikty nazw, postęp i Ctrl+Z jak zwykle."),
            }),
        };
        if (!windows)
            list.Add(new(L.T("Uprawnienia plików z dysku Windows"), new[]
            {
                L.T("NTFS, FAT i exFAT nie przechowują uprawnień Linuksa. Skopiowane stamtąd pliki i foldery dostają zwykłe uprawnienia, bez prawa wykonywania. Skryptowi nadasz je we Właściwościach, a o program Explorer3000 zapyta przy uruchomieniu."),
                L.T("Pliki skopiowane wcześniej albo innym programem: prawy klik na folderze → „Napraw uprawnienia…”. Przed zmianą zobaczysz listę. Programy i skrypty zachowują prawo wykonywania, Ctrl+Z cofa."),
            }));
        if (!windows)
            list.Add(new(L.T("Okna otwierania i zapisu"), new[]
            {
                L.T("⚙ → Ustawienia programu → Okna i menu → Okna otwierania i zapisu: „Prześlij plik” w przeglądarce i podobne okna (programy z portalem XDG, np. Chrome) mogą otwierać się w Explorer3000, z folderami z paneli, przypiętymi i ulubionymi. „Okno systemowe” w dolnym rogu wraca do zwykłego okna; wyłączenie z terminala: explorer3000 --portal-wylacz."),
                L.T("Pasek folderów (tylko X11): obok okien „Otwórz / Zapisz” innych programów pojawia się lista folderów Explorer3000. W oknach GTK klik przełącza folder, w innych kopiuje ścieżkę do schowka."),
            }));
        list.Add(new(L.T("Baza hostów: hasło główne, eksport i kopie"), new[]
        {
            L.T("Okno „Baza hostów” (pierwsza pozycja menu ⚙ w nagłówku Hosty i menu ustawień): stan bazy, hasło główne, automatyczna blokada, eksport, import i kopie zapasowe. Przycisk „Zapisane hasła…” pokazuje, które hosty mają zapamiętane hasła (bez samych haseł), i pozwala je zapomnieć."),
            L.T("Klucze serwerów (odciski SSH i certyfikaty FTPS) są w oknie hosta → „Klucze serwerów…”; terminal SSH korzysta z systemowego known_hosts."),
            L.T("Terminal SSH: w sposobie połączenia „Logowanie” wybiera klucz hosta albo hasło (ssh zapyta o nie w terminalu - program go nie zapisuje)."),
            windows
                ? L.T("Hasło główne szyfruje bazę hostów (AES-256, klucz z hasła przez Argon2id). Zapamiętane hasła serwerów i kluczy przechodzą wtedy z Menedżera poświadczeń Windows do zaszyfrowanej bazy, więc inne programy nie mogą ich stamtąd wyciągnąć.")
                : L.T("Hasło główne szyfruje bazę hostów (AES-256, klucz z hasła przez Argon2id). Zapamiętane hasła serwerów i kluczy przechodzą wtedy z pęku kluczy systemu do zaszyfrowanej bazy, więc inne programy nie mogą ich stamtąd wyciągnąć. Przy haśle głównym inne programy użytkownika nie mogą też czytać pamięci Explorer3000."),
            L.T("Po starcie baza jest zablokowana; program pyta o hasło przy pierwszym użyciu hostów. Blokuje się sama po bezczynności (domyślnie 15 minut), przy blokadzie ekranu i przed uśpieniem, a połączenia, które wzięły hasło z bazy, są wtedy rozłączane (trwające kopiowanie dobiega końca)."),
            L.T("Hasła głównego nie da się odzyskać ani zresetować. Jeśli je zapomnisz, zostaje przywrócenie hostów z kopii zapasowej - dlatego włącz kopie."),
            L.T("Eksport: lista hostów jako JSON (bez haseł) albo pełna kopia .e3kbak - kopia całego programu: hosty z hasłami, klucze SSH, ustawienia (obszary, zadania synchronizacji, udostępnienia z hasłami), zaszyfrowana osobnym hasłem. Import pokazuje, co jest w pliku, i pyta, co zrobić z hostami, które już są (pomiń / zastąp / zachowaj oba), i z kluczami o zajętych nazwach; ustawienia programu przywraca na życzenie (z ponownym uruchomieniem)."),
            L.T("Kopie zapasowe: przy starcie i/lub raz na dobę do wybranego folderu, zostaje 10 najnowszych (do zmiany). „Synchronizuj folder kopii…” tworzy zadanie synchronizacji, np. na NAS albo do chmury."),
        }));
        list.Add(new(L.T("Zgłaszanie błędów"), new[]
        {
            L.T("⚙ → „Zgłoś błąd…”: opisz, co się stało, i sprawdź podgląd. „Otwórz zgłoszenie” otwiera w przeglądarce stronę programu na GitHubie z wypełnionym zgłoszeniem, a wysyłasz je tam Ty (potrzebne jest konto GitHub). Program sam niczego nie wysyła."),
            L.T("Zgłoszenie jest publiczne, dlatego nazwy plików, folderów, użytkownika, komputera i serwerów oraz adresy są zamienione na numery. Opis piszesz własnymi słowami, więc sprawdź w podglądzie, czy nie ma w nim niczego prywatnego."),
            L.T("Błędy zapisuje plik bledy.log w folderze ustawień programu, najwyżej 1 MB i jedna starsza kopia. Haseł i tokenów tam nie ma."),
        }));
        list.Insert(2, new(L.T("Paleta poleceń, skróty i zaznaczanie"), new[]
            {
                L.T("Ctrl+K (albo Ctrl+Shift+P) otwiera paletę poleceń: wpisz kilka liter funkcji, folderu, hosta, ulubionego pliku albo zadania synchronizacji (znajdzie też bez polskich znaków) i naciśnij Enter. Ścieżka zaczynająca się od / prowadzi prosto do folderu. Bez wpisanego tekstu na górze są ostatnio używane."),
                L.T("Ctrl+S zaznacza po wzorcu (np. *.jpg;*.png|*kopia*), Ctrl+Shift+I odwraca zaznaczenie, a „Zaznacz pliki tego samego typu” w palecie bierze pliki z tym samym rozszerzeniem. Działa na liście i w miniaturach."),
                L.T("Skróty są własne: ⚙ → Skróty klawiszowe… (albo z palety). Do każdego polecenia dodasz skrót albo go usuniesz, a gdy skrót ma już inne polecenie, okno to powie."),
                windows
                    ? L.T("Spacja pokazuje duży podgląd zaznaczonego pliku, strzałki przechodzą na sąsiedni, Enter otwiera. Markdown widać jako dokument, kod w kolorach, a PDF, film i dokumenty tak jak w Eksploratorze, gdy system ma do nich podgląd.")
                    : L.T("Spacja pokazuje duży podgląd zaznaczonego pliku, strzałki przechodzą na sąsiedni, Enter otwiera. Markdown widać jako dokument, kod w kolorach, a PDF i film jako stronę albo klatkę (potrzebne pdftoppm, ffmpeg i bwrap, plik czyta się w piaskownicy bez sieci).") + " " +
                      L.T("Gdy podgląd PDF i filmów pisze, że system nie pozwala na piaskownicę: w Ubuntu 24.04 zainstaluj pakiet apparmor-profiles, skopiuj /usr/share/apparmor/extra-profiles/bwrap-userns-restrict do /etc/apparmor.d/ i wczytaj poleceniem sudo apparmor_parser -r /etc/apparmor.d/bwrap-userns-restrict. Od Ubuntu 25.04 ten profil jest włączony od razu."),
                L.T("Widok kolumnowy (przycisk kolumn w nagłówku panelu → „Widok kolumnowy”, albo z palety) pokazuje foldery obok siebie: po lewej nadrzędne, w środku bieżący, po prawej zawartość zaznaczonego folderu albo podgląd pliku. Strzałki w lewo i w prawo przechodzą w górę i w dół, na kolumny obok można przeciągać pliki. Działa też na serwerach."),
                L.T("W folderze repozytorium git obok ścieżki widać gałąź, a przy nazwach stan plików (M zmieniony, U nowy, A dodany, D usunięty, ! konflikt). Program tylko czyta i nie uruchamia niczego z ustawień cudzego repozytorium.") +
                (windows ? " " + L.T("Stan plików wymaga zainstalowanego Gita (git.exe w PATH); bez niego widać samą gałąź.") : ""),
                L.T("Ctrl+V z obrazkiem w schowku (np. zrzutem ekranu) zapisuje go w folderze jako PNG z datą w nazwie. Ctrl+Z usuwa taki plik."),
            }));
        list.Add(new(L.T("Te same ustawienia na kilku komputerach"), new[]
        {
            L.T("Okno „Baza hostów” → „Wspólne ustawienia…” (jest też w Ustawieniach programu i w palecie poleceń): hosty, ulubione, motywy, skróty i zapisane wyszukiwania przez jeden zaszyfrowany plik w folderze, który sam się kopiuje (chmura, udział sieciowy). Na każdym komputerze wybierz ten sam folder i wpisz to samo hasło pliku."),
            L.T("Synchronizacja dzieje się po „Synchronizuj teraz” i, jeśli włączysz, przy starcie programu. Gdy program działa, także w tle, i z drugiego komputera przyjdą nowe zmiany, pokaże powiadomienie: kliknięcie synchronizuje. Gdy tę samą rzecz zmienisz na obu komputerach, okno zapyta, którą wersję zostawić, a przy starcie program poczeka na Twój wybór. Pyta też, gdy dużo elementów miałoby zniknąć. Zapamiętane hasła i klucze SSH nie są wysyłane, a układ okna, dyski i zadania synchronizacji zostają osobne."),
        }));
        return list;
    }

    public static IReadOnlyList<(string Keys, string Action)> Shortcuts { get; } = new[]
    {
        (L.T("Enter / dwuklik"), L.T("Otwórz")),
        ("Backspace, Alt+↑", L.T("Folder wyżej")),
        (L.T("Alt+←, boczny przycisk myszy"), L.T("Wstecz")),
        ("Ctrl+C / Ctrl+X / Ctrl+V", L.T("Kopiuj / wytnij / wklej")),
        ("Ctrl+Shift+C", L.T("Kopiuj ścieżkę jako tekst")),
        ("Ctrl+M / Ctrl+Shift+M", L.T("Utwórz skrót obok / wklej skrót do skopiowanych plików")),
        ("Delete / Shift+Delete", L.T("Do Kosza / trwale")),
        ("Ctrl+Z", L.T("Cofnij ostatnią operację")),
        ("Ctrl+Y, Ctrl+Shift+Z", L.T("Ponów cofniętą operację")), // i18n: bez tłumaczenia (skróty klawiszowe)
        ("Ctrl+J", L.T("Pokaż operacje na plikach")),
        ("F2", L.T("Zmień nazwę (kilka zaznaczonych: zmiana nazw)")),
        ("Ctrl+H", L.T("Pokaż / schowaj pliki ukryte")),
        ("Alt+P", L.T("Okienko podglądu")),
        ("Ctrl+Shift+N", L.T("Nowy folder")),
        ("F5", L.T("Odśwież")),
        ("Ctrl+R", L.T("Odśwież (przy skrótach Total Commandera)")),
        (L.T("Ctrl+kółko, Ctrl +/-"), L.T("Rozmiar miniatur")),
        ("Ctrl+1…9, Ctrl+Tab", L.T("Przełącz obszar roboczy")),
        ("Ctrl+Shift+← / →", L.T("Poprzedni / następny układ paneli")),
        ("Ctrl+B", L.T("Pokaż / ukryj pasek boczny")),
        ("Ctrl+Shift+B", L.T("Pokaż / ukryj ulubione i synchronizację")),
        ("Ctrl+D", L.T("Dodaj zaznaczone pliki do ulubionych")),
        (L.T("Ctrl+F lub zacznij pisać"), L.T("Szukaj (Esc zamyka)")),
        ("Ctrl+Shift+A", L.T("Widok analityka")),
        ("F9", L.T("Policz sumy kontrolne i podpis dla zaznaczonych")),
    };
}
