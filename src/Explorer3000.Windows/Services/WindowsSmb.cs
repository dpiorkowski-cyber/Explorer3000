using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Services;

/// <summary>
/// Udział SMB Windows: <c>New-SmbShare</c> / <c>Remove-SmbShare</c> w PowerShellu z oknem administratora (UAC),
/// uprawnienie udziału tylko dla konta, które uruchomiło program (UAC może podnieść inne konto - stąd jawnie),
/// reguły zapory „Udostępnianie plików i drukarek” w profilu „Prywatna”. Stan bez administratora przez
/// <c>NetShareGetInfo</c> (opis „Explorer3000 &lt;id&gt;” odróżnia nasze udziały od cudzych).
/// </summary>
public sealed class WindowsSmb : ISystemShares
{
    public string? Validate(SharedFolder share) =>
        share.Login == ShareLogin.Guest
            ? L.T("Windows nie wpuszcza gości do udziałów SMB (wyłączone od Windows 10 ze względów bezpieczeństwa). Wybierz logowanie kontem albo sposób FTPS.")
            : null;

    public string LoginHelp(SharedFolder share) =>
        L.T($"Na drugim komputerze zaloguj się kontem Windows tego komputera ({Account}) i jego hasłem - przy koncie Microsoft to adres e-mail i hasło konta (nie PIN). Konto bez hasła nie połączy się przez sieć.");

    static string Account => Environment.UserDomainName + "\\" + Environment.UserName;

    static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    public void Start(SharedFolder share)
    {
        // Folder z ograniczonym dostępem dla innych kont: uprawnienia NTFS zostają, udział dodaje tylko dostęp przez sieć.
        var access = share.ReadOnly ? "-ReadAccess" : "-ChangeAccess";
        var taken = L.T($"Udział o nazwie „{share.Name.Trim()}” już jest w systemie (nie z Explorer3000) - zmień nazwę udostępnienia.");
        // Przejmowany udział systemowy ($r): ta sama nazwa - zastąpiony; inna - usunięty dopiero po utworzeniu nowego.
        RunElevated($@"
$n = {Quote(share.Name.Trim())}
$r = {(share.ReplaceSystemShare is { } rep ? Quote(rep) : "$null")}
$old = Get-SmbShare -Name $n -ErrorAction SilentlyContinue
if ($old) {{
  if (-not ($old.Description -like 'Explorer3000*') -and $n -ne $r) {{ throw {Quote(taken)} }}
  Remove-SmbShare -Name $n -Force
}}
New-SmbShare -Name $n -Path {Quote(share.Path)} -Description {Quote(SmbNames.Comment(share))} {access} {Quote(Account)} -FolderEnumerationMode AccessBased | Out-Null
if ($r -and $r -ne $n) {{ Remove-SmbShare -Name $r -Force -ErrorAction SilentlyContinue }}
Get-NetFirewallRule -Group '@FirewallAPI.dll,-28502' -ErrorAction SilentlyContinue | Where-Object {{ $_.Profile.ToString() -match 'Private|Any' }} | Enable-NetFirewallRule
"); // i18n: bez tłumaczenia
        if (!IsActive(share)) throw new ShareException(L.T("Udział SMB nie powstał (Windows nie zgłosił błędu)."));
    }

    public void Stop(SharedFolder share)
    {
        if (!IsActive(share)) return;
        RunElevated($@"
$n = {Quote(share.Name.Trim())}
$old = Get-SmbShare -Name $n -ErrorAction SilentlyContinue
if ($old -and $old.Description -like 'Explorer3000*') {{ Remove-SmbShare -Name $n -Force }}
"); // i18n: bez tłumaczenia
    }

    public bool IsActive(SharedFolder share) =>
        Remark(share.Name.Trim()) is { } remark && remark == SmbNames.Comment(share);

    public IReadOnlyList<string> Addresses(SharedFolder share, IReadOnlyList<LanAddress> lan)
    {
        var name = share.Name.Trim();
        var list = new List<string> { $@"\\{Environment.MachineName}\{name}" };
        list.AddRange(lan.Select(a => $@"\\{a.Address}\{name}"));
        return list;
    }

    /// <summary>
    /// Skrypt PowerShella w oknie administratora (UAC). Błąd skryptu wraca przez plik tymczasowy (podniesiony proces
    /// nie ma naszego wyjścia). Anulowane okno UAC = komunikat.
    /// </summary>
    internal static void RunElevated(string script)
    {
        var errFile = Path.Combine(Path.GetTempPath(), "e3k-smb-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        var full = "$ErrorActionPreference = 'Stop'\ntry {\n" + script + "\n} catch { $_.Exception.Message | Set-Content -Encoding UTF8 -LiteralPath " + Quote(errFile) + "; exit 1 }"; // i18n: bez tłumaczenia
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            }) ?? throw new ShareException(L.T("Nie udało się uruchomić PowerShella."));
            if (!p.WaitForExit(60000)) throw new ShareException(L.T("PowerShell nie skończył w ciągu minuty."));
            if (p.ExitCode != 0)
            {
                string msg = "";
                try { msg = File.ReadAllText(errFile).Trim(); } catch { }
                throw new ShareException(msg.Length > 0 ? msg : L.T($"PowerShell zakończył się kodem {p.ExitCode}."));
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new ShareException(L.T("Anulowano okno administratora - udział SMB wymaga uprawnień administratora."));
        }
        finally
        {
            try { File.Delete(errFile); } catch { }
        }
    }

    // ---- NetShareGetInfo poziom 1: nazwa, typ, opis - bez administratora.

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShareInfo1
    {
        public string Name;
        public uint Type;
        public string Remark;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareGetInfo(string? server, string name, int level, out IntPtr buffer);

    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buffer);

    static string? Remark(string name)
    {
        if (NetShareGetInfo(null, name, 1, out var buf) != 0) return null;
        try { return Marshal.PtrToStructure<ShareInfo1>(buf).Remark; }
        finally { NetApiBufferFree(buf); }
    }
}
