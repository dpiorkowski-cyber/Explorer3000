using System.Text.Encodings.Web;
using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Programy połączeń zmieniają stan wspólny (<see cref="HostLaunchers.Source"/>) - bez równoległości.</summary>
[CollectionDefinition("HostLaunchers", DisableParallelization = true)]
public sealed class HostLaunchersCollection;

/// <summary>Odzyskane testy programów połączeń (launchertests): rodzaje programów, zgoda, migracja, wykrywanie.</summary>
[Collection("HostLaunchers")]
public sealed class RecoveredHostLaunchersTests : IDisposable
{
    static readonly byte[] key = Key(1), otherKey = Key(2);
    static byte[] Key(int seed) { var k = new byte[32]; new Random(seed).NextBytes(k); return k; }
    static readonly HostEntry host = new() { Name = "NAS w piwnicy", Address = "nas.lan", User = "jan" };

    public void Dispose() => HostLaunchers.Source = null;

    static HostViewerSettings NewSettings(out HostLauncher tight, out HostLauncher real, out HostLauncher putty)
    {
        var s = new HostViewerSettings();
        tight = new HostLauncher { Name = "TightVNC", BaseKind = HostMethodKind.Vnc, Program = @"C:\Program Files\TightVNC\tvnviewer.exe", Arguments = "{host}::{port}" };
        real = new HostLauncher { Name = "RealVNC", BaseKind = HostMethodKind.Vnc, Program = @"C:\Program Files\RealVNC\VNC Viewer\vncviewer.exe", Arguments = "{host}::{port} -Scaling=AspectFit" };
        putty = new HostLauncher { Name = "PuTTY", BaseKind = HostMethodKind.Ssh, Program = "putty.exe", Arguments = "-ssh {user}@{host} -P {port}" };
        s.Launchers.AddRange(new[] { tight, real, putty });
        s.Normalize();
        return s;
    }

    /// <summary>rozwiązywanie: własny rodzaj jako sposób</summary>
    [Fact]
    public void Custom_launcher_as_method_resolves_program_port_and_command()
    {
        var s = NewSettings(out var tight, out var real, out var putty);
        var m = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(m, putty);
        Assert.True(m.LauncherId == putty.Id && m.LauncherName == "PuTTY", "Assign zapisuje Id i nazwę");
        var r = HostLaunchers.Resolve(s, host, m);
        Assert.True(r.Source == LaunchSource.Launcher && r.Launcher == putty, "Custom + LauncherId → Launcher");
        Assert.True(r.Program == "putty.exe" && r.Template == "-ssh {user}@{host} -P {port}", "program i szablon z rodzaju");
        Assert.True(r.Port == 22, "port domyślny rodzaju SSH = 22");
        Assert.True(r.NeedsApproval, "rodzaj wymaga zgody");
        var t = HostLaunchers.Target(host, m, r);
        var cmd = HostLaunchers.Command(r, t, @"C:\Tools\putty.exe");
        Assert.True(cmd.Program == @"C:\Tools\putty.exe" && cmd.Arguments.SequenceEqual(new[] { "-ssh", "jan@nas.lan", "-P", "22" }), "polecenie PuTTY: " + string.Join("|", cmd.Arguments));
        m.Port = 2222;
        r = HostLaunchers.Resolve(s, host, m);
        Assert.True(r.Port == 2222, "port sposobu wygrywa z domyślnym rodzaju");
        m.Port = null;
        var vncAsCustom = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(vncAsCustom, tight);
        r = HostLaunchers.Resolve(s, host, vncAsCustom);
        Assert.True(r.Port == 5900, "rodzaj VNC jako sposób: port 5900");
        tight.Port = 5901;
        r = HostLaunchers.Resolve(s, host, vncAsCustom);
        Assert.True(r.Port == 5901, "własny port rodzaju");
        tight.Port = null;
        cmd = HostLaunchers.Command(r = HostLaunchers.Resolve(s, host, vncAsCustom), HostLaunchers.Target(host, vncAsCustom, r), tight.Program);
        Assert.True(cmd.Arguments.SequenceEqual(new[] { "nas.lan::5900" }), "TightVNC host::port");
        // Assign czyści program wpisany w sposobie
        var old = new HostMethod { Kind = HostMethodKind.Custom, Program = "calc.exe", Arguments = "x" };
        HostLaunchers.Assign(old, putty);
        Assert.True(old.Program == null && old.Arguments == null, "Assign na Custom czyści program i argumenty");
    }

