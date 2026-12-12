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
        string trash = windows ? "Kosza" : "Kosza (tego samego co w Nemo/Nautilusie)";
        string scheduler = windows ? "Harmonogramu zadań Windows (folder \\Explorer3000\\)" : "crontab (a „przy logowaniu” do autostartu)";
        var list = new List<Topic>
        {
            new("Obszary robocze", new[]
            {
                "Każda zakładka na górnym pasku to obszar z własnym układem paneli i folderami, np. „Pobrane | Do wrzucenia | Backup”. Jedno kliknięcie przełącza cały zestaw.",
                "Dwuklik na zakładce zmienia nazwę, prawy klik otwiera opcje (układ, foldery domowe, duplikowanie, usuwanie), przeciąganie zmienia kolejność.",
                "Przytrzymaj przeciągany plik nad zakładką, a obszar się przełączy.",
                "⌂ w panelu wraca do jego folderu domowego. Obszary pamiętają, gdzie byłeś, także po zamknięciu aplikacji.",
            }),
            new("Układ paneli", new[]
            {
                "12 szablonów (od 1 panelu do 3x3) wybierasz z miniaturek albo skrótem Ctrl+Shift+← / →.",
                "Granice paneli przesuwasz myszką. Panele odłożone przy zmianie na mniejszy układ wracają ze swoimi folderami.",
            }),
            new("Pasek boczny i przypięte foldery", new[]
            {
                "Ten komputer (dyski i pendrive'y), folder użytkownika i sekcja Przypięte. Kliknięcie otwiera folder w aktywnym panelu.",
                "Folder przypinasz prawym klikiem (Przypnij do paska) albo przeciągając go na „Przypięte”. Kolejność zmieniasz przeciąganiem.",
                "Pliki można upuszczać prosto na foldery z paska. Ctrl+B chowa i pokazuje pasek.",
            }),
            new("Kopiowanie, przenoszenie, cofanie", new[]
            {
                "Przeciąganie między panelami zawsze przenosi, z Ctrl kopiuje. Etykieta przy kursorze mówi, co się stanie.",
                "Konflikty nazw rozstrzygasz raz dla całej operacji: Zastąp / Pomiń / Zachowaj oba / Zastąp tylko starsze.",
                $"Delete przenosi do {trash} bez pytania, Shift+Delete usuwa trwale (z potwierdzeniem).",
                "Ctrl+Z cofa przeniesienie, kopiowanie, usunięcie i zmianę nazwy (do 20 operacji wstecz). Ctrl+Y ponawia cofniętą.",
                "F2 przy kilku zaznaczonych otwiera zmianę nazw: wzór z numerem {n} i datą {date}, znajdź i zamień, wielkość liter, podgląd na żywo.",
                "Oko na górnym pasku (Ctrl+H) pokazuje pliki ukryte, przygaszone. Tam też schowasz rozszerzenia nazw i włączysz okienko podglądu (Alt+P): obraz, tekst, miniatura PDF lub filmu, liczba elementów folderu. „Rozmiary folderów” liczy w tle rozmiar każdego folderu na liście (F5 liczy od nowa).",
                "Windows: gdy inny program otworzy okno wyboru pliku (np. „Prześlij plik” w przeglądarce), nad nim pojawia się pasek z folderami otwartymi w Explorer3000 i przypiętymi. Klik przenosi okno do tego folderu. Wyłączysz go w ustawieniach (⚙).",
                "Porównanie folderów: przycisk ⇄ na górnym pasku porównuje foldery dwóch ostatnio klikniętych paneli (▾ obok: wybór na miniaturze układu), a prawy klik → Porównaj… dwa zaznaczone foldery (albo pliki) albo element zaznaczony w jednym panelu z zaznaczonym w drugim. Lista pokazuje, co jest tylko po lewej, tylko po prawej i co się różni (rozmiar, data, na życzenie zawartość).",
            }),
            new("Ulubione pliki", new[]
            {
                "Gwiazdka przy prawej krawędzi okna (Ctrl+Shift+B) pokazuje panel ulubionych i synchronizacji.",
                "Plik dodajesz prawym klikiem (Dodaj do ulubionych), skrótem Ctrl+D albo przeciągając go na panel. Kliknięcie otwiera plik, a skrypt uruchamia (▶).",
                "Domyślnie to tylko link do oryginału. „Zachowaj kopię” (prawy klik na pozycji) trzyma kopię zapasową, odświeżaną po zmianie pliku. Gdy oryginał zniknie, otworzy się kopia.",
                "Kolejność zmieniasz przeciąganiem. Nagłówek „Ulubione” zostaje na górze przy przewijaniu.",
                "Grupy: przycisk „Nowa grupa” po prawej w nagłówku (albo prawy klik na nagłówku) tworzy grupę, a „Przenieś do grupy” w menu pliku przenosi go bez przeciągania. Plik przeciągnięty na grupę trafia do niej, grupa przeciągnięta na środek innej grupy staje się podgrupą, a na jej górną lub dolną krawędź - staje przed nią albo za nią. Kliknięcie grupy ją zwija, strzałki w nagłówku zwijają i rozwijają wszystkie. Usunięcie grupy nie usuwa plików z ulubionych.",
            }),
            new("Synchronizacja folderów", new[]
            {
                "Dół panelu ulubionych: uproszczony FreeFileSync. Zielona belka zmienia podział, kliknięcie w „Synchronizacja” zwija sekcję.",
                "Rodzaje: lustrzana → (prawy folder staje się kopią lewego), obustronna ⇄ (zmiany i usunięcia z obu stron, wygrywa nowszy), scalanie ⇉ (brakujące pliki w obie strony, wygrywa nowszy, nic nie jest usuwane) i uaktualnij ↗ (tylko nowe i nowsze pliki z lewej, nic nie jest usuwane).",
                "Kliknięcie w zadanie otwiera edycję, ▶ pokazuje podgląd zmian i synchronizuje. Kolejność zmieniasz przeciąganiem.",
                "Prawy klik na folderze → Dodaj do synchronizacji tworzy zadanie z kopią do domyślnego katalogu (⚙ w nagłówku sekcji ustawia dwa takie katalogi).",
                "Po synchronizacji „Pokaż raport” wyświetla podsumowanie i dziennik (co po kolei zrobiono, błędy na górze). Prawy klik na zadaniu → Pokaż log: wszystkie uruchomienia, też z harmonogramu, najnowsze na górze (plik Markdown).",
                "„+” → Importuj z FreeFileSync przenosi zadania z plików .ffs_gui / .ffs_batch.",
                $"Harmonogram: dowolnie wiele terminów (codziennie, co tydzień, co X godzin / minut, przy logowaniu). Zadanie trafia do {scheduler} i biegnie bez okna.",
                $"Usunięte i nadpisane pliki trafiają do {trash}. Gdy jedna strona jest nagle pusta (np. odłączony dysk), synchronizacja się wstrzymuje. Jeśli to zamierzone, w oknie podglądu jest „Synchronizuj mimo to”. Harmonogram w takiej sytuacji zawsze pomija parę.",
            }),
            new("Wyszukiwanie", new[]
            {
                "Ctrl+F albo po prostu zacznij pisać: filtr w bieżącym folderze, a dalej szukanie w podfolderach.",
                windows
                    ? "Z uruchomionym Everything szukanie obejmuje natychmiast cały komputer."
                    : "Z zainstalowanym plocate szukanie obejmuje cały komputer.",
            }),
            new("Widok analityka", new[]
            {
                "Ctrl+Shift+A: hashe, podpis cyfrowy, pochodzenie pliku, entropia i inne kolumny. Kolumny wybierasz prawym klikiem na nagłówku.",
                "Liczone w tle tylko dla widocznych plików, bez zapytań do internetu. F9 liczy dla zaznaczonych, także dużych plików.",
                "Prawy klik na folderze albo dysku → Analizuj zajętość…: drzewo folderów od największego (liczone na żywo), dwuklik zagłębia się w folder, pod spodem największe pliki i typy plików.",
            }),
            new("Serwery SFTP i FTP", new[]
            {
                "Pasek boczny → Hosty → Nowy host…: adres, użytkownik, plik klucza i sposoby połączenia - pliki (SFTP, FTPS, FTP), terminal SSH, pulpit zdalny (RDP), VNC, strona WWW, własny program. Folder serwera otwiera się w panelu jak zwykły folder.",
                "Hosty: grupy z ukośnikiem w nazwie (np. Klienci/ACME) zwijają się kliknięciem, pole „Szukaj hosta…” filtruje po nazwie, adresie, użytkowniku, grupie i notatkach. Kliknięcie hosta otwiera pliki, a bez nich terminal SSH; prawy klik pokazuje wszystkie sposoby, edycję, duplikat i usuwanie. Zielona kropka = połączono.",
                "Terminal SSH otwiera " + (windows ? "nową kartę Windows Terminal (bez niego konsolę z ssh.exe)" : "terminal systemu (gnome-terminal, konsole, xfce4-terminal…)") + ". O hasło pyta ssh w terminalu, zna serwery z własnego known_hosts. W panelu serwera SFTP prawy klik → „Terminal SSH tutaj” otwiera ssh od razu w tym folderze.",
                "Import hostów: prawy klik na „Hosty” → z ~/.ssh/config" + (windows ? " albo z PuTTY (klucze .ppk trzeba wyeksportować w PuTTYgen)" : " albo z Remminy") + ". Podgląd z polami wyboru; hosty trafiają do grupy „Import”, hasła nie są importowane. Połączenia zapisane przed wersją z sekcją Hosty przenoszą się do niej same.",
                "SFTP (SSH) i FTPS są szyfrowane. Zwykły FTP przesyła hasło i pliki jawnym tekstem - tylko w zaufanej sieci domowej. FTP i FTPS pozwalają też logować się anonimowo.",
                "Przy pierwszym połączeniu SFTP porównaj odcisk klucza serwera. Jeśli serwer kiedyś pokaże inny klucz, połączenie zostanie zablokowane.",
                "FTPS: certyfikat zaufany przez system przechodzi bez pytań. Samopodpisany (np. na NAS-ie) - porównaj odcisk SHA256 z serwerem; po zaufaniu zostaje zapamiętany, a inny certyfikat zablokuje połączenie.",
                "Hasła są w " + (windows ? "Menedżerze poświadczeń Windows" : "pęku kluczy systemu (Secret Service)") + ", nigdy w pliku konfiguracji. Prawy klik na hoście: zapomnij hasło, rozłącz, edytuj.",
                "Kopiowanie i przenoszenie między dyskiem a serwerem: Ctrl+C / Ctrl+V albo przeciąganie (domyślnie kopia, z Shift przeniesienie). Usuwanie z serwera jest trwałe.",
                "Długie kopiowanie, usuwanie i pobieranie pliku pokazują kartę postępu w prawym dolnym rogu. „Przerwij” zatrzymuje operację bez połówek plików; jeśli przerwano zastępowanie istniejącego pliku, program o tym powie. Przerwane przenoszenie zostawia oryginały na miejscu.",
                "Plik z serwera otwiera się jako kopia; po zapisaniu zmian aplikacja zapyta, czy wysłać go z powrotem.",
                "Klucze SSH: prawy klik na „Hosty” albo na hoście → Klucze SSH…, albo „Klucze…” w oknie hosta. Lista kluczy z folderu .ssh (rodzaj, odcisk, czy jest hasło), nowy klucz ed25519 (systemowy ssh-keygen), import pliku klucza z uprawnieniami tylko dla Ciebie (PuTTY .ppk trzeba najpierw wyeksportować w PuTTYgen), kopiowanie i zapis klucza publicznego.",
                "„Zainstaluj na serwerach…” otwiera listę hostów (szukanie, grupy z polami wyboru) i dopisuje klucz publiczny do ~/.ssh/authorized_keys (jak ssh-copy-id) po kolei na zaznaczonych, logując się obecnym sposobem; hosty z samym terminalem SSH przez jednorazowe połączenie SFTP. Przy każdym hoście widać wynik, „Przerwij” kończy bieżący host i zatrzymuje resztę. O hasło program pyta dla każdego hosta osobno, z opcją „to samo dla pozostałych” (tylko w pamięci do końca instalacji). Potem „Przełącz udane na logowanie tym kluczem”. Hasła do kluczy program nie zapisuje na dysku.",
            }),
            new("Menu kontekstowe i ustawienia", new[]
            {
                windows
                    ? "⚙ → Edytuj menu kontekstowe: kolejność, wybrane pozycje z menu Windows (7-Zip, VS Code…) i własne akcje z parametrami {path}, {dir}… Reszta menu Windows jest w „Wszystkie opcje Windows ▸”."
                    : "⚙ → Edytuj menu kontekstowe: kolejność i własne akcje z parametrami {path}, {dir}… (także w terminalu albo przez pkexec).",
                windows
                    ? "⚙: motyw, domyślny eksplorator (Win+E i foldery z innych programów), polecane programy, aktualizacje, folder konfiguracji."
                    : "⚙: motyw, domyślny menedżer plików i Super+E, praca w tle z ikoną w zasobniku, polecane programy, aktualizacje, folder konfiguracji.",
            }),
            new("Hosty: pulpit zdalny, VNC, WWW, własny program", new[]
            {
                windows
                    ? "Pulpit zdalny otwiera wbudowany mstsc. Zapamiętane hasło program przekazuje przez Menedżera poświadczeń (TERMSRV/host), nigdy w linii poleceń; bez niego Pulpit zdalny pyta sam."
                    : "Pulpit zdalny: Remmina (rdp://), a bez niej xfreerdp. Hasło dla xfreerdp idzie przez standardowe wejście, nigdy w linii poleceń; certyfikat serwera zostaje zapamiętany przy pierwszym połączeniu.",
                windows
                    ? "VNC: TightVNC Viewer (z Program Files) albo inny program, np. RealVNC czy UltraVNC, z argumentami „{host}::{port}”. O hasło pyta przeglądarka VNC."
                    : "VNC: Remmina (vnc://), vncviewer (TigerVNC) albo gvncviewer, albo inny program z argumentami „{host}::{port}”. O hasło pyta przeglądarka VNC.",
                "Programy połączeń (wybór i ścieżki) są w ustawieniach sekcji Hosty; okno pokazuje, co znaleziono, i podpowiada, co doinstalować.",
                "Strona WWW: adres z ustawień sposobu połączenia albo https://adres[:port] (http dla portu 80). Tylko http i https.",
                "Własny program: program i argumenty ze zmiennymi {host} (adres), {address} (to samo), {name} (nazwa hosta z listy), {port}, {user}, {key}. Najpierw podział argumentów (\"…\" grupuje), potem podstawienie, więc wartość nigdy nie tworzy nowego argumentu. Adres i użytkownik nie mogą zaczynać się od „-” ani mieć spacji (wyjątek: użytkownik RDP, np. „Jan Kowalski”).",
                "Przy pierwszym uruchomieniu programu z bazy hostów i po każdej jego zmianie widać dokładny program i argumenty i trzeba się zgodzić - baza od kogoś innego mogłaby zawierać szkodliwe polecenie. Zgody są ważne tylko na tym komputerze.",
            }),
        };
        if (!windows)
            list.Add(new("Okna otwierania i zapisu", new[]
            {
                "⚙ → Okna otwierania i zapisu: „Prześlij plik” w przeglądarce i podobne okna (programy z portalem XDG, np. Chrome) mogą otwierać się w Explorer3000, z folderami z paneli, przypiętymi i ulubionymi. „Okno systemowe” w dolnym rogu wraca do zwykłego okna; wyłączenie z terminala: explorer3000 --portal-wylacz.",
                "Pasek folderów (tylko X11): obok okien „Otwórz / Zapisz” innych programów pojawia się lista folderów Explorer3000. W oknach GTK klik przełącza folder, w innych kopiuje ścieżkę do schowka.",
            }));
        list.Add(new("Baza hostów: hasło główne, eksport i kopie", new[]
        {
            "Okno „Baza hostów” (pierwsza pozycja menu ⚙ w nagłówku Hosty i menu ustawień): stan bazy, hasło główne, automatyczna blokada, " +
            "eksport, import i kopie zapasowe. Przycisk „Zapisane hasła…” pokazuje, które hosty mają zapamiętane hasła (bez samych haseł), i pozwala je zapomnieć.",
            "Klucze serwerów (odciski SSH i certyfikaty FTPS) są w oknie hosta → „Klucze serwerów…”; terminal SSH korzysta z systemowego known_hosts.",
            "Terminal SSH: w sposobie połączenia „Logowanie” wybiera klucz hosta albo hasło (ssh zapyta o nie w terminalu - program go nie zapisuje).",
            "Hasło główne szyfruje bazę hostów (AES-256, klucz z hasła przez Argon2id). Zapamiętane hasła serwerów i kluczy przechodzą wtedy z " +
            (windows ? "Menedżera poświadczeń Windows" : "pęku kluczy systemu") + " do zaszyfrowanej bazy, więc inne programy nie mogą ich stamtąd wyciągnąć." +
            (windows ? "" : " Przy haśle głównym inne programy użytkownika nie mogą też czytać pamięci Explorer3000."),
            "Po starcie baza jest zablokowana; program pyta o hasło przy pierwszym użyciu hostów. Blokuje się sama po bezczynności (domyślnie 15 minut), " +
            "przy blokadzie ekranu i przed uśpieniem, a połączenia, które wzięły hasło z bazy, są wtedy rozłączane (trwające kopiowanie dobiega końca).",
            "Hasła głównego nie da się odzyskać ani zresetować. Jeśli je zapomnisz, zostaje przywrócenie hostów z kopii zapasowej - dlatego włącz kopie.",
            "Eksport: lista hostów jako JSON (bez haseł) albo pełna kopia .e3kbak z hasłami i kluczami SSH, zaszyfrowana osobnym hasłem. " +
            "Import pokazuje, co jest w pliku, i pyta, co zrobić z hostami, które już są (pomiń / zastąp / zachowaj oba), i z kluczami o zajętych nazwach.",
            "Kopie zapasowe: przy starcie i/lub raz na dobę do wybranego folderu, zostaje 10 najnowszych (do zmiany). „Synchronizuj folder kopii…” " +
            "tworzy zadanie synchronizacji, np. na NAS albo do chmury.",
        }));
        return list;
    }

    public static IReadOnlyList<(string Keys, string Action)> Shortcuts { get; } = new[]
    {
        ("Enter / dwuklik", "Otwórz"),
        ("Backspace, Alt+↑", "W górę"),
        ("Alt+←, boczny przycisk myszy", "Wstecz"),
        ("Ctrl+C / Ctrl+X / Ctrl+V", "Kopiuj / wytnij / wklej"),
        ("Ctrl+Shift+C", "Kopiuj ścieżkę jako tekst"),
        ("Delete / Shift+Delete", "Do Kosza / trwale"),
        ("Ctrl+Z", "Cofnij ostatnią operację"),
        ("Ctrl+Y, Ctrl+Shift+Z", "Ponów cofniętą operację"),
        ("F2", "Zmień nazwę (kilka zaznaczonych: zmiana nazw)"),
        ("Ctrl+H", "Pokaż / schowaj pliki ukryte"),
        ("Alt+P", "Okienko podglądu"),
        ("Ctrl+Shift+N", "Nowy folder"),
        ("F5", "Odśwież"),
        ("Ctrl+1…9, Ctrl+Tab", "Przełącz obszar roboczy"),
        ("Ctrl+Shift+← / →", "Poprzedni / następny układ paneli"),
        ("Ctrl+B", "Pokaż / ukryj pasek boczny"),
        ("Ctrl+Shift+B", "Pokaż / ukryj ulubione i synchronizację"),
        ("Ctrl+D", "Dodaj zaznaczone pliki do ulubionych"),
        ("Ctrl+F lub zacznij pisać", "Szukaj (Esc zamyka)"),
        ("Ctrl+Shift+A", "Widok analityka"),
        ("F9", "Oblicz hashe i podpis dla zaznaczonych"),
    };
}
