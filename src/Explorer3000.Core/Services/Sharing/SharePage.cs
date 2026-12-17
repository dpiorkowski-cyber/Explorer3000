using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// HTML strony HTTPS udostępnienia: logowanie, lista plików, komunikaty. Bez skryptów (CSP <c>script-src</c> brak),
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
        b.Append("<p class=\"muted small\">").Append(E(L.T("Hasło i kod QR są w oknie udostępnienia w Explorer3000 na komputerze."))).Append("</p></main>");
        return End(b);
    }

    public static string Message(SharedFolder s, string title, string text)
    {
        var b = Start(s, title);
        b.Append("<main class=\"card\"><h1>").Append(E(title)).Append("</h1><p>").Append(E(text)).Append("</p>");
        b.Append("<p><a href=\"/\">").Append(E(L.T("Do udostępnionego folderu"))).Append("</a></p></main>");
        return End(b);
    }

    public static string Listing(SharedFolder s, string urlPath, IReadOnlyList<FileSystemInfo> entries, int uploaded, string? error)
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

        b.Append("<div class=\"tools\"><a class=\"button\" href=\"?zip\">").Append(E(L.T("Pobierz folder (zip)"))).Append("</a></div>");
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
                bool download = !dir && !HttpsShareServer.ContentType(e.Name).Inline;
                b.Append("<li><a class=\"name\" href=\"").Append(E(link)).Append(download ? "\" download>" : "\">").Append("<span class=\"icon\">")
                 .Append(dir ? "📁" : Icon(e.Name)).Append("</span><span class=\"text\">").Append(E(e.Name)).Append("</span></a>");
                b.Append("<span class=\"meta\">");
                if (e is FileInfo f)
                {
                    b.Append(E(Fmt.Size(f.Length))).Append(" · ");
                    b.Append(E(f.LastWriteTime.ToString("yyyy-MM-dd HH:mm")));
                    b.Append(" <a class=\"dl\" href=\"").Append(E(link)).Append("?dl\" download title=\"").Append(E(L.T("Pobierz"))).Append("\">⬇</a>");
                }
                else
                    b.Append(E(e.LastWriteTime.ToString("yyyy-MM-dd HH:mm")));
                b.Append("</span></li>");
            }
            b.Append("</ul>");
        }
        b.Append("</main>");
        return End(b);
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
    static string E(string s)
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
        .upload { margin: 0 0 16px; padding: 12px; border: 1px dashed var(--line); border-radius: 8px; }
        .upload label { margin-top: 0; } .upload p { margin: 10px 0 0; }
        .list { list-style: none; margin: 0; padding: 0; background: var(--card); border: 1px solid var(--line); border-radius: 10px; overflow: hidden; }
        .list li { display: flex; align-items: center; gap: 12px; padding: 0 12px; border-top: 1px solid var(--line); min-height: 56px; }
        .list li:first-child { border-top: 0; }
        .name { flex: 1; min-width: 0; display: flex; align-items: center; gap: 12px; padding: 12px 0; color: var(--fg); }
        .name:focus, .name:hover { color: var(--accent); }
        .icon { font-size: 1.4em; width: 1.5em; text-align: center; flex: none; }
        .text { overflow-wrap: anywhere; }
        .meta { flex: none; color: var(--muted); font-size: .85em; text-align: right; }
        .dl { display: inline-block; padding: 8px; font-size: 1.2em; }
        @media (max-width: 560px) { .list li { flex-wrap: wrap; gap: 0 12px; } .meta { width: 100%; text-align: left; padding: 0 0 10px calc(1.5em * 1.4 + 12px); margin-top: -8px; } }
        """;
}