    /// <summary>VNC / RDP z programem z rodzaju</summary>
    [Fact]
    public void Vnc_and_rdp_methods_with_launcher()
    {
        var s = NewSettings(out var tight, out var real, out _);
        HostLaunchers.Source = () => s;
        var a = new HostMethod { Kind = HostMethodKind.Vnc };
        HostLaunchers.Assign(a, tight);
        var b = new HostMethod { Kind = HostMethodKind.Vnc };
        HostLaunchers.Assign(b, real);
        var ra = HostLaunchers.Resolve(s, host, a);
        var rb = HostLaunchers.Resolve(s, host, b);
        Assert.True(ra.Launcher == tight && rb.Launcher == real, "jeden host TightVNC, drugi RealVNC");
        Assert.True(ra.Port == 5900 && rb.Port == 5900, "VNC z rodzajem: port VNC");
        var cmd = HostLaunchers.Command(rb, HostLaunchers.Target(host, b, rb), real.Program);
        Assert.True(cmd.Arguments.SequenceEqual(new[] { "nas.lan::5900", "-Scaling=AspectFit" }), "RealVNC argumenty");
        Assert.True(a.DisplayName == "VNC (TightVNC)" && b.DisplayName == "VNC (RealVNC)", "DisplayName VNC (rodzaj): " + a.DisplayName);
        var c = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(c, tight);
        Assert.True(c.DisplayName == "TightVNC", "DisplayName własnego rodzaju");
        c.Name = "Moje VNC";
        Assert.True(c.DisplayName == "Moje VNC", "własna nazwa wygrywa");
        tight.Name = "TightVNC 2.8";
        Assert.True(a.DisplayName == "VNC (TightVNC 2.8)", "zmiana nazwy rodzaju widoczna od razu (po Id)");
        var rdp = new HostMethod { Kind = HostMethodKind.Rdp };
        var rdpLauncher = new HostLauncher { Name = "FreeRDP", BaseKind = HostMethodKind.Rdp, Program = "wfreerdp.exe", Arguments = "" };
        s.Launchers.Add(rdpLauncher);
        HostLaunchers.Assign(rdp, rdpLauncher);
        var rr = HostLaunchers.Resolve(s, host, rdp);
        Assert.True(rr.Template == "/v:{host}:{port}" && rr.Port == 3389, "RDP z rodzajem bez argumentów: domyślny szablon RDP");
        HostLaunchers.Source = null;
        Assert.True(a.DisplayName == "VNC (TightVNC)", "bez ustawień: zapamiętana nazwa");
    }

    /// <summary>domyślny program VNC z ustawień</summary>
    [Fact]
    public void Default_vnc_program_from_settings()
    {
        var s = NewSettings(out var tight, out _, out _);
        var m = new HostMethod { Kind = HostMethodKind.Vnc };
        Assert.True(HostLaunchers.Resolve(s, host, m).Source == LaunchSource.Builtin, "VNC auto → wbudowane");
        s.VncMode = HostViewerSettings.Launcher;
        s.VncLauncherId = tight.Id;
        var r = HostLaunchers.Resolve(s, host, m);
        Assert.True(r.Source == LaunchSource.Launcher && r.Launcher == tight && r.Port == 5900, "VNC domyślny = rodzaj");
        s.Launchers.Remove(tight);
        s.Normalize();
        Assert.True(s.VncMode == HostViewerSettings.Auto && s.VncLauncherId == null, "usunięty rodzaj domyślny → auto");
        Assert.True(HostLaunchers.Resolve(s, host, m).Source == LaunchSource.Builtin, "po usunięciu → wbudowane");
        Assert.True(HostLaunchers.Resolve(s, host, new HostMethod { Kind = HostMethodKind.Rdp }).Source == LaunchSource.Builtin, "RDP bez programu → wbudowane");
        Assert.True(HostLaunchers.Resolve(s, host, new HostMethod { Kind = HostMethodKind.Web }).Source == LaunchSource.Builtin, "WWW → wbudowane");
        Assert.True(HostLaunchers.Resolve(null, host, new HostMethod { Kind = HostMethodKind.Vnc }).Source == LaunchSource.Builtin, "brak ustawień → wbudowane");
    }

