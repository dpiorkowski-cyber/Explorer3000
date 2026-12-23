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

    /// <summary>Klucze okna programu: identyfikator .desktop (pełny i ostatni człon) i nazwa programu z Exec.</summary>
    public static List<string> Keys(DesktopApp app)
    {
        var keys = new List<string>();
        void Add(string? k)
        {
            if (!string.IsNullOrWhiteSpace(k) && !keys.Contains(k.ToLowerInvariant())) keys.Add(k.ToLowerInvariant());
        }
        var id = app.Id.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase) ? app.Id[..^8] : app.Id;
        Add(id);
        Add(id.Split('.')[^1]);
        var argv = DesktopApps.SplitExec(app.Exec);
        if (argv.Count > 0 && Path.GetFileName(argv[0]) is var exe && exe is not ("flatpak" or "env" or "sh" or "bash" or "snap")) Add(exe);
        return keys;
    }

    /// <summary>Po uruchomieniu programu: dwie próby (okno albo jego tytuł może pojawić się z opóźnieniem).</summary>
    public static void AfterLaunch(DesktopApp? app, IReadOnlyList<string> files)
    {
        if (app == null || !Available) return;
        var keys = Keys(app);
        var names = files.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).ToList();
        _ = Task.Run(async () =>
        {
            foreach (var delay in new[] { 900, 2500 })
            {
                await Task.Delay(delay);
                try { await RunScriptAsync(Script(keys, names!, Environment.ProcessId)); }
                catch (Exception ex) { ErrorLog.Write(ex, "WindowRaise"); return; }
            }
        });
    }

    /// <summary>Skrypt KWin 6: okno programu (najwyżej w stosie; z nazwą pliku w tytule ma pierwszeństwo).</summary>
    // i18n: bez tłumaczenia - kod JavaScript dla KWin
    internal static string Script(IReadOnlyList<string> keys, IReadOnlyList<string> names, int ownPid) => $$"""
        const keys = {{JsonSerializer.Serialize(keys)}};
        const names = {{JsonSerializer.Serialize(names)}};
        const ownPid = {{ownPid}};
        function isTarget(w) {
            const d = (w.desktopFileName || "").toLowerCase(), r = (w.resourceClass || "").toLowerCase();
            return keys.includes(d) || keys.includes(r);
        }
        function isUs(w) { return w.pid === ownPid || (w.resourceClass || "").toLowerCase().includes("explorer3000"); }
        const active = workspace.activeWindow;
        if (!active || isUs(active) || isTarget(active)) {
            let best = null, byName = null;
            for (const w of workspace.stackingOrder) {
                if (!w.normalWindow || !isTarget(w)) continue;
                best = w;
                if (names.some(n => (w.caption || "").includes(n))) byName = w;
            }
            const target = byName || best;
            if (target && target !== active) {
                if (target.minimized) target.minimized = false;
                workspace.activeWindow = target;
            }
        }
        """;

    static async Task RunScriptAsync(string script)
    {
        var dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } r ? r : Path.GetTempPath();
        var name = "explorer3000-raise-" + Guid.NewGuid().ToString("N")[..12];
        var file = Path.Combine(dir, name + ".js");
        await File.WriteAllTextAsync(file, script);
        try
        {
            var reply = await DbusSend("/Scripting", "org.kde.kwin.Scripting.loadScript", "string:" + file, "string:" + name);
            var id = reply.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("int32 "))?[6..];
            if (id == null || !int.TryParse(id, out var n) || n < 0) return;
            await DbusSend("/Scripting/Script" + n, "org.kde.kwin.Script.run");
            await Task.Delay(300);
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
