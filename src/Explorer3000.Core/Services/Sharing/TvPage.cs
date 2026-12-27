using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>Jeden element widoku na telewizor: folder albo plik z listy udostępnienia.</summary>
/// <param name="Name">Nazwa (bez ścieżki).</param>
/// <param name="Kind">folder | image | video | audio | file.</param>
/// <param name="Size">Rozmiar pliku; -1 = folder.</param>
/// <param name="Inline">Plik, który przeglądarka pokazuje sama (PDF, tekst); inaczej się pobiera.</param>
/// <param name="Page">Strona listy, na której jest kafelek tego pliku (od 1).</param>
sealed record TvItem(string Name, string Kind, long Size, bool Inline, int Page = 1);

/// <summary>
/// Strona udostępniania na telewizor (i duży ekran): duże kafelki, podgląd na cały ekran, pokaz zdjęć, filmy.
/// Obsługa samymi strzałkami i OK pilota - stąd jeden skrypt z jednorazowym nonce (tylko ES5: stare telewizory),
/// wygląd bez właściwości, których nie znają (gap, inset, aspect-ratio).
/// </summary>
static class TvPage
{
    /// <summary>Kafelków na stronie: stare telewizory nie radzą sobie z tysiącami naraz.</summary>
    public const int PageSize = 60;

    /// <summary>Rozmiar miniatury kafelka i obrazu na cały ekran (dłuższy bok w pikselach).</summary>
    public const int TileSide = 480, ScreenSide = 1920;

    static string E(string s) => SharePage.E(s);

    static string Href(string name) => Uri.EscapeDataString(name);

    static StringBuilder Start(SharedFolder s, string title, string bodyClass)
    {
        var b = new StringBuilder(16 * 1024);
        b.Append("<!DOCTYPE html><html lang=\"").Append(L.IsEnglish ? "en" : "pl").Append("\"><head><meta charset=\"utf-8\">");
        b.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        b.Append("<meta name=\"robots\" content=\"noindex\">");
        b.Append("<title>").Append(E(title)).Append(title == s.Name ? "" : " - " + E(s.Name)).Append("</title>");
        b.Append("<link rel=\"stylesheet\" href=\"/_/tv.css\"></head><body class=\"").Append(bodyClass).Append("\">");
        return b;
    }

    static string Icon(TvItem i) => i.Kind switch
    {
        "folder" => "📁",
        "video" => "🎬",
        "audio" => "🎵",
        "image" => "🖼",
        _ => i.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "📕" : "📄",
    };

