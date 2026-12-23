using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Services;

/// <summary>
/// Usługi plików ustawione w Windows poza programem: udziały SMB (bez administracyjnych C$, ADMIN$ i bez udziałów
/// Explorer3000), serwer OpenSSH, FTP z IIS, FileZilla Server. Odczyt jednym PowerShellem bez administratora;
/// zatrzymanie / uruchomienie usługi przez okno administratora (UAC).
/// </summary>
public sealed class SystemServicesWindows : ISystemServiceScanner
{
    // i18n: bez tłumaczenia
    const string ScanScript = """
$ErrorActionPreference = 'SilentlyContinue'
$r = [ordered]@{}
$r.shares = @(Get-SmbShare | Where-Object { -not $_.Special -and "$($_.ShareType)" -eq 'FileSystemDirectory' } | ForEach-Object {
  [ordered]@{ n = $_.Name; p = $_.Path; d = "$($_.Description)"; a = @(Get-SmbShareAccess -Name $_.Name | ForEach-Object { "$($_.AccountName)|$($_.AccessRight)|$($_.AccessControlType)" }) } })
$r.services = @(Get-Service -Name 'sshd','ftpsvc','filezilla-server','FileZilla Server' | ForEach-Object {
  $id = (Get-CimInstance Win32_Service -Filter "Name='$($_.Name)'").ProcessId
  [ordered]@{ n = $_.Name; s = "$($_.Status)"; p = @(if ($id) { Get-NetTCPConnection -State Listen -OwningProcess $id | ForEach-Object LocalPort | Sort-Object -Unique }) } })
$r | ConvertTo-Json -Depth 5 -Compress
"""; // i18n: bez tłumaczenia

