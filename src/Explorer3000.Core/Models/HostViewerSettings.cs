using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>
/// Programy do metod hostów (RDP, VNC) i własne rodzaje połączeń. Ustawienia tego komputera - nie są częścią bazy hostów,
/// więc baza zaimportowana od kogoś innego ich nie zmieni (sposób w bazie trzyma tylko odwołanie do rodzaju).
/// </summary>
public sealed class HostViewerSettings
{
    public const string Auto = "auto";
    public const string Custom = "custom";
    public const string Launcher = "launcher";
    public const string Remmina = "remmina";
    public const string FreeRdp = "xfreerdp";

    /// <summary>Domyślne argumenty przeglądarki VNC (TightVNC, RealVNC, UltraVNC, TigerVNC rozumieją „host::port”).</summary>
    public const string DefaultVncArguments = "{host}::{port}";

    /// <summary>
    /// VNC: „auto” (Windows: TightVNC; Linux: Remmina, vncviewer, gvncviewer), „launcher” (własny rodzaj <see cref="VncLauncherId"/>)
    /// albo „custom” - dawne „inny program” (<see cref="VncProgram"/>), przenoszone przy starcie do własnego rodzaju.
    /// </summary>
    public string VncMode { get; set; } = Auto;

    /// <summary>Windows: tvnviewer.exe wskazany ręcznie (gdy nie ma go w Program Files).</summary>
    public string? TightVncPath { get; set; }

    /// <summary>
    /// Dawne „inny program VNC” i jego argumenty ze zmiennymi {host} {name} {port} {user}. Po przeniesieniu do własnego rodzaju
    /// zostają bez zmian (starsza wersja programu dalej je rozumie), ale nowa ich nie używa.
    /// </summary>
    public string? VncProgram { get; set; }
    public string VncArguments { get; set; } = DefaultVncArguments;

    /// <summary>Domyślny program VNC, gdy <see cref="VncMode"/> = „launcher”: Id własnego rodzaju.</summary>
    public string? VncLauncherId { get; set; }

    /// <summary>Linux, RDP: „auto” (Remmina, potem xfreerdp3 / xfreerdp), „remmina” albo „xfreerdp”.</summary>
    public string RdpLinux { get; set; } = Auto;

    /// <summary>Własne rodzaje połączeń (TightVNC, RealVNC, PuTTY, WinSCP…) w kolejności z okna „Programy połączeń”.</summary>
    [JsonConverter(typeof(KeepNewerItems))]
    public List<HostLauncher> Launchers { get; set; } = new();

    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public HostLauncher? FindLauncher(string? id) =>
        string.IsNullOrEmpty(id) ? null : Launchers.FirstOrDefault(l => l.Id == id);

    public HostViewerSettings Clone()
    {
        var s = (HostViewerSettings)MemberwiseClone();
        s.Launchers = KeepingList<HostLauncher>.Copy(Launchers, Launchers.Select(l => l.Clone()));
        return s;
    }

    public void Normalize()
    {
        if (VncMode is not (Auto or Custom or Launcher)) VncMode = Auto;
        if (RdpLinux is not (Auto or Remmina or FreeRdp)) RdpLinux = Auto;
        if (string.IsNullOrWhiteSpace(VncArguments)) VncArguments = DefaultVncArguments;
        TightVncPath = string.IsNullOrWhiteSpace(TightVncPath) ? null : TightVncPath.Trim();
        VncProgram = string.IsNullOrWhiteSpace(VncProgram) ? null : VncProgram.Trim();

        Launchers ??= new();
        Launchers.RemoveAll(l => l == null);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var l in Launchers)
        {
            l.Normalize();
            if (!ids.Add(l.Id))
            {
                l.Id = Guid.NewGuid().ToString("N");
                ids.Add(l.Id);
            }
        }
        if (VncMode == Launcher && FindLauncher(VncLauncherId) == null)
        {
            VncMode = Auto;
            VncLauncherId = null;
        }
        if (VncMode != Launcher) VncLauncherId = null;
        if (VncMode == Custom && VncProgram == null) VncMode = Auto;
    }
}

/// <summary>
/// Własny rodzaj połączenia (ustawienie tego komputera): nazwa, program, argumenty ze zmiennymi
/// {host} {address} {name} {port} {user} {key}, domyślny port i rodzaj bazowy (ikona i port domyślny).
/// Sposób hosta trzyma tylko odwołanie (<see cref="HostMethod.LauncherId"/>), nie kopię programu.
/// </summary>
public sealed class HostLauncher : IVersionedItem
{
    bool IVersionedItem.FromNewerVersion => !Enum.IsDefined(BaseKind);

    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>Rodzaj bazowy: VNC, RDP, SSH albo inny (<see cref="HostMethodKind.Custom"/>).</summary>
    [JsonConverter(typeof(LenientEnumConverter))]
    public HostMethodKind BaseKind { get; set; } = HostMethodKind.Custom;

    public string Program { get; set; } = "";
    public string Arguments { get; set; } = "";

    /// <summary>Domyślny port; null = z rodzaju bazowego (5900, 3389, 22).</summary>
    public int? Port { get; set; }

    /// <summary>
    /// Zgoda na ten program z tymi argumentami: HMAC kluczem tego komputera (<c>LaunchApproval</c>).
    /// Zmiana programu albo argumentów = ponowne pytanie przy pierwszym uruchomieniu.
    /// </summary>
    public string? ApprovedCommandHash { get; set; }

    /// <summary>Rodzaje bazowe do wyboru w oknie rodzaju.</summary>
    public static readonly HostMethodKind[] BaseKinds = [HostMethodKind.Vnc, HostMethodKind.Rdp, HostMethodKind.Ssh, HostMethodKind.Custom];

    public static string BaseKindName(HostMethodKind k) => k switch
    {
        HostMethodKind.Vnc => "VNC",
        HostMethodKind.Rdp => L.T("Pulpit zdalny (RDP)"),
        HostMethodKind.Ssh => "SSH",
        _ => L.T("Inne"),
    };

    /// <summary>Port, gdy sposób go nie podaje.</summary>
    [JsonIgnore]
    public int DefaultPort => Port ?? HostMethod.DefaultPort(BaseKind);

    public HostLauncher Clone() => (HostLauncher)MemberwiseClone();

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Name = (Name ?? "").Trim();
        Program = (Program ?? "").Trim();
        Arguments = (Arguments ?? "").Trim();
        if (!BaseKinds.Contains(BaseKind)) BaseKind = HostMethodKind.Custom;
        if (Port is < 1 or > 65535) Port = null;
        if (Name.Length == 0) Name = Program.Length > 0 ? ProgramName(Program) : L.T("Własny rodzaj");
    }

    /// <summary>Nazwa pliku programu bez folderu i rozszerzenia (ukośniki obu rodzajów, niezależnie od systemu).</summary>
    public static string ProgramName(string program)
    {
        var file = program.Trim().Split('/', '\\').Last();
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }
}
