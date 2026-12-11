namespace Explorer3000.Models;

/// <summary>
/// Programy do metod hostów (RDP, VNC). Ustawienia tego komputera - nie są częścią bazy hostów,
/// więc baza zaimportowana od kogoś innego ich nie zmieni.
/// </summary>
public sealed class HostViewerSettings
{
    public const string Auto = "auto";
    public const string Custom = "custom";
    public const string Remmina = "remmina";
    public const string FreeRdp = "xfreerdp";

    /// <summary>Domyślne argumenty przeglądarki VNC (TightVNC, RealVNC, UltraVNC, TigerVNC rozumieją „host::port”).</summary>
    public const string DefaultVncArguments = "{host}::{port}";

    /// <summary>VNC: „auto” (Windows: TightVNC; Linux: Remmina, vncviewer, gvncviewer) albo „custom” (<see cref="VncProgram"/>).</summary>
    public string VncMode { get; set; } = Auto;

    /// <summary>Windows: tvnviewer.exe wskazany ręcznie (gdy nie ma go w Program Files).</summary>
    public string? TightVncPath { get; set; }

    /// <summary>Inna przeglądarka VNC (np. RealVNC, UltraVNC vncviewer.exe) i jej argumenty ze zmiennymi {host} {name} {port} {user}.</summary>
    public string? VncProgram { get; set; }
    public string VncArguments { get; set; } = DefaultVncArguments;

    /// <summary>Linux, RDP: „auto” (Remmina, potem xfreerdp3 / xfreerdp), „remmina” albo „xfreerdp”.</summary>
    public string RdpLinux { get; set; } = Auto;

    public void Normalize()
    {
        if (VncMode is not (Auto or Custom)) VncMode = Auto;
        if (RdpLinux is not (Auto or Remmina or FreeRdp)) RdpLinux = Auto;
        if (string.IsNullOrWhiteSpace(VncArguments)) VncArguments = DefaultVncArguments;
        TightVncPath = string.IsNullOrWhiteSpace(TightVncPath) ? null : TightVncPath.Trim();
        VncProgram = string.IsNullOrWhiteSpace(VncProgram) ? null : VncProgram.Trim();
    }
}