    public IReadOnlyList<SystemService> Scan()
    {
        var json = RunPowerShell(ScanScript);
        var list = new List<SystemService>();
        if (json == null) return list;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        foreach (var sh in Items(root, "shares"))
        {
            var name = Str(sh, "n");
            if (name.Length == 0 || SmbNames.IsOurs(Str(sh, "d"))) continue;
            var access = sh.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new List<string>();
            list.Add(SystemServices.WindowsShare(name, Str(sh, "p"), access));
        }
        foreach (var sv in Items(root, "services"))
        {
            var name = Str(sv, "n");
            bool running = Str(sv, "s") == "Running";
            // Porty, na których proces usługi naprawdę nasłuchuje (bez portu administracji FileZilla 14148).
            var ports = sv.TryGetProperty("p", out var pa) && pa.ValueKind == JsonValueKind.Array
                ? pa.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).Where(x => x != 14148).ToList()
                : new List<int>();
            if (name.Equals("sshd", StringComparison.OrdinalIgnoreCase))
            {
                var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ssh", "sshd_config");
                IEnumerable<string> lines;
                try { lines = File.ReadAllLines(cfg); } catch { lines = Array.Empty<string>(); }
                if (ports.Count > 0) lines = lines.Prepend($"Port {ports[0]}"); // i18n: bez tłumaczenia - port z nasłuchu ma pierwszeństwo przed plikiem
                var s = SystemServices.Sshd(lines, cfg, new[] { "sshd" });
                s.Running = running;
                list.Add(s);
            }
            else if (name.Equals("ftpsvc", StringComparison.OrdinalIgnoreCase))
                list.AddRange(IisFtp(running));
            else
            {
                var s = new SystemService
                {
                    Key = "ftp:filezilla", Kind = SystemServiceKind.Ftp, Name = "FileZilla Server", Port = ports.Count > 0 ? ports[0] : 21, Running = running,
                    PathNote = L.T("foldery w ustawieniach FileZilla Server"), Source = "FileZilla Server", Units = new[] { name }, ReadOnly = false,
                };
                s.Info.Add(L.T("Szczegóły (szyfrowanie, konta) w oknie administracji FileZilla Server."));
                list.Add(s);
            }
        }
        return list;
    }

    /// <summary>
    /// Witryny FTP z IIS (applicationHost.config - zwykle czytelny tylko dla administratora; wtedy jeden ogólny wpis).
    /// </summary>
    static IEnumerable<SystemService> IisFtp(bool running)
    {
        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "config", "applicationHost.config");
        var list = new List<SystemService>();
        try
        {
            var x = XDocument.Load(cfg);
            foreach (var site in x.Descendants("site"))
            {
                var binding = site.Descendants("binding").FirstOrDefault(b => (string?)b.Attribute("protocol") == "ftp");
                if (binding == null) continue;
                var info = ((string?)binding.Attribute("bindingInformation") ?? "*:21:").Split(':');
                int port = info.Length > 1 && int.TryParse(info[1], out var p) ? p : 21;
                var dir = site.Descendants("virtualDirectory").FirstOrDefault(v => (string?)v.Attribute("path") == "/");
                var ssl = site.Descendants("ssl").FirstOrDefault();
                var policy = (string?)ssl?.Attribute("controlChannelPolicy") ?? "SslRequire";
                var name = (string?)site.Attribute("name") ?? "FTP";
                var s = new SystemService
                {
                    Key = "ftp:iis:" + name, Kind = SystemServiceKind.Ftp, Name = L.T($"IIS FTP: {name}"), Port = port, Running = running,
                    Path = Environment.ExpandEnvironmentVariables((string?)dir?.Attribute("physicalPath") ?? ""), Source = cfg,
                    Units = new[] { "ftpsvc" }, ReadOnly = false,
                };
                if (policy.Equals("SslAllow", StringComparison.OrdinalIgnoreCase)) s.Warnings.Add(L.T("Szyfrowanie (FTPS) nieobowiązkowe: klient może połączyć się bez niego."));
                if (site.Descendants("anonymousAuthentication").Any(a => (string?)a.Attribute("enabled") == "true")) s.Warnings.Add(L.T("Logowanie anonimowe (bez hasła)."));
                list.Add(s);
            }
        }
        catch { }
        if (list.Count == 0)
        {
            var s = new SystemService
            {
                Key = "ftp:iis", Kind = SystemServiceKind.Ftp, Name = "IIS FTP", Port = 21, Running = running,
                PathNote = L.T("foldery w ustawieniach IIS"), Source = "IIS", Units = new[] { "ftpsvc" }, ReadOnly = false,
            };
            s.Info.Add(L.T("Szczegóły w Menedżerze internetowych usług informacyjnych (IIS)."));
            list.Add(s);
        }
        return list;
    }

    static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : v.ValueKind == JsonValueKind.Object ? new[] { v } : Enumerable.Empty<JsonElement>()
            : Enumerable.Empty<JsonElement>();

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static string? RunPowerShell(string script)
    {
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + script));
            var psi = new ProcessStartInfo(SystemTools.PowerShell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20000))
            {
                try { p.Kill(); } catch { }
                return null;
            }
            var text = outTask.Result.Trim();
            return text.StartsWith('{') ? text : null;
        }
        catch { return null; }
    }

    public async Task<string?> SetRunningAsync(SystemService s, bool run)
    {
        if (s.Units.Count == 0) return L.T("Tej usługi nie da się zatrzymać z programu.");
        var n = "'" + s.Units[0].Replace("'", "''") + "'";
        // Zatrzymanie razem z autostartem (inaczej wraca po restarcie Windows).
        var script = run
            ? $"Set-Service -Name {n} -StartupType Automatic; Start-Service -Name {n}"
            : $"Stop-Service -Name {n} -Force; Set-Service -Name {n} -StartupType Manual"; // i18n: bez tłumaczenia
        try
        {
            await Task.Run(() => WindowsSmb.RunElevated(script)).ConfigureAwait(false);
            return null;
        }
        catch (ShareException ex)
        {
            return ex.Message;
        }
    }
}