    /// <summary>brakujący rodzaj (baza z innego komputera)</summary>
    [Fact]
    public void Missing_launcher_from_other_computer()
    {
        var s = NewSettings(out var tight, out _, out _);
        var foreign = new HostMethod { Kind = HostMethodKind.Custom, LauncherId = "obcy-id", LauncherName = "WinSCP" };
        var r = HostLaunchers.Resolve(s, host, foreign);
        Assert.True(r.Source == LaunchSource.MissingLauncher && !r.NeedsApproval && r.Program == "", "obcy rodzaj → MissingLauncher (nic do uruchomienia)");
        Assert.True(HostLaunchers.IsMissing(s, foreign), "IsMissing");
        Assert.True(HostLaunchers.MissingMessage(foreign).Contains("„WinSCP”") && HostLaunchers.MissingMessage(foreign).Contains("Programy połączeń"), "komunikat z nazwą i propozycją");
        Assert.True(HostLaunchers.Describe(s, foreign)!.Contains("brak programu"), "opis: brak programu");
        HostLaunchers.Source = () => s;
        Assert.True(HostEdit.Describe(host, foreign).Contains("brak programu"), "HostEdit.Describe: brak programu");
        Assert.True(foreign.DisplayName == "WinSCP", "DisplayName z zapamiętanej nazwy");
        HostLaunchers.Source = null;
        // dopasowanie po nazwie (ten sam rodzaj na drugim komputerze ma inne Id)
        var byName = new HostMethod { Kind = HostMethodKind.Vnc, LauncherId = "id-z-laptopa", LauncherName = "tightvnc" };
        r = HostLaunchers.Resolve(s, host, byName);
        Assert.True(r.Source == LaunchSource.Launcher && r.Launcher == tight, "inne Id, ta sama nazwa → lokalny rodzaj");
        // niejednoznaczna nazwa
        s.Launchers.Add(new HostLauncher { Name = "TightVNC", Program = "x.exe" });
        Assert.True(HostLaunchers.Resolve(s, host, byName).Source == LaunchSource.MissingLauncher, "dwie takie same nazwy → brak (bez zgadywania)");
        // sam LauncherId bez nazwy
        var noName = new HostMethod { Kind = HostMethodKind.Vnc, LauncherId = "nieznany" };
        Assert.True(noName.UsesLauncher && HostLaunchers.Resolve(s, host, noName).Source == LaunchSource.MissingLauncher, "nieznane Id bez nazwy → brak");
        // rodzaj nie dotyczy SSH / plików / WWW
        var ssh = new HostMethod { Kind = HostMethodKind.Ssh, LauncherId = tight.Id };
        Assert.True(!ssh.UsesLauncher && HostLaunchers.Resolve(s, host, ssh).Source == LaunchSource.Builtin, "SSH ignoruje LauncherId");
        var h2 = new HostEntry { Address = "a", User = "u", Methods = { ssh } };
        HostEdit.Prepare(h2, null);
        Assert.True(ssh.LauncherId == null, "Prepare czyści odwołanie w SSH");
    }