    /// <summary>Lista folderu jako kafelki, po <see cref="PageSize"/> na stronę.</summary>
    /// <param name="page">Numer strony od 1; poza zakresem = najbliższa istniejąca.</param>
    public static string Listing(SharedFolder s, string urlPath, IReadOnlyList<TvItem> items, int page, string nonce)
    {
        var parts = urlPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var title = parts.Length > 0 ? parts[^1] : s.Name;
        var b = Start(s, title, "tv");
        int pages = Math.Max(1, (items.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pages);

        b.Append("<header><h1>").Append(E(title)).Append("</h1><p class=\"muted\">")
         .Append(E(L.T($"Elementów: {items.Count}")));
        if (pages > 1) b.Append(" · ").Append(E(L.T($"strona {page} z {pages}")));
        b.Append("</p></header><main><nav class=\"actions\">");
        if (parts.Length > 0)
            b.Append("<a class=\"btn f\" id=\"up\" href=\"../\">⬅ ").Append(E(L.T("Folder wyżej"))).Append("</a>");
        if (items.FirstOrDefault(i => i.Kind == "image") is { } first)
            b.Append("<a class=\"btn f\" href=\"").Append(E(Href(first.Name))).Append("?view&amp;slides\">▶ ").Append(E(L.T("Pokaz zdjęć"))).Append("</a>");
        b.Append("<a class=\"btn f\" href=\"?tv=0\">").Append(E(L.T("Zwykły widok"))).Append("</a>");
        if (s.Login == ShareLogin.Password)
            b.Append("<form method=\"post\" action=\"/_/logout\"><button type=\"submit\" class=\"btn f\">").Append(E(L.T("Wyloguj"))).Append("</button></form>");
        b.Append("</nav>");

        if (items.Count == 0)
            b.Append("<p class=\"muted\">").Append(E(L.T("Folder jest pusty."))).Append("</p>");
        b.Append("<div class=\"grid\">");
        foreach (var item in items.Skip((page - 1) * PageSize).Take(PageSize))
        {
            var href = item.Kind switch
            {
                "folder" => Href(item.Name) + "/",
                "file" => Href(item.Name),
                _ => Href(item.Name) + "?view",
            };
            b.Append("<a class=\"tile f\" href=\"").Append(E(href)).Append('"');
            if (item.Kind == "file" && !item.Inline) b.Append(" download");
            b.Append("><span class=\"pic\"><span class=\"ico\">").Append(Icon(item)).Append("</span>");
            // Miniatura dopiero, gdy kafelek zbliża się do ekranu (data-src); bez niej zostaje ikona.
            if (item.Kind is "image" or "video")
                b.Append("<img data-src=\"").Append(E(Href(item.Name))).Append("?thumb=").Append(TileSide).Append("\" alt=\"\">"); // i18n: bez tłumaczenia
            b.Append("</span><span class=\"cap\">").Append(E(item.Name)).Append("</span></a>");
        }
        b.Append("</div>");
        if (pages > 1)
        {
            b.Append("<nav class=\"actions\">");
            if (page > 1) b.Append("<a class=\"btn f\" href=\"?page=").Append(page - 1).Append("\">‹ ").Append(E(L.T("Poprzednia strona"))).Append("</a>");
            if (page < pages) b.Append("<a class=\"btn f\" href=\"?page=").Append(page + 1).Append("\">").Append(E(L.T("Następna strona"))).Append(" ›</a>");
            b.Append("</nav>");
        }
        b.Append("</main><script nonce=\"").Append(nonce).Append("\">").Append(ListScript).Append("</script></body></html>");
        return b.ToString();
    }

    /// <summary>
    /// Zdjęcie / film / muzyka na cały ekran. Wszystkie pliki tego folderu są w stronie (ukryta lista), więc zmiana i pokaz
    /// zdjęć nie przeładowują strony.
    /// </summary>
    /// <param name="media">Pliki do przeglądania w kolejności listy.</param>
    /// <param name="index">Bieżący plik w <paramref name="media"/>.</param>
    /// <param name="slides">Zacznij od razu pokaz zdjęć.</param>
    public static string Viewer(SharedFolder s, string folderUrl, IReadOnlyList<TvItem> media, int index, bool slides, string nonce)
    {
        var name = media[index].Name;
        // „Folder” i Wstecz wracają na tę stronę listy, na której jest oglądany plik, a nie zawsze na pierwszą.
        string Back(TvItem m) => m.Page > 1 ? folderUrl + "?page=" + m.Page : folderUrl;
        var b = Start(s, name, "tv viewer");
        b.Append("<div id=\"stage\">");
        // Bez skryptu zostaje sam bieżący plik.
        b.Append("<noscript>").Append(media[index].Kind switch
        {
            "video" => $"<video src=\"{E(Href(name))}\" controls></video>",
            "audio" => $"<audio src=\"{E(Href(name))}\" controls></audio>",
            _ => $"<img src=\"{E(Href(name))}\" alt=\"{E(name)}\">",
        }).Append("</noscript></div>");
        b.Append("<nav id=\"bar\"><a class=\"btn f\" id=\"back\" href=\"").Append(E(Back(media[index]))).Append("\">⬅ ").Append(E(L.T("Folder"))).Append("</a>");
        b.Append("<button type=\"button\" class=\"btn f\" id=\"prev\">‹ ").Append(E(L.T("Poprzedni"))).Append("</button>");
        b.Append("<button type=\"button\" class=\"btn f\" id=\"play\" data-start=\"▶ ").Append(E(L.T("Pokaz zdjęć"))) // i18n: bez tłumaczenia
         .Append("\" data-stop=\"⏸ ").Append(E(L.T("Zatrzymaj pokaz"))).Append("\">▶</button>"); // i18n: bez tłumaczenia
        b.Append("<button type=\"button\" class=\"btn f\" id=\"next\">").Append(E(L.T("Następny"))).Append(" ›</button>");
        b.Append("<span id=\"title\"></span></nav>");
        b.Append("<p id=\"hint\" data-image=\"").Append(E(L.T("◀ ▶ zmiana · OK pokaz zdjęć · ▲ ▼ przyciski"))) // i18n: bez tłumaczenia
         .Append("\" data-video=\"").Append(E(L.T("◀ ▶ przewijanie · OK pauza · ▲ ▼ przyciski"))).Append("\"></p>"); // i18n: bez tłumaczenia
        b.Append("<p id=\"problem\" data-text=\"").Append(E(L.T("Ta przeglądarka nie pokazuje tego pliku."))).Append("\" data-open=\"").Append(E(L.T("Otwórz sam plik"))).Append("\"></p>"); // i18n: bez tłumaczenia
        b.Append("<ul id=\"media\" data-index=\"").Append(index).Append("\" data-slides=\"").Append(slides ? '1' : '0').Append("\">"); // i18n: bez tłumaczenia
        foreach (var m in media)
        {
            var href = E(Href(m.Name));
            b.Append("<li data-kind=\"").Append(m.Kind).Append("\" data-src=\"").Append(href).Append("\" data-name=\"").Append(E(m.Name)).Append('"'); // i18n: bez tłumaczenia
            b.Append(" data-back=\"").Append(E(Back(m))).Append('"'); // i18n: bez tłumaczenia
            if (m.Kind == "image") b.Append(" data-screen=\"").Append(href).Append("?thumb=").Append(ScreenSide).Append('"'); // i18n: bez tłumaczenia
            b.Append("></li>");
        }
        b.Append("</ul><script nonce=\"").Append(nonce).Append("\">").Append(ViewerScript).Append("</script></body></html>");
        return b.ToString();
    }

    // Kody klawiszy: strzałki 37-40, OK 13, Wstecz: 8 i 27 (klawiatura), 461 (LG), 10009 (Samsung); odtwarzanie: 415, 19,
    // 179, 10252 (pauza / odtwarzaj), 417 i 412 (przewijanie).

    // i18n: bez tłumaczenia
    const string ListScript = """
        (function () {
          var key = 'e3ktv:' + location.pathname;
          // „Folder wyżej” też wraca na tę stronę folderu nadrzędnego, z której się weszło.
          try {
            var page = /[?&]page=\d+/.exec(location.search), parent = location.pathname.replace(/[^\/]*\/$/, '');
            sessionStorage.setItem('e3ktvp:' + location.pathname, page ? '?' + page[0].slice(1) : '');
            var upLink = document.getElementById('up'), saved = sessionStorage.getItem('e3ktvp:' + parent);
            if (upLink && saved) upLink.setAttribute('href', '../' + saved);
          } catch (e) { }
          function all() { return Array.prototype.slice.call(document.querySelectorAll('.f')); }
          function show(el) {
            var r = el.getBoundingClientRect(), h = window.innerHeight, head = 0;
            var header = document.querySelector('header');
            if (header) head = header.offsetHeight;
            if (r.top < head + 8) window.scrollBy(0, r.top - head - 24);
            else if (r.bottom > h - 8) window.scrollBy(0, r.bottom - h + 24);
          }
          function focus(el) {
            if (!el) return;
            el.focus();
            show(el);
            try { if (el.className.indexOf('tile') >= 0) sessionStorage.setItem(key, el.getAttribute('href')); } catch (e) { }
            load();
          }
          function load() {
            var imgs = document.querySelectorAll('img[data-src]'), h = window.innerHeight;
            for (var i = 0; i < imgs.length; i++) {
              var img = imgs[i], r = img.parentNode.getBoundingClientRect();
              if (r.top > h * 2 || r.bottom < -h) continue;
              img.onerror = function () { this.parentNode.removeChild(this); };
              img.onload = function () { this.className = 'ready'; };
              img.src = img.getAttribute('data-src');
              img.removeAttribute('data-src');
            }
          }
          // Góra i dół: najbliższy element w sąsiednim wierszu; lewo i prawo: poprzedni i następny (przechodzi między wierszami).
          function vertical(list, cur, down) {
            var a = cur.getBoundingClientRect(), best = null, row = 1e9, side = 1e9;
            for (var i = 0; i < list.length; i++) {
              var b = list[i].getBoundingClientRect();
              var gap = down ? b.top - a.bottom : a.top - b.bottom;
              if (list[i] === cur || gap < -a.height / 2) continue;
              var dx = Math.abs((b.left + b.width / 2) - (a.left + a.width / 2));
              if (gap < row - 10 || (Math.abs(gap - row) <= 10 && dx < side)) { row = gap; side = dx; best = list[i]; }
            }
            return best;
          }
          document.addEventListener('keydown', function (e) {
            var code = e.keyCode, list = all(), cur = document.activeElement, i = list.indexOf(cur);
            if (code === 461 || code === 10009 || code === 27 || code === 8) {
              var up = document.getElementById('up');
              if (up) { e.preventDefault(); location.href = up.href; }
              return;
            }
            if (code < 37 || code > 40) return;
            e.preventDefault();
            if (i < 0) { focus(document.querySelector('.tile') || list[0]); return; }
            if (code === 37) focus(list[i - 1]);
            else if (code === 39) focus(list[i + 1]);
            else focus(vertical(list, cur, code === 40));
          });
          window.addEventListener('scroll', load);
          window.addEventListener('resize', load);
          var last = null;
          try { last = sessionStorage.getItem(key); } catch (e) { }
          var tiles = document.querySelectorAll('.tile'), start = tiles[0] || all()[0];
          for (var t = 0; t < tiles.length; t++) if (tiles[t].getAttribute('href') === last) start = tiles[t];
          focus(start);
          load();
        })();
        """;

    // i18n: bez tłumaczenia
    const string ViewerScript = """
        (function () {
          var SLIDE = 6000;
          var list = document.getElementById('media'), stage = document.getElementById('stage'), bar = document.getElementById('bar');
          var hint = document.getElementById('hint'), title = document.getElementById('title'), play = document.getElementById('play');
          var problem = document.getElementById('problem'), back = document.getElementById('back');
          var items = Array.prototype.slice.call(list.children);
          var index = parseInt(list.getAttribute('data-index'), 10) || 0;
          var timer = null, hide = null, media = null;
          function kind() { return items[index].getAttribute('data-kind'); }
          function attr(i, name) { return items[i].getAttribute('data-' + name); }
          // Kafelek tego pliku na liście dostaje zaznaczenie po powrocie.
          function remember() {
            try {
              var src = attr(index, 'src');
              sessionStorage.setItem('e3ktv:' + location.pathname.replace(/[^\/]*$/, ''), src + '?view');
              history.replaceState(null, '', src + '?view' + (timer ? '&slides' : ''));
            } catch (e) { }
          }
          function peek() {
            document.body.className = 'tv viewer peek';
            if (hide) clearTimeout(hide);
            hide = setTimeout(function () { if (!inBar()) document.body.className = 'tv viewer'; }, 4000);
          }
          function inBar() { return bar.contains(document.activeElement); }
          function fail(i) {
            if (i !== index) return;
            stage.innerHTML = '';
            problem.textContent = problem.getAttribute('data-text') + ' ';
            var a = document.createElement('a');
            a.href = attr(i, 'src');
            a.className = 'btn f';
            a.textContent = problem.getAttribute('data-open');
            problem.appendChild(a);
            a.focus();
          }
          function show(i) {
            if (i < 0 || i >= items.length) { peek(); return; }
            index = i;
            problem.textContent = '';
            stage.innerHTML = '';
            media = null;
            var k = kind(), el;
            if (k === 'image') {
              el = document.createElement('img');
              var full = attr(i, 'src');
              el.onerror = function () { if (this.getAttribute('src') !== full) this.src = full; else fail(i); };
              el.src = attr(i, 'screen') || full;
            } else {
              el = document.createElement(k);
              el.controls = true;
              el.autoplay = true;
              el.setAttribute('playsinline', '');
              el.onerror = function () { fail(i); };
              el.onended = function () { if (index === i && i + 1 < items.length) show(i + 1); };
              el.src = attr(i, 'src');
              media = el;
            }
            stage.appendChild(el);
            title.textContent = (i + 1) + ' / ' + items.length + '  ' + attr(i, 'name');
            back.href = attr(i, 'back');
            hint.textContent = hint.getAttribute(k === 'image' ? 'data-image' : 'data-video');
            play.disabled = !hasImages();
            if (i + 1 < items.length && attr(i + 1, 'screen')) (new Image()).src = attr(i + 1, 'screen');
            remember();
            peek();
          }
          function hasImages() {
            for (var i = 0; i < items.length; i++) if (attr(i, 'kind') === 'image') return true;
            return false;
          }
          // Następne zdjęcie (filmy i muzykę pokaz pomija), po ostatnim od początku.
          function nextImage() {
            for (var n = 1; n <= items.length; n++) {
              var i = (index + n) % items.length;
              if (attr(i, 'kind') === 'image') return i;
            }
            return index;
          }
          function slides(on) {
            if (timer) clearInterval(timer);
            timer = null;
            if (on && hasImages()) {
              timer = setInterval(function () { show(nextImage()); }, SLIDE);
              if (kind() !== 'image') show(nextImage());
            }
            play.textContent = play.getAttribute(timer ? 'data-stop' : 'data-start');
            remember();
            peek();
          }
          function step(by) {
            var on = !!timer;
            show(index + by);
            if (on) slides(true);
          }
          function seek(seconds) {
            if (!media) return;
            try { media.currentTime = Math.max(0, media.currentTime + seconds); } catch (e) { }
          }
          function toggle() {
            if (media) { if (media.paused) media.play(); else media.pause(); }
            else slides(!timer);
          }
          function closeBar() {
            if (document.activeElement) document.activeElement.blur();
            document.body.className = 'tv viewer';
          }
          function barMove(by) {
            var buttons = Array.prototype.filter.call(bar.querySelectorAll('.f'), function (b) { return !b.disabled; });
            var i = buttons.indexOf(document.activeElement) + by;
            if (i >= 0 && i < buttons.length) buttons[i].focus();
          }
          document.getElementById('prev').addEventListener('click', function () { step(-1); });
          document.getElementById('next').addEventListener('click', function () { step(1); });
          play.addEventListener('click', function () { slides(!timer); });
          stage.addEventListener('click', function () { if (kind() === 'image') slides(!timer); });
          document.addEventListener('keydown', function (e) {
            var code = e.keyCode;
            if (code === 461 || code === 10009 || code === 27 || code === 8) { e.preventDefault(); location.href = back.href; return; }
            if (code === 415 || code === 19 || code === 179 || code === 10252) { e.preventDefault(); toggle(); return; }
            if (code === 417 || code === 412) { e.preventDefault(); seek(code === 417 ? 30 : -30); return; }
            if (inBar()) {
              // OK na przycisku działa samo.
              if (code === 37 || code === 39) { e.preventDefault(); barMove(code === 39 ? 1 : -1); peek(); }
              else if (code === 38 || code === 40) { e.preventDefault(); closeBar(); }
              return;
            }
            if (problem.firstChild && code === 13) return;
            if (code === 38 || code === 40) {
              e.preventDefault();
              document.body.className = 'tv viewer peek';
              if (hide) clearTimeout(hide);
              (play.disabled ? back : play).focus();
              return;
            }
            if (code === 13) { e.preventDefault(); toggle(); return; }
            if (code !== 37 && code !== 39) return;
            e.preventDefault();
            var dir = code === 39 ? 1 : -1;
            if (media) { seek(10 * dir); peek(); }
            else step(dir);
          });
          show(index);
          slides(list.getAttribute('data-slides') === '1');
        })();
        """;

    // i18n: bez tłumaczenia
    public const string Css = """
        * { box-sizing: border-box; }
        html { background: #101014; }
        body { margin: 0; font: 24px/1.3 system-ui, -apple-system, "Segoe UI", Roboto, sans-serif; color: #f4f4f6; background: #101014; }
        @media (min-width: 1600px) { body { font-size: 30px; } }
        a { color: inherit; text-decoration: none; }
        header { position: -webkit-sticky; position: sticky; top: 0; z-index: 2; padding: .5em 1em; background: #101014; border-bottom: 2px solid #2b2b33; }
        h1 { margin: 0; font-size: 1.2em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        header p { margin: 0; font-size: .7em; }
        .muted { color: #a5a5b0; }
        main { padding: .5em 1% 2em; }
        .actions { display: flex; flex-wrap: wrap; align-items: center; padding: 0 .5%; }
        .actions form { margin: 0; }
        .btn { display: inline-block; margin: .3em .5em .3em 0; padding: .4em .9em; font: inherit; font-size: .8em; color: #f4f4f6; background: #26262e; border: 3px solid transparent; border-radius: 12px; cursor: pointer; }
        .btn[disabled] { opacity: .35; }
        .f:focus { outline: none; border-color: #5aa2ff; background: #2f3f58; }
        .grid { display: flex; flex-wrap: wrap; align-items: flex-start; }
        .tile { display: block; width: 23.5%; margin: .75%; padding: 6px; background: #1b1b21; border: 4px solid transparent; border-radius: 16px; }
        .tile:focus { transform: scale(1.04); }
        @media (max-width: 1000px) { .tile { width: 31.8333%; } }
        @media (max-width: 600px) { .tile { width: 48.5%; } }
        .pic { display: block; position: relative; padding-top: 66%; overflow: hidden; border-radius: 10px; background: #24242c; }
        .ico { position: absolute; left: 0; right: 0; top: 50%; margin-top: -.65em; text-align: center; font-size: 2.6em; line-height: 1.3; }
        .pic img { position: absolute; top: 0; left: 0; width: 100%; height: 100%; object-fit: cover; opacity: 0; }
        .pic img.ready { opacity: 1; }
        .cap { display: block; margin-top: .3em; font-size: .75em; text-align: center; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .viewer { overflow: hidden; background: #000; }
        #stage { position: fixed; top: 0; left: 0; right: 0; bottom: 0; display: flex; align-items: center; justify-content: center; }
        #stage img, #stage video { position: absolute; top: 0; left: 0; width: 100%; height: 100%; object-fit: contain; }
        #stage audio { width: 70%; }
        #bar { position: fixed; top: 0; left: 0; right: 0; z-index: 2; display: flex; align-items: center; flex-wrap: wrap; padding: .3em .8em; background: rgba(0,0,0,.75); opacity: 0; }
        #title { margin-left: .5em; font-size: .75em; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 45%; }
        #hint { position: fixed; bottom: 0; left: 0; right: 0; z-index: 2; margin: 0; padding: .4em; text-align: center; font-size: .65em; color: #c9c9d2; background: rgba(0,0,0,.6); opacity: 0; }
        .peek #bar, .peek #hint, #bar:focus-within { opacity: 1; }
        #problem { position: fixed; top: 45%; left: 0; right: 0; z-index: 1; text-align: center; }
        #problem:empty { display: none; }
        #media { display: none; }
        """;
}
