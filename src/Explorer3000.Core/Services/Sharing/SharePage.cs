using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// HTML strony HTTPS udostępnienia: logowanie, lista plików, komunikaty, podgląd zdjęć / filmów. Bez skryptów (CSP
/// <c>script-src</c> brak) - poza podglądem: tam jeden skrypt (przesuwanie palcem) z jednorazowym nonce,
/// wygląd pod telefon i telewizor (duże wiersze, jasny i ciemny motyw z systemu).
/// </summary>
static class SharePage
{
    public static string Login(SharedFolder s, string back, string? error)
    {
        var b = Start(s, L.T("Logowanie"));
        b.Append("<main class=\"card\"><h1>").Append(E(s.Name)).Append("</h1>");
        b.Append("<p class=\"muted\">").Append(E(L.T("Explorer3000 - folder udostępniony w sieci lokalnej"))).Append("</p>");
        if (error != null) b.Append("<p class=\"error\">").Append(E(error)).Append("</p>");
        b.Append("<form method=\"post\" action=\"/_/login\">");
        b.Append("<input type=\"hidden\" name=\"r\" value=\"").Append(E(back)).Append("\">");
        b.Append("<label>").Append(E(L.T("Użytkownik"))).Append("<input name=\"user\" autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" required></label>");
        b.Append("<label>").Append(E(L.T("Hasło"))).Append("<input name=\"password\" type=\"password\" autocomplete=\"current-password\" required></label>");
        b.Append("<button type=\"submit\">").Append(E(L.T("Zaloguj"))).Append("</button></form>");
        // Telewizor: 6 cyfr z okna udostępnienia zamiast wpisywania hasła pilotem (osobny formularz - bez pól wymaganych wyżej).
        b.Append("<form method=\"post\" action=\"/_/login\" class=\"tv\">");
        b.Append("<input type=\"hidden\" name=\"r\" value=\"").Append(E(back)).Append("\">");
        b.Append("<label>").Append(E(L.T("albo kod dla telewizora (6 cyfr)")))
         .Append("<input name=\"code\" class=\"code\" inputmode=\"numeric\" pattern=\"[0-9 ]*\" maxlength=\"7\" autocomplete=\"one-time-code\" required></label>");
        b.Append("<button type=\"submit\">").Append(E(L.T("Zaloguj kodem"))).Append("</button></form>");
        b.Append("<p class=\"muted small\">").Append(E(L.T("Hasło, kod QR i kod dla telewizora są w oknie udostępnienia w Explorer3000 na komputerze."))).Append("</p></main>");
        return End(b);
    }

    /// <summary>„Skrzynka”: sam formularz wysyłania, bez listy plików.</summary>
    public static string DropBox(SharedFolder s, int uploaded, string? error)
    {
        var b = Start(s, s.Name);
        b.Append("<header><nav class=\"crumbs\">").Append(E(s.Name)).Append("</nav>");
        b.Append("<form method=\"post\" action=\"/_/logout\" class=\"logout\"><button type=\"submit\" class=\"link\">")
         .Append(E(L.T("Wyloguj"))).Append("</button></form></header><main>");
        if (uploaded > 0)
            b.Append("<p class=\"ok\">").Append(E(L.T($"Wysłano plików: {uploaded}"))).Append("</p>");
        else if (uploaded == 0 && string.IsNullOrEmpty(error))
            b.Append("<p class=\"error\">").Append(E(L.T("Nie wysłano żadnego pliku. Wybierz pliki i spróbuj jeszcze raz."))).Append("</p>");
        if (!string.IsNullOrEmpty(error))
            b.Append("<p class=\"error\">").Append(E(L.T($"Błąd: {error}"))).Append("</p>");
        b.Append("<p>").Append(E(L.T("To jest skrzynka: możesz wysłać pliki, ale nie widzisz, co już jest w folderze. Plik o tej samej nazwie nie nadpisze istniejącego - dostanie dopisek (2)."))).Append("</p>");
        b.Append("<form method=\"post\" enctype=\"multipart/form-data\" class=\"upload\">"); // i18n: bez tłumaczenia
        b.Append("<label>").Append(E(L.T("Wybierz pliki do wysłania"))).Append("<input type=\"file\" name=\"files\" multiple required></label>");
        b.Append("<button type=\"submit\">").Append(E(L.T("Wyślij"))).Append("</button>");
        b.Append("<p class=\"muted small\">").Append(E(L.T("Wybór plików nie reaguje? Otwórz ten adres w zwykłej przeglądarce (Chrome, Firefox, Safari), a nie w aplikacji do skanowania kodów."))).Append("</p></form>");
        b.Append("</main>");
        return End(b);
    }

    /// <summary>
    /// Strona jednorazowego linku: nazwa, rozmiar, ważność i przycisk pobierania. Samo otwarcie strony nie zużywa
    /// pobrania (podglądy linków w komunikatorach) - liczy się dopiero „Pobierz”.
    /// </summary>
    public static string Link(string name, bool folder, string size, DateTime expiresUtc, int left, string downloadHref)
    {
        var s = new SharedFolder { Name = "Explorer3000" };
        var b = Start(s, name);
        b.Append("<main class=\"card\"><h1>").Append(folder ? "📁 " : "📄 ").Append(E(name)).Append("</h1>");
        b.Append("<p class=\"muted\">").Append(E(size)).Append("</p>");
        b.Append("<p class=\"muted small\">").Append(E(L.T($"Link ważny do {expiresUtc.ToLocalTime():yyyy-MM-dd HH:mm}"))).Append(left > 0
            ? E(" · " + L.T($"pozostało pobrań: {left}")) : "").Append("</p>");
        b.Append("<p><a class=\"button\" href=\"").Append(E(downloadHref)).Append("\" download>")
         .Append(E(folder ? L.T("Pobierz folder (zip)") : L.T("Pobierz"))).Append("</a></p>");
        b.Append("<p class=\"muted small\">").Append(E(L.T("Udostępnione z Explorer3000 w sieci lokalnej."))).Append("</p></main>");
        return End(b);
    }

    /// <summary>Komunikat bez odnośnika do udostępnionego folderu (strony jednorazowych linków).</summary>
    public static string Plain(string title, string text)
    {
        var b = Start(new SharedFolder { Name = "Explorer3000" }, title);
        b.Append("<main class=\"card\"><h1>").Append(E(title)).Append("</h1><p>").Append(E(text)).Append("</p></main>");
        return End(b);
    }

    public static string Message(SharedFolder s, string title, string text)
    {
        var b = Start(s, title);
        b.Append("<main class=\"card\"><h1>").Append(E(title)).Append("</h1><p>").Append(E(text)).Append("</p>");
        b.Append("<p><a href=\"/\">").Append(E(L.T("Do udostępnionego folderu"))).Append("</a></p></main>");
        return End(b);
    }

    /// <summary>Tryby sortowania listy: nazwa A-Z, data od najnowszych, rozmiar od największych; z „-desc” / „-asc” odwrotnie.</summary>
    public static readonly HashSet<string> SortModes = ["name", "name-desc", "date", "date-asc", "size", "size-asc"];

    /// <summary>Foldery zawsze przed plikami; w obrębie - wybrany porządek, przy remisie nazwa.</summary>
    public static List<T> Sort<T>(IEnumerable<T> entries, string mode) where T : FileSystemInfo
    {
        var byName = StringComparer.CurrentCultureIgnoreCase;
        var dirsFirst = entries.OrderBy(e => e is DirectoryInfo ? 0 : 1);
        static long Size(FileSystemInfo e) => e is FileInfo f ? f.Length : -1;
        var sorted = mode switch
        {
            "name-desc" => dirsFirst.ThenByDescending(e => e.Name, byName),
            "date" => dirsFirst.ThenByDescending(Written).ThenBy(e => e.Name, byName),
            "date-asc" => dirsFirst.ThenBy(Written).ThenBy(e => e.Name, byName),
            "size" => dirsFirst.ThenByDescending(Size).ThenBy(e => e.Name, byName),
            "size-asc" => dirsFirst.ThenBy(Size).ThenBy(e => e.Name, byName),
            _ => dirsFirst.ThenBy(e => e.Name, byName),
        };
        return sorted.ToList();
    }

    /// <summary>
    /// Data pliku (UTC) albo null, gdy wykracza poza zakres .NET (np. rok 11000 po błędnym rozpakowaniu) - jeden taki
    /// plik dawał błąd 500 zamiast listy całego folderu.
    /// </summary>
    internal static DateTime? Written(FileSystemInfo e)
    {
        try { return e.LastWriteTimeUtc; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    static string WrittenText(FileSystemInfo e) => Written(e) is { } utc ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";

    public static string Listing(SharedFolder s, string urlPath, IReadOnlyList<FileSystemInfo> entries, int uploaded, string? error, string sort = "name")
    {
        var parts = urlPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var b = Start(s, parts.Length > 0 ? parts[^1] : s.Name);
        b.Append("<header><nav class=\"crumbs\"><a href=\"/\">").Append(E(s.Name)).Append("</a>");
        var href = new StringBuilder("/");
        foreach (var p in parts)
        {
            href.Append(Uri.EscapeDataString(p)).Append('/');
            b.Append("<span>/</span><a href=\"").Append(E(href.ToString())).Append("\">").Append(E(p)).Append("</a>");
        }
        b.Append("</nav>");
        if (s.Login == ShareLogin.Password)
            b.Append("<form method=\"post\" action=\"/_/logout\" class=\"logout\"><button type=\"submit\" class=\"link\">")
             .Append(E(L.T("Wyloguj"))).Append("</button></form>");
        b.Append("</header><main>");

        if (uploaded > 0)
            b.Append("<p class=\"ok\">").Append(E(L.T($"Wysłano plików: {uploaded}"))).Append("</p>");
        else if (uploaded == 0 && string.IsNullOrEmpty(error)) // zero na zielono wyglądało jak sukces
            b.Append("<p class=\"error\">").Append(E(L.T("Nie wysłano żadnego pliku. Wybierz pliki i spróbuj jeszcze raz."))).Append("</p>");
        if (!string.IsNullOrEmpty(error))
            b.Append("<p class=\"error\">").Append(E(L.T($"Błąd: {error}"))).Append("</p>");

        b.Append("<div class=\"tools\"><a class=\"button\" href=\"?zip\">").Append(E(L.T("Pobierz folder (zip)"))).Append("</a>");
        b.Append(" <a class=\"tvlink\" href=\"?tv=1\">📺 ").Append(E(L.T("Widok na telewizor"))).Append("</a></div>");
        // Sortowanie: kliknięcie aktywnego odwraca kierunek (strzałka pokazuje bieżący).
        b.Append("<nav class=\"sort\">").Append(E(L.T("Sortuj:")));
        foreach (var (mode, label, flip) in new[] { ("name", L.T("Nazwa"), "name-desc"), ("date", L.T("Data"), "date-asc"), ("size", L.T("Rozmiar"), "size-asc") })
        {
            bool active = sort == mode || sort == flip;
            var arrow = !active ? "" : sort == mode ? (mode == "name" ? " ↑" : " ↓") : (mode == "name" ? " ↓" : " ↑");
            b.Append(" <a href=\"?sort=").Append(sort == mode ? flip : mode).Append('"').Append(active ? " class=\"on\"" : "").Append('>')
             .Append(E(label)).Append(arrow).Append("</a>");
        }
        b.Append("</nav>");
        if (s.Writable)
        {
            b.Append("<form method=\"post\" enctype=\"multipart/form-data\" class=\"upload\">"); // i18n: bez tłumaczenia
            b.Append("<label>").Append(E(L.T("Wyślij pliki do tego folderu"))).Append("<input type=\"file\" name=\"files\" multiple required></label>");
            b.Append("<button type=\"submit\">").Append(E(L.T("Wyślij"))).Append("</button>");
            // Wbudowane przeglądarki aplikacji (skaner kodów QR, komunikatory) często nie otwierają wyboru plików.
            b.Append("<p class=\"muted small\">").Append(E(L.T("Wybór plików nie reaguje? Otwórz ten adres w zwykłej przeglądarce (Chrome, Firefox, Safari), a nie w aplikacji do skanowania kodów."))).Append("</p></form>");
        }

        if (entries.Count == 0)
            b.Append("<p class=\"muted\">").Append(E(L.T("Folder jest pusty."))).Append("</p>");
        else
        {
            b.Append("<ul class=\"list\">");
            foreach (var e in entries)
            {
                bool dir = e is DirectoryInfo;
                var link = Uri.EscapeDataString(e.Name) + (dir ? "/" : "");
                // Plik, który i tak się pobierze: atrybut download zostawia przeglądarkę na liście zamiast pustej karty.
                // Zdjęcia, filmy, muzyka: podgląd z ‹ › w nowej karcie; PDF / tekst: plik w nowej karcie. Lista zostaje.
                bool download = !dir && !HttpsShareServer.ContentType(e.Name).Inline;
                var attrs = dir ? "\">"
                    : download ? "\" download>"
                    : MediaKind(e.Name) != null ? "?view\" target=\"_blank\">"
                    : "\" target=\"_blank\">";
                b.Append("<li><a class=\"name\" href=\"").Append(E(link)).Append(attrs).Append("<span class=\"icon\">")
                 .Append(dir ? "📁" : Icon(e.Name)).Append("</span><span class=\"text\">").Append(E(e.Name)).Append("</span></a>");
                b.Append("<span class=\"meta\">");
                if (e is FileInfo f)
                {
                    b.Append(E(Fmt.Size(f.Length))).Append(" · ");
                    b.Append(E(WrittenText(f)));
                    b.Append(" <a class=\"dl\" href=\"").Append(E(link)).Append("?dl\" download title=\"").Append(E(L.T("Pobierz"))).Append("\">⬇</a>");
                }
                else
                    b.Append(E(WrittenText(e)));
                b.Append("</span></li>");
            }
            b.Append("</ul>");
        }
        b.Append("</main>");
        return End(b);
    }

    /// <summary>
    /// Podgląd zdjęcia / filmu / muzyki w nowej karcie: ‹ › do poprzedniego i następnego pliku tego rodzaju w folderze,
    /// przesuwanie palcem i strzałki klawiatury (jedyny skrypt strony, z jednorazowym nonce w CSP), pobieranie, powrót do folderu.
    /// </summary>
    public static string Viewer(SharedFolder s, string folderUrl, string name, string kind, string? prev, string? next, int index, int count, string nonce)
    {
        var b = Start(s, name);
        string Href(string n) => E(Uri.EscapeDataString(n)) + "?view";
        var self = E(Uri.EscapeDataString(name));
        b.Append("<div class=\"viewer\"><header class=\"vbar\"><a class=\"vback\" href=\"").Append(E(folderUrl)).Append("\">‹ ")
         .Append(E(L.T("Folder"))).Append("</a><span class=\"vname\">").Append(E(name)).Append("</span>");
        if (count > 1)
        {
            // ‹ › na górnym pasku (nad zdjęciem nic nie zasłania; przy pierwszym / ostatnim przycisk wygaszony).
            b.Append(prev != null
                ? "<a id=\"prev\" class=\"nav\" href=\"" + Href(prev) + "\" title=\"" + E(L.T("Poprzedni")) + "\">‹</a>"
                : "<span class=\"nav off\">‹</span>");
            b.Append("<span class=\"muted small\">").Append(index + 1).Append(" / ").Append(count).Append("</span>");
            b.Append(next != null
                ? "<a id=\"next\" class=\"nav\" href=\"" + Href(next) + "\" title=\"" + E(L.T("Następny")) + "\">›</a>"
                : "<span class=\"nav off\">›</span>");
        }
        b.Append("<a class=\"dl\" href=\"").Append(self).Append("?dl\" download title=\"").Append(E(L.T("Pobierz"))).Append("\">⬇</a></header>");
        b.Append("<main class=\"stage\">");
        b.Append(kind switch
        {
            "video" => $"<video src=\"{self}\" controls autoplay playsinline preload=\"metadata\"></video>",
            "audio" => $"<audio src=\"{self}\" controls autoplay preload=\"metadata\"></audio>",
            _ => $"<img src=\"{self}\" alt=\"{E(name)}\">",
        });
        b.Append("</main></div>");
        // Przesunięcie jednym palcem w poziomie (co najmniej 50 px, wyraźnie bardziej w bok niż w pionie) i strzałki ← →.
        // Zbliżanie dwoma palcami albo przesuwanie powiększonego zdjęcia (visualViewport.scale > 1) nie zmienia pliku.
        b.Append("<script nonce=\"").Append(nonce).Append("\">(function(){var x=0,y=0,multi=false;function go(id){var a=document.getElementById(id);if(a)location.href=a.href;}")
         .Append("function zoomed(){return window.visualViewport&&visualViewport.scale>1.05;}")
         .Append("document.addEventListener('touchstart',function(e){if(e.touches.length>1){multi=true;return;}multi=false;x=e.changedTouches[0].clientX;y=e.changedTouches[0].clientY;},{passive:true});")
         .Append("document.addEventListener('touchend',function(e){if(multi||e.touches.length>0||zoomed())return;var dx=e.changedTouches[0].clientX-x,dy=e.changedTouches[0].clientY-y;if(Math.abs(dx)>50&&Math.abs(dx)>Math.abs(dy)*1.5)go(dx<0?'next':'prev');},{passive:true});")
         .Append("document.addEventListener('keydown',function(e){if(e.key==='ArrowRight')go('next');if(e.key==='ArrowLeft')go('prev');});})();</script>");
        return End(b);
    }

    /// <summary>Rodzaj podglądu w przeglądarce: image / video / audio; null = bez podglądu (pobieranie albo zwykłe otwarcie).</summary>
    public static string? MediaKind(string name)
    {
        var (type, inline) = HttpsShareServer.ContentType(name);
        if (!inline) return null;
        return type.StartsWith("image/", StringComparison.Ordinal) ? "image"
            : type.StartsWith("video/", StringComparison.Ordinal) ? "video"
            : type.StartsWith("audio/", StringComparison.Ordinal) ? "audio" : null;
    }

    static string Icon(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".heic" or ".bmp" => "🖼",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".m4v" => "🎬",
        ".mp3" or ".m4a" or ".aac" or ".ogg" or ".opus" or ".flac" or ".wav" => "🎵",
        ".zip" or ".7z" or ".rar" or ".gz" or ".xz" or ".tar" => "🗜",
        ".pdf" => "📕",
        _ => "📄",
    };

    static StringBuilder Start(SharedFolder s, string title)
    {
        var b = new StringBuilder(4096);
        b.Append("<!DOCTYPE html><html lang=\"").Append(L.IsEnglish ? "en" : "pl").Append("\"><head><meta charset=\"utf-8\">");
        b.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        b.Append("<meta name=\"robots\" content=\"noindex\">");
        b.Append("<title>").Append(E(title)).Append(title == s.Name ? "" : " - " + E(s.Name)).Append("</title>");
        b.Append("<link rel=\"stylesheet\" href=\"/_/style.css\"></head><body>");
        return b;
    }

    static string End(StringBuilder b) => b.Append("</body></html>").ToString();

    /// <summary>Kodowanie HTML tylko znaków specjalnych (WebUtility koduje też „ó” jako encję - nieczytelne w źródle i dłuższe).</summary>
    internal static string E(string s)
    {
        var b = new StringBuilder(s.Length + 8);
        foreach (var ch in s)
            b.Append(ch switch { '<' => "&lt;", '>' => "&gt;", '&' => "&amp;", '"' => "&quot;", '\'' => "&#39;", _ => ch.ToString() });
        return b.ToString();
    }

    // i18n: bez tłumaczenia
    public const string Css = """
        :root { color-scheme: light dark; --bg: #f5f5f7; --fg: #1d1d1f; --muted: #6e6e73; --card: #fff; --line: #e0e0e5; --accent: #0a64d8; --err: #c4291c; --ok: #1d7f3a; }
        @media (prefers-color-scheme: dark) { :root { --bg: #1b1b1d; --fg: #f2f2f5; --muted: #a0a0a8; --card: #262629; --line: #3a3a3f; --accent: #5aa2ff; --err: #ff7a6e; --ok: #5fd384; } }
        * { box-sizing: border-box; }
        body { margin: 0; font: 17px/1.4 system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; background: var(--bg); color: var(--fg); }
        a { color: var(--accent); text-decoration: none; }
        header { position: sticky; top: 0; display: flex; align-items: center; gap: 12px; padding: 12px 16px; background: var(--card); border-bottom: 1px solid var(--line); z-index: 1; }
        .crumbs { flex: 1; min-width: 0; overflow-x: auto; white-space: nowrap; font-weight: 600; }
        .crumbs span { margin: 0 6px; color: var(--muted); }
        main { max-width: 960px; margin: 0 auto; padding: 12px 16px 48px; }
        main.card { max-width: 420px; margin: 8vh auto; background: var(--card); border: 1px solid var(--line); border-radius: 12px; padding: 24px; }
        h1 { font-size: 1.4em; margin: 0 0 8px; overflow-wrap: anywhere; }
        .muted { color: var(--muted); } .small { font-size: .85em; }
        .error { color: var(--err); } .ok { color: var(--ok); }
        label { display: block; margin: 12px 0; color: var(--muted); }
        input:not([type=file]) { display: block; width: 100%; margin-top: 4px; padding: 12px; font-size: 1em; border: 1px solid var(--line); border-radius: 8px; background: var(--bg); color: var(--fg); }
        input[type=file] { display: block; margin-top: 6px; max-width: 100%; color: var(--fg); }
        button, .button { display: inline-block; padding: 10px 18px; font-size: 1em; border: 0; border-radius: 8px; background: var(--accent); color: #fff; cursor: pointer; }
        button.link { background: none; color: var(--accent); padding: 4px; }
        .tools { margin: 8px 0 12px; }
        .tvlink { display: inline-block; margin-left: 8px; padding: 8px 4px; white-space: nowrap; }
        .sort { margin: 0 0 10px; color: var(--muted); }
        .sort a { margin-left: 10px; padding: 6px 4px; }
        .sort a.on { font-weight: 600; color: var(--fg); }
        .upload { margin: 0 0 16px; padding: 12px; border: 1px dashed var(--line); border-radius: 8px; }
        .upload label { margin-top: 0; } .upload p { margin: 10px 0 0; }
        form.tv { margin-top: 20px; padding-top: 8px; border-top: 1px solid var(--line); }
        input.code { font-size: 2em; letter-spacing: .3em; text-align: center; font-variant-numeric: tabular-nums; }
        .list { list-style: none; margin: 0; padding: 0; background: var(--card); border: 1px solid var(--line); border-radius: 10px; overflow: hidden; }
        .list li { display: flex; align-items: center; gap: 12px; padding: 0 12px; border-top: 1px solid var(--line); min-height: 56px; }
        .list li:first-child { border-top: 0; }
        .name { flex: 1; min-width: 0; display: flex; align-items: center; gap: 12px; padding: 12px 0; color: var(--fg); }
        .name:focus, .name:hover { color: var(--accent); }
        .icon { font-size: 1.4em; width: 1.5em; text-align: center; flex: none; }
        .text { overflow-wrap: anywhere; }
        .meta { flex: none; color: var(--muted); font-size: .85em; text-align: right; }
        .dl { display: inline-block; padding: 8px; font-size: 1.2em; }
        .viewer { position: fixed; inset: 0; display: flex; flex-direction: column; background: #000; color: #eee; }
        .vbar { display: flex; align-items: center; gap: 12px; padding: 8px 12px; background: rgba(0,0,0,.85); }
        .vbar a { color: #fff; } .vbar .muted { color: #aaa; }
        .vback { font-weight: 600; padding: 6px 4px; white-space: nowrap; }
        .vname { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
        .stage { position: relative; flex: 1; min-height: 0; max-width: none; margin: 0; padding: 0; display: flex; align-items: center; justify-content: center; }
        .stage img, .stage video { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: contain; }
        .stage audio { width: min(90%, 520px); }
        .nav { display: inline-flex; align-items: center; justify-content: center; width: 40px; height: 40px; border-radius: 50%;
               font-size: 1.8em; line-height: 1; color: #fff; background: rgba(255,255,255,.15); flex: none; }
        .nav.off { opacity: .3; pointer-events: none; }
        @media (max-width: 560px) { .list li { flex-wrap: wrap; gap: 0 12px; } .meta { width: 100%; text-align: left; padding: 0 0 10px calc(1.5em * 1.4 + 12px); margin-top: -8px; } }
        """;
}
