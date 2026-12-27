using System.Diagnostics;
using System.Text.Json;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Okno otwartego programu na wierzch (KDE Plasma). Na Wayland KWin podnosi okno innego programu tylko z tokenem
/// aktywacji, którego Explorer3000 (XWayland) nie dostaje - program, który już działa (Obsidian, Kate, przeglądarka),
/// dostawał plik w oknie schowanym pod spodem. Po uruchomieniu prosimy KWin (skrypt przez D-Bus) o aktywację okna
/// tego programu - z nazwą pliku w tytule, jeśli jest - ale tylko gdy aktywny jest nadal Explorer3000 albo ten
/// program (użytkownik nie przełączył się w międzyczasie gdzie indziej).
/// </summary>
public static class WindowRaise
{
    static bool Available =>
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase)
        && Desktop.Which("dbus-send") != null;

    /// <summary>Po uruchomieniu programu: dwie próby (okno albo jego tytuł może pojawić się z opóźnieniem).</summary>
    public static void AfterLaunch(DesktopApp? app, IReadOnlyList<string> files)
    {
        if (app == null || !Available) return;
        var keys = DesktopApps.WindowKeys(app);
        var names = files.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).ToList();
        _ = Task.Run(async () =>
        {
            await Task.Delay(900);
            try { await RunScriptAsync(Script(keys, names!, Environment.ProcessId)); }
            catch (Exception ex) { ErrorLog.Write(ex, "WindowRaise"); }
        });
    }

    /// <summary>
    /// Własne okno na wierzch. Przy natywnym Waylandzie program sam nie przywróci zminimalizowanego okna (xdg-shell
    /// nie ma takiej prośby, a Avalonia nie obsługuje tokenu aktywacji), więc np. po Super+E prosi o to KWin.
    /// </summary>
    public static void Self()
    {
        if (!Available) return;
        _ = Task.Run(async () =>
        {
            try { await RunScriptAsync(SelfScript(Environment.ProcessId), secondTry: false); }
            catch (Exception ex) { ErrorLog.Write(ex, "WindowRaise"); }
        });
    }

    /// <summary>Skrypt KWin 6: przywraca okna procesu i aktywuje to najwyżej w stosie (okno dialogowe nad głównym).</summary>
    // i18n: bez tłumaczenia - kod JavaScript dla KWin
    internal static string SelfScript(int pid) => $$"""
        let top = null;
        for (const w of workspace.stackingOrder) {
            if (w.pid !== {{pid}} || !(w.normalWindow || w.dialog)) continue;
            if (w.minimized) w.minimized = false;
            top = w;
        }
        if (top) workspace.activeWindow = top;
        """;

    const int SecondTryMs = 2500;

    /// <summary>Skrypt KWin 6: okno programu (najwyżej w stosie; z nazwą pliku w tytule ma pierwszeństwo).</summary>
    // i18n: bez tłumaczenia - kod JavaScript dla KWin
    internal static string Script(IReadOnlyList<string> keys, IReadOnlyList<string> names, int ownPid) => $$"""
        const keys = {{JsonSerializer.Serialize(keys)}};
        const names = {{JsonSerializer.Serialize(names)}};
        const ownPid = {{ownPid}};
        function isTarget(w) {
            // Sam ostatni człon też wystarcza: „md.obsidian.Obsidian” to okno programu „obsidian”.
            return [w.desktopFileName, w.resourceClass].some(n => {
                const name = (n || "").toLowerCase();
                return keys.includes(name) || keys.includes(name.split(".").pop());
            });
        }
        function isUs(w) { return w.pid === ownPid || (w.resourceClass || "").toLowerCase().includes("explorer3000"); }
        let raised = false;
        function raise() {
            const active = workspace.activeWindow;
            // Po udanej próbie druga poprawia tylko wybór okna: kto wrócił już do Explorer3000, zostaje w nim.
            if (active && !isTarget(active) && (raised || !isUs(active))) return;
            let best = null, byName = null;
            for (const w of workspace.stackingOrder) {
                if (!w.normalWindow || !isTarget(w)) continue;
                best = w;
                if (names.some(n => (w.caption || "").includes(n))) byName = w;
            }
            const target = byName || best;
            if (!target) return;
            raised = true;
            if (target === active) return;
            if (target.minimized) target.minimized = false;
            workspace.activeWindow = target;
        }
        raise();
        const again = new QTimer();
        again.singleShot = true;
        again.interval = {{SecondTryMs}};
        again.timeout.connect(raise);
        again.start();
        """;

    static async Task RunScriptAsync(string script, bool secondTry = true)
    {
        var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r ? r : Path.GetTempPath();
        var name = "explorer3000-raise-" + Guid.NewGuid().ToString("N")[..12];
        var file = Path.Combine(dir, name + ".js");
        await File.WriteAllTextAsync(file, script);
        try
        {
            var reply = await DbusSend("/Scripting", "org.kde.kwin.Scripting.loadScript", "string:" + file, "string:" + name);
            if (!reply.Contains("int32 ")) return;
            // „start” uruchamia wszystko, co czeka. Po numerze (/Scripting/Script<n>) się nie da: KWin bierze go z liczby
            // skryptów, więc przy kilku plikach naraz trafia na numer innego, jeszcze działającego skryptu.
            await DbusSend("/Scripting", "org.kde.kwin.Scripting.start");
            await Task.Delay(secondTry ? SecondTryMs + 500 : 500); // usunięty wcześniej skrypt nie zrobiłby drugiej próby
            await DbusSend("/Scripting", "org.kde.kwin.Scripting.unloadScript", "string:" + name);
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    static async Task<string> DbusSend(string path, string method, params string[] args)
    {
        var psi = new ProcessStartInfo("dbus-send") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "--session", "--print-reply", "--dest=org.kde.KWin", path, method }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(5000);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(); } catch { } }
        return await output;
    }
}
