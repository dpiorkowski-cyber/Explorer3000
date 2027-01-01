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
            ? L.T("Windows nie wpuszcza gości do udziałów SMB (wyłączone od Windows 10 ze względów bezpieczeństwa). Wybierz „Osobne konto do udziałów” (kreator założy je jednym oknem administratora) albo sposób FTPS.")
            : null;

    public string LoginHelp(SharedFolder share) => share.SeparateAccount
        ? L.T($"Na drugim komputerze zaloguj się osobnym kontem do udziałów ({SeparateAccountFull ?? L.T("jeszcze nie założone - kreator przy starcie")}) i jego hasłem - szczegóły udziału pokazują je i kopiują. Nazwa i hasło Twojego konta Windows zostają tylko na tym komputerze.")
        : L.T($"Na drugim komputerze zaloguj się kontem Windows tego komputera ({Account}) i jego hasłem - przy koncie Microsoft to adres e-mail i hasło konta (nie PIN). Konto bez hasła nie połączy się przez sieć.");

    static string Account => Environment.UserDomainName + "\\" + Environment.UserName;

    /// <summary>Osobne konto do udziałów: nazwa (z ustawień) albo null, gdy kreator jeszcze go nie założył.</summary>
    public static string? SeparateAccountName => App.Config.SambaLogin is { Length: > 0 } n ? n : null;

    /// <summary>KOMPUTER\konto - tak wpisuje się je przy logowaniu z innego komputera.</summary>
    public static string? SeparateAccountFull => SeparateAccountName is { } n ? Environment.MachineName + "\\" + n : null;

    /// <summary>Konto, które dostaje dostęp do udziału.</summary>
    static string ShareAccount(SharedFolder share) => share.SeparateAccount
        ? SeparateAccountFull ?? throw new ShareException(L.T("Osobne konto do udziałów nie jest jeszcze założone - uruchom „Skonfiguruj konto…”."))
        : Account;

    static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

    public void Start(SharedFolder share)
    {
        // Folder z ograniczonym dostępem dla innych kont: uprawnienia NTFS zostają, udział dodaje tylko dostęp przez sieć.
        var access = share.ReadOnly ? "-ReadAccess" : "-ChangeAccess";
        var taken = L.T($"Udział o nazwie „{share.Name.Trim()}” już jest w systemie (nie z Explorer3000) - zmień nazwę udostępnienia.");
        var who = ShareAccount(share);
        // Osobne konto: musi istnieć, a uprawnienia NTFS folderu go nie znają - dostaje odczyt albo zmianę (z dziedziczeniem).
        var separate = share.SeparateAccount ? $@"
if (-not (Get-LocalUser -Name {Quote(SeparateAccountName!)} -ErrorAction SilentlyContinue)) {{ throw {Quote(L.T("Osobne konto do udziałów nie istnieje - uruchom „Skonfiguruj konto…” w szczegółach udziału."))} }}
& icacls.exe {Quote(share.Path)} /grant {Quote(who + (share.ReadOnly ? ":(OI)(CI)RX" : ":(OI)(CI)M"))} | Out-Null
if ($LASTEXITCODE -ne 0) {{ throw 'icacls' }}" : "";
        // Przejmowany udział systemowy ($r): ta sama nazwa - zastąpiony; inna - usunięty dopiero po utworzeniu nowego.
        RunElevated($@"
$n = {Quote(share.Name.Trim())}
$r = {(share.ReplaceSystemShare is { } rep ? Quote(rep) : "$null")}{separate}
$old = Get-SmbShare -Name $n -ErrorAction SilentlyContinue
if ($old) {{
  if (-not ($old.Description -like 'Explorer3000*') -and $n -ne $r) {{ throw {Quote(taken)} }}
  Remove-SmbShare -Name $n -Force
}}
New-SmbShare -Name $n -Path {Quote(share.Path)} -Description {Quote(SmbNames.Comment(share))} {access} {Quote(who)} -FolderEnumerationMode AccessBased | Out-Null
if ($r -and $r -ne $n) {{ Remove-SmbShare -Name $r -Force -ErrorAction SilentlyContinue }}
Get-NetFirewallRule -Group '@FirewallAPI.dll,-28502' -ErrorAction SilentlyContinue | Where-Object {{ $_.Profile.ToString() -match 'Private|Any' }} | Enable-NetFirewallRule
"); // i18n: bez tłumaczenia
        if (!IsActive(share)) throw new ShareException(L.T("Udział SMB nie powstał (Windows nie zgłosił błędu)."));
    }

    public void Stop(SharedFolder share)
    {
        if (!IsActive(share)) return;
        // Osobne konto: jego wpis w uprawnieniach NTFS folderu znika razem z udziałem.
        var separate = share.SeparateAccount && SeparateAccountFull is { } who
            ? $"\n& icacls.exe {Quote(share.Path)} /remove:g {Quote(who)} | Out-Null" : "";
        RunElevated($@"
$n = {Quote(share.Name.Trim())}
$old = Get-SmbShare -Name $n -ErrorAction SilentlyContinue
if ($old -and $old.Description -like 'Explorer3000*') {{ Remove-SmbShare -Name $n -Force }}{separate}
"); // i18n: bez tłumaczenia
    }

    /// <summary>
    /// Kreator osobnego konta: lokalne konto Windows z hasłem (bez wygasania, poza grupą Użytkownicy - nie zaloguje się
    /// przy komputerze, ukryte na ekranie logowania), jedno okno UAC. Konto programu pod starą nazwą - zmiana nazwy
    /// (ten sam SID, więc uprawnienia udziałów zostają). <paramref name="disconnect"/>: zamyka sesje SMB tego konta, żeby
    /// połączone komputery zalogowały się od nowa. Hasło przez plik tymczasowy w profilu (nie w wierszu poleceń).
    /// </summary>
    public static void SetupAccount(string name, string? oldName, string password, bool disconnect)
    {
        var taken = L.T($"Konto „{name}” już jest w systemie (nie z Explorer3000) - wybierz inną nazwę.");
        var file = Path.Combine(Path.GetTempPath(), "e3k-acc-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        File.WriteAllText(file, password, new UTF8Encoding(false));
        try
        {
            RunElevated($@"
$u = {Quote(name)}
$o = {(oldName is { Length: > 0 } && oldName != name ? Quote(oldName) : "$null")}
$d = {Quote(SmbNames.ShareAccountDescription)}
$f = {Quote(file)}
$p = ConvertTo-SecureString ([IO.File]::ReadAllText($f)) -AsPlainText -Force
Remove-Item -LiteralPath $f -Force
$acc = Get-LocalUser -Name $u -ErrorAction SilentlyContinue
if (-not $acc -and $o) {{
  $prev = Get-LocalUser -Name $o -ErrorAction SilentlyContinue
  if ($prev -and $prev.Description -eq $d) {{ Rename-LocalUser -Name $o -NewName $u; $acc = Get-LocalUser -Name $u }}
}}
if ($acc) {{
  if ($acc.Description -ne $d) {{ throw {Quote(taken)} }}
  Set-LocalUser -Name $u -Password $p -PasswordNeverExpires $true
  Enable-LocalUser -Name $u
  $a = [ADSI]('WinNT://./' + $u + ',user')
  if ($a.IsAccountLocked) {{ $a.IsAccountLocked = $false; $a.SetInfo() }}
}} else {{
  New-LocalUser -Name $u -Password $p -PasswordNeverExpires -UserMayNotChangePassword -AccountNeverExpires -Description $d | Out-Null
}}
$k = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList'
New-Item -Path $k -Force | Out-Null
New-ItemProperty -Path $k -Name $u -Value 0 -PropertyType DWord -Force | Out-Null
if ($o) {{ Remove-ItemProperty -Path $k -Name $o -ErrorAction SilentlyContinue }}
if ({(disconnect ? "$true" : "$false")}) {{
  Get-SmbSession -ErrorAction SilentlyContinue | Where-Object {{ $_.ClientUserName -like ""*\$u"" }} | Close-SmbSession -Force -ErrorAction SilentlyContinue
}}
"); // i18n: bez tłumaczenia
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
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
            using var p = Process.Start(new ProcessStartInfo(SystemTools.PowerShell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory,
            }) ?? throw new ShareException(L.T("Nie udało się uruchomić PowerShella."));
            if (!p.WaitForExit(60000)) throw new ShareException(L.T("PowerShell nie skończył w ciągu minuty."));
            if (p.ExitCode != 0)
            {
                string msg = "";
                try { msg = File.ReadAllText(errFile).Trim(); } catch { }
                throw new ShareException(msg.Length > 0 ? msg : L.T($"Program PowerShell zgłosił błąd i nie podał przyczyny (kod {p.ExitCode}). Spróbuj jeszcze raz."));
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

    // ---- NetUserGetInfo poziom 1: flaga UF_LOCKOUT - bez administratora.

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct UserInfo1
    {
        public string Name, Password;
        public uint PasswordAge, Priv;
        public string HomeDir, Comment;
        public uint Flags;
        public string ScriptPath;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr buffer);

    /// <summary>
    /// Konto zablokowane przez Windows po złych hasłach (domyślnie 10 prób → 10 minut). Zdarza się po zmianie hasła,
    /// gdy inny komputer dalej próbuje starym.
    /// </summary>
    public static bool IsLockedOut(string account)
    {
        if (NetUserGetInfo(null, account, 1, out var buf) != 0) return false;
        try { return (Marshal.PtrToStructure<UserInfo1>(buf).Flags & 0x10) != 0; }
        finally { NetApiBufferFree(buf); }
    }

    /// <summary>Zdejmuje blokadę konta (okno administratora).</summary>
    public static void Unlock(string account) => RunElevated($@"
$a = [ADSI]('WinNT://./' + {Quote(account)} + ',user')
$a.IsAccountLocked = $false
$a.SetInfo()
"); // i18n: bez tłumaczenia
}