    /// <summary>zgoda</summary>
    [Fact]
    public void Approval_of_launchers()
    {
        var s = NewSettings(out var tight, out _, out var putty);
        var m = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(m, putty);
        var r = HostLaunchers.Resolve(s, host, m);
        Assert.True(!HostLaunchers.IsApproved(key, r, m), "nowy rodzaj: brak zgody");
        putty.ApprovedCommandHash = HostLaunchers.ApprovalHash(key, r, m);
        Assert.True(HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, m), m), "po zgodzie: zatwierdzony");
        Assert.True(m.ApprovedCommandHash == null, "zgoda rodzaju nie trafia do bazy hostów (sposób)");
        var other = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(other, putty);
        Assert.True(HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, new HostEntry { Address = "inny", User = "x" }, other), other), "zgoda rodzaju obejmuje inne hosty");
        putty.Arguments = "-ssh {user}@{host} -P {port} -X";
        Assert.True(!HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, m), m), "zmiana argumentów rodzaju → ponowna zgoda");
        putty.Arguments = "-ssh {user}@{host} -P {port}";
        Assert.True(HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, m), m), "powrót argumentów → zgoda znowu pasuje");
        putty.Program = @"C:\evil\putty.exe";
        Assert.True(!HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, m), m), "zmiana programu rodzaju → ponowna zgoda");
        putty.Program = "putty.exe";
        Assert.True(!HostLaunchers.IsApproved(otherKey, HostLaunchers.Resolve(s, host, m), m), "inny klucz komputera → brak zgody");
        // obca baza niesie hash w sposobie - nie ma znaczenia dla rodzaju
        var forged = new HostMethod { Kind = HostMethodKind.Custom, ApprovedCommandHash = putty.ApprovedCommandHash };
        HostLaunchers.Assign(forged, s.Launchers[0]);
        Assert.True(!HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, forged), forged), "hash w sposobie nie zatwierdza rodzaju");
        // zgoda dla VNC z rodzajem (ten sam program)
        var vnc = new HostMethod { Kind = HostMethodKind.Vnc };
        HostLaunchers.Assign(vnc, tight);
        var rv = HostLaunchers.Resolve(s, host, vnc);
        tight.ApprovedCommandHash = HostLaunchers.ApprovalHash(key, rv, vnc);
        var custom = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(custom, tight);
        Assert.True(HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, custom), custom), "jedna zgoda rodzaju dla VNC i własnego sposobu");
        // missing / builtin
        var missing = new HostMethod { Kind = HostMethodKind.Custom, LauncherName = "Nie ma" };
        var rm = HostLaunchers.Resolve(s, host, missing);
        Assert.True(!rm.NeedsApproval, "brakujący rodzaj nie prosi o zgodę (nie uruchamia nic)");
    }

    /// <summary>zgodność wstecz: program w sposobie</summary>
    [Fact]
    public void Backward_compatibility_program_in_method()
    {
        var s = NewSettings(out _, out _, out _);
        var legacy = new HostMethod { Kind = HostMethodKind.Custom, Program = "putty.exe", Arguments = "-ssh {host}" };
        legacy.ApprovedCommandHash = LaunchApproval.Hash(key, HostMethodKind.Custom, "putty.exe", "-ssh {host}"); // zgoda sprzed zmian
        var r = HostLaunchers.Resolve(s, host, legacy);
        Assert.True(r.Source == LaunchSource.MethodProgram && r.Program == "putty.exe" && r.Template == "-ssh {host}", "Custom z programem → MethodProgram");
        Assert.True(HostLaunchers.IsApproved(key, r, legacy), "stara zgoda w sposobie dalej ważna");
        legacy.Arguments = "-ssh {host} -v";
        Assert.True(!HostLaunchers.IsApproved(key, HostLaunchers.Resolve(s, host, legacy), legacy), "zmiana argumentów w sposobie → pyta");
        var hash = HostLaunchers.ApprovalHash(key, HostLaunchers.Resolve(s, host, legacy), legacy);
        Assert.True(hash == LaunchApproval.Hash(key, HostMethodKind.Custom, "putty.exe", "-ssh {host} -v"), "hash sposobu jak dawniej (LaunchApproval bez zmian)");
        var vncProg = new HostMethod { Kind = HostMethodKind.Vnc, Program = "vncviewer.exe" };
        var rv = HostLaunchers.Resolve(s, host, vncProg);
        Assert.True(rv.Source == LaunchSource.MethodProgram && rv.Template == "{host}::{port}", "VNC z programem w sposobie (dawny inny program)");
        var oldHash = LaunchApproval.Hash(key, HostMethodKind.Vnc, "vncviewer.exe", "{host}::{port}");
        vncProg.ApprovedCommandHash = oldHash;
        Assert.True(HostLaunchers.IsApproved(key, rv, vncProg), "zgoda VNC-z-programem sprzed zmian ważna");
        // dawne „inny program VNC” przed przeniesieniem
        var legacySettings = new HostViewerSettings { VncMode = HostViewerSettings.Custom, VncProgram = @"C:\Program Files\RealVNC\VNC Viewer\vncviewer.exe", VncArguments = "{host}::{port}" };
        legacySettings.Normalize();
        var rl = HostLaunchers.Resolve(legacySettings, host, new HostMethod { Kind = HostMethodKind.Vnc });
        Assert.True(rl.Source == LaunchSource.SettingsProgram && !rl.NeedsApproval, "dawne ustawienie VNC przed migracją działa bez zgody (jak dawniej)");
        Assert.True(HostEdit.Problem(new HostEntry { Address = "a", Methods = { new HostMethod { Kind = HostMethodKind.Custom } } }, null) != null, "Custom bez programu i rodzaju = błąd");
        var withLauncher = new HostMethod { Kind = HostMethodKind.Custom, LauncherId = "x", LauncherName = "X" };
        Assert.True(HostEdit.Problem(new HostEntry { Address = "a", Methods = { withLauncher } }, null) == null, "Custom z rodzajem bez programu = OK");
        Assert.True(HostCommand.NeedsApproval(legacy), "stare NeedsApproval bez zmian");
    }

    /// <summary>migracja „inny program VNC”</summary>
    [Fact]
    public void Migration_of_legacy_vnc_program()
    {
        var s = new HostViewerSettings { VncMode = HostViewerSettings.Custom, VncProgram = @"C:\Program Files\RealVNC\VNC Viewer\vncviewer.exe", VncArguments = "{host}::{port}" };
        s.Normalize();
        Assert.True(HostLaunchers.MigrateLegacyVnc(s, key), "migracja zmienia ustawienia");
        Assert.True(s.Launchers.Count == 1 && s.Launchers[0].Name == "RealVNC" && s.Launchers[0].BaseKind == HostMethodKind.Vnc, "rodzaj RealVNC: " + (s.Launchers.FirstOrDefault()?.Name));
        Assert.True(s.VncMode == HostViewerSettings.Launcher && s.VncLauncherId == s.Launchers[0].Id, "domyślny VNC = nowy rodzaj");
        Assert.True(s.VncProgram != null && s.VncArguments == "{host}::{port}", "stare pola zostają (starsza wersja)");
        var m = new HostMethod { Kind = HostMethodKind.Vnc };
        var r = HostLaunchers.Resolve(s, host, m);
        Assert.True(r.Source == LaunchSource.Launcher && HostLaunchers.IsApproved(key, r, m), "po migracji: bez pytania o zgodę (jak dawniej)");
        Assert.True(!HostLaunchers.MigrateLegacyVnc(s, key), "migracja tylko raz");
        s.Normalize();
        Assert.True(s.VncMode == HostViewerSettings.Launcher, "Normalize nie psuje trybu launcher");
        var s2 = new HostViewerSettings { VncMode = HostViewerSettings.Custom, VncProgram = "/opt/foo/myviewer", VncArguments = "" };
        s2.Normalize();
        HostLaunchers.MigrateLegacyVnc(s2, null);
        Assert.True(s2.Launchers[0].Name == "myviewer" && s2.Launchers[0].ApprovedCommandHash == null && s2.Launchers[0].Arguments == "{host}::{port}", "bez klucza: rodzaj bez zgody, nazwa z pliku");
        var s3 = new HostViewerSettings { VncMode = HostViewerSettings.Custom, VncProgram = "/usr/bin/vncviewer" };
        s3.Normalize();
        HostLaunchers.MigrateLegacyVnc(s3, key);
        Assert.True(s3.Launchers[0].Name == "vncviewer (TigerVNC)", "Linux vncviewer → nazwa z szablonu: " + s3.Launchers[0].Name);
        var s4 = new HostViewerSettings();
        Assert.True(!HostLaunchers.MigrateLegacyVnc(s4, key) && s4.Launchers.Count == 0, "auto: brak migracji");
        var s5 = new HostViewerSettings { VncMode = HostViewerSettings.Custom, VncProgram = @"C:\x\tvnviewer.exe" };
        s5.Launchers.Add(new HostLauncher { Name = "tvnviewer", Program = "y" });
        s5.Normalize();
        HostLaunchers.MigrateLegacyVnc(s5, key);
        Assert.True(s5.Launchers.Count == 2 && s5.Launchers[1].Name == "tvnviewer (2)", "zajęta nazwa → numer: " + s5.Launchers.Last().Name);
    }

    /// <summary>walidacja wartości i rodzaju</summary>
    [Fact]
    public void Validation_of_values_and_launchers()
    {
        var s = NewSettings(out _, out _, out var putty);
        var m = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(m, putty);
        var bad = new HostEntry { Address = "-oProxyCommand=calc", User = "jan" };
        Assert.Throws<HostCommandException>(() => HostLaunchers.Target(bad, m, HostLaunchers.Resolve(s, bad, m)));
        var badUser = new HostEntry { Address = "nas", User = "jan;calc" };
        Assert.Throws<HostCommandException>(() => HostLaunchers.Target(badUser, m, HostLaunchers.Resolve(s, badUser, m)));
        var spaced = new HostEntry { Address = "nas", Name = "Mój \"NAS\" && calc", User = "jan" };
        putty.Arguments = "-title {name} {host}";
        var r = HostLaunchers.Resolve(s, spaced, m);
        var cmd = HostLaunchers.Command(r, HostLaunchers.Target(spaced, m, r), "putty.exe");
        Assert.True(cmd.Arguments.Count == 3 && cmd.Arguments[1] == "Mój \"NAS\" && calc", "nazwa ze spacjami i cudzysłowem = jeden argument");
        var batch = new HostLauncher { Name = "skrypt", Program = @"C:\x\run.cmd", Arguments = "{name}" };
        s.Launchers.Add(batch);
        var mb = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(mb, batch);
        var rb = HostLaunchers.Resolve(s, spaced, mb);
        Assert.Throws<HostCommandException>(() => HostLaunchers.Command(rb, HostLaunchers.Target(spaced, mb, rb), batch.Program));
        Assert.True(HostLaunchers.Problem(new HostLauncher { Name = "", Program = "x" }, s.Launchers) != null, "pusta nazwa");
        Assert.True(HostLaunchers.Problem(new HostLauncher { Name = "putty", Program = "x" }, s.Launchers) != null, "zduplikowana nazwa (bez wielkości liter)");
        Assert.True(HostLaunchers.Problem(new HostLauncher { Name = "Nowy", Program = "-x" }, s.Launchers) != null, "program od -");
        Assert.True(HostLaunchers.Problem(new HostLauncher { Name = "Nowy", Program = "x", Arguments = "\"niezamknięty" }, s.Launchers) != null, "niezamknięty cudzysłów");
        Assert.True(HostLaunchers.Problem(new HostLauncher { Name = "Nowy", Program = "x", Port = 70000 }, s.Launchers) != null, "zły port");
        Assert.True(HostLaunchers.Problem(new HostLauncher { Name = "Nowy", Program = "x.exe", Arguments = "{host}" }, s.Launchers) == null, "poprawny rodzaj");
        Assert.True(HostLaunchers.Problem(putty, s.Launchers) == null, "edycja rodzaju z tą samą nazwą (to samo Id) OK");
    }

    /// <summary>serializacja</summary>
    [Fact]
    public void Serialization_of_launchers_and_host_references()
    {
        var cfg = new AppConfig();
        var s = NewSettings(out var tight, out _, out _);
        s.VncMode = HostViewerSettings.Launcher;
        s.VncLauncherId = tight.Id;
        tight.ApprovedCommandHash = "v1:abc";
        tight.Port = 5901;
        cfg.HostViewers = s;
        var opts = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var json = JsonSerializer.Serialize(cfg, opts);
        Assert.True(json.Contains("\"BaseKind\": \"Vnc\""), "BaseKind jako tekst w config.json");
        Assert.True(!json.Contains("\"DefaultPort\""), "DefaultPort nie trafia do pliku");
        var back = JsonSerializer.Deserialize<AppConfig>(json, opts)!;
        back.Normalize();
        var bt = back.HostViewers.Launchers[0];
        Assert.True(back.HostViewers.Launchers.Count == 3 && bt.Id == tight.Id && bt.Name == "TightVNC" && bt.Port == 5901 && bt.ApprovedCommandHash == "v1:abc", "rodzaje po odczycie");
        Assert.True(back.HostViewers.VncMode == HostViewerSettings.Launcher && back.HostViewers.VncLauncherId == tight.Id, "domyślny VNC po odczycie");
        // stary config.json bez rodzajów
        var oldJson = "{\"HostViewers\":{\"VncMode\":\"custom\",\"VncProgram\":\"C:\\\\x\\\\vnc.exe\",\"VncArguments\":\"{host}::{port}\",\"RdpLinux\":\"auto\"}}";
        var oldCfg = JsonSerializer.Deserialize<AppConfig>(oldJson, opts)!;
        oldCfg.Normalize();
        Assert.True(oldCfg.HostViewers.Launchers.Count == 0 && oldCfg.HostViewers.VncMode == HostViewerSettings.Custom, "stary config: bez rodzajów, tryb custom");
        // config z nieznanym rodzajem domyślnym i złym BaseKind
        var weird = "{\"HostViewers\":{\"VncMode\":\"launcher\",\"VncLauncherId\":\"nie-ma\",\"Launchers\":[{\"Id\":\"a\",\"Name\":\" \",\"BaseKind\":\"Files\",\"Program\":\"x.exe\",\"Port\":0},{\"Id\":\"a\",\"Name\":\"B\",\"Program\":\"y\"}]}}";
        var wc = JsonSerializer.Deserialize<AppConfig>(weird, opts)!;
        wc.Normalize();
        var wl = wc.HostViewers.Launchers;
        Assert.True(wc.HostViewers.VncMode == HostViewerSettings.Auto, "nieznany rodzaj domyślny → auto");
        Assert.True(wl[0].BaseKind == HostMethodKind.Custom && wl[0].Port == null && wl[0].Name == "x", "Normalize: rodzaj bazowy, port, nazwa z programu");
        Assert.True(wl[0].Id != wl[1].Id, "zduplikowane Id rozdzielone");

        // baza hostów: odwołanie, eksport/import JSON
        var db = new HostsDatabase();
        var vm = new HostMethod { Kind = HostMethodKind.Vnc };
        HostLaunchers.Assign(vm, tight);
        var cm = new HostMethod { Kind = HostMethodKind.Custom, IsDefault = true };
        HostLaunchers.Assign(cm, s.Launchers[2]);
        db.Hosts.Add(new HostEntry { Name = "x", Address = "x.lan", Methods = { vm, cm } });
        var exported = HostsBundle.ExportHostsJson(db);
        var text = System.Text.Encoding.UTF8.GetString(exported);
        Assert.True(text.Contains("\"LauncherId\"") && text.Contains("\"LauncherName\": \"PuTTY\""), "eksport niesie odwołanie (Id i nazwę)");
        Assert.True(!text.Contains("putty.exe") && !text.Contains("tvnviewer"), "eksport nie niesie programu rodzaju");
        Assert.True(!text.Contains("UsesLauncher"), "UsesLauncher nie w pliku");
        var imported = HostsBundle.ImportHostsJson(exported);
        var im = imported.Hosts[0].Methods;
        Assert.True(im[0].LauncherId == tight.Id && im[1].LauncherName == "PuTTY" && im[1].IsDefault, "import: odwołanie i ★ zachowane");
        // na innym komputerze (inne ustawienia): brak → komunikat; ten sam rodzaj z inną nazwą Id → po nazwie
        var elsewhere = new HostViewerSettings();
        Assert.True(HostLaunchers.Resolve(elsewhere, imported.Hosts[0], im[1]).Source == LaunchSource.MissingLauncher, "inny komputer bez rodzaju → brak programu");
        elsewhere.Launchers.Add(new HostLauncher { Name = "PuTTY", Program = @"D:\putty\putty.exe", BaseKind = HostMethodKind.Ssh });
        var re = HostLaunchers.Resolve(elsewhere, imported.Hosts[0], im[1]);
        Assert.True(re.Source == LaunchSource.Launcher && re.Program == @"D:\putty\putty.exe", "inny komputer z rodzajem o tej nazwie → jego program");
        // stara baza bez pól rodzaju
        var oldDb = "{\"Version\":1,\"Hosts\":[{\"Name\":\"a\",\"Address\":\"a\",\"Methods\":[{\"Kind\":\"Custom\",\"Program\":\"putty.exe\",\"Arguments\":\"{host}\",\"ApprovedCommandHash\":\"v1:x\"},{\"Kind\":\"Vnc\"}]}]}";
        var od = HostsBundle.ImportHostsJson(System.Text.Encoding.UTF8.GetBytes(oldDb));
        Assert.True(!od.Hosts[0].Methods[0].UsesLauncher && od.Hosts[0].Methods[0].Program == "putty.exe", "stara baza: Custom z programem bez zmian");
        Assert.True(HostLaunchers.Resolve(s, od.Hosts[0], od.Hosts[0].Methods[1]).Launcher == tight, "stara baza: VNC idzie za domyślnym z ustawień");
        // zapis bazy przez HostsStore.Json: puste pola rodzaju nie są pisane
        var plain = JsonSerializer.Serialize(new HostMethod { Kind = HostMethodKind.Rdp }, HostsStore.Json);
        Assert.True(!plain.Contains("LauncherId") && !plain.Contains("LauncherName"), "sposób bez rodzaju: bez nowych pól w pliku");
        // klon zachowuje odwołanie
        var clone = cm.Clone();
        Assert.True(clone.LauncherId == cm.LauncherId && clone.LauncherName == cm.LauncherName, "Clone");
        var dup = HostEdit.Duplicate(db.Hosts[0]);
        Assert.True(dup.Methods[1].LauncherId == cm.LauncherId, "Duplikuj zachowuje rodzaj");
        var cloneSettings = s.Clone();
        cloneSettings.Launchers[0].Name = "zmienione";
        Assert.True(s.Launchers[0].Name == "TightVNC", "HostViewerSettings.Clone kopiuje rodzaje");
    }

    /// <summary>wykrywanie szablonów</summary>
    [Fact]
    public void Detection_of_known_programs()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\TightVNC\tvnviewer.exe",
            @"C:\Program Files (x86)\RealVNC\VNC Viewer\vncviewer.exe",
            @"C:\Program Files\PuTTY\putty.exe",
            @"C:\Users\jan\AppData\Local\Programs\WinSCP\WinSCP.exe",
            "/usr/bin/remmina", "/usr/local/bin/vncviewer", "./gvncviewer",
        };
        var env = new Dictionary<string, string>
        {
            ["ProgramFiles"] = @"C:\Program Files", ["ProgramW6432"] = @"C:\Program Files", ["ProgramFiles(x86)"] = @"C:\Program Files (x86)",
            ["LOCALAPPDATA"] = @"C:\Users\jan\AppData\Local", ["PATH"] = "/usr/local/bin:/usr/bin:.:relative",
        };
        var probe = new FakeProbe(env, files);
        var win = HostLaunchers.Detect(probe, windows: true);
        Assert.True(win.Select(t => t.Name).SequenceEqual(new[] { "TightVNC", "RealVNC", "PuTTY", "WinSCP" }), "Windows: " + string.Join(",", win.Select(t => t.Name)));
        Assert.True(win.First(t => t.Name == "RealVNC").Program == @"C:\Program Files (x86)\RealVNC\VNC Viewer\vncviewer.exe", "RealVNC z (x86)");
        Assert.True(win.First(t => t.Name == "WinSCP").Program.Contains(@"AppData\Local\Programs"), "WinSCP dla użytkownika");
        Assert.True(win.First(t => t.Name == "PuTTY").BaseKind == HostMethodKind.Ssh && win.First(t => t.Name == "PuTTY").Arguments.Contains("{user}@{host}"), "PuTTY szablon");
        files.Add(@"D:\Tools\tvnviewer.exe");
        var own = HostLaunchers.Detect(probe, windows: true, tightVncPath: @"D:\Tools\tvnviewer.exe");
        Assert.True(own.First(t => t.Name == "TightVNC").Program == @"D:\Tools\tvnviewer.exe", "TightVNC wskazany ręcznie");
        var lin = HostLaunchers.Detect(probe, windows: false);
        Assert.True(lin.Select(t => t.Name).SequenceEqual(new[] { "Remmina (VNC)", "Remmina (RDP)", "vncviewer (TigerVNC)" }), "Linux: " + string.Join(",", lin.Select(t => t.Name)));
        Assert.True(lin.First(t => t.Name.StartsWith("vncviewer")).Program == "/usr/local/bin/vncviewer", "Linux PATH w kolejności");
        Assert.True(!lin.Any(t => t.Name.StartsWith("gvnc")), "bez bieżącego folderu w PATH");
        var created = win[0].Create();
        Assert.True(created.Name == "TightVNC" && created.BaseKind == HostMethodKind.Vnc && created.Arguments == "{host}::{port}" && created.Id.Length == 32, "szablon → rodzaj");
        var empty = HostLaunchers.Detect(new FakeProbe(new(), new()), windows: true);
        Assert.True(empty.Count == 0, "nic nie zainstalowane → pusto");
        Assert.True(HostLauncher.ProgramName(@"C:\x\WinSCP.exe") == "WinSCP" && HostLauncher.ProgramName("/usr/bin/remmina") == "remmina", "ProgramName");
    }

    /// <summary>ForKind / UsageCount / PortFor</summary>
    [Fact]
    public void ForKind_usage_count_and_port()
    {
        var s = NewSettings(out var tight, out var real, out var putty);
        var forVnc = HostLaunchers.ForKind(s, HostMethodKind.Vnc);
        Assert.True(forVnc[0] == tight && forVnc[1] == real && forVnc[2] == putty, "ForKind: pasujące najpierw");
        var db = new HostsDatabase();
        var a = new HostMethod { Kind = HostMethodKind.Vnc };
        HostLaunchers.Assign(a, tight);
        var b = new HostMethod { Kind = HostMethodKind.Custom, LauncherId = "x", LauncherName = "TightVNC" };
        db.Hosts.Add(new HostEntry { Address = "a", Methods = { a, b, new HostMethod { Kind = HostMethodKind.Vnc } } });
        Assert.True(HostLaunchers.UsageCount(s, db, tight) == 2 && HostLaunchers.UsageCount(s, db, real) == 0, "UsageCount (Id i nazwa)");
        HostLaunchers.Source = () => s;
        var c = new HostMethod { Kind = HostMethodKind.Custom };
        HostLaunchers.Assign(c, putty);
        Assert.True(host.PortFor(c) == 22, "PortFor: domyślny port rodzaju");
        Assert.True(HostEdit.Describe(host, c).Contains(":22") && HostEdit.Describe(host, c).Contains("putty"), "Describe: " + HostEdit.Describe(host, c));
        Assert.True(HostEdit.Describe(host, a).Contains("przez TightVNC"), "Describe VNC: " + HostEdit.Describe(host, a));
        HostLaunchers.Source = null;
        Assert.True(host.PortFor(c) == 0, "PortFor bez ustawień: 0 (jak dawniej dla Custom)");
    }
}

sealed class FakeProbe(Dictionary<string, string> env, HashSet<string> files) : IProgramProbe
{
    public string? Env(string name) => env.TryGetValue(name, out var v) ? v : null;
    public bool Exists(string path) => files.Contains(path);
}
