using System.IO;

namespace Explorer3000.Services;

/// <summary>
/// Programy Windows po pełnej ścieżce. Po samej nazwie Windows szuka także w folderze roboczym - przy „PowerShell
/// tutaj” to przeglądany folder, w którym ktoś mógł podłożyć własny powershell.exe.
/// </summary>
public static class SystemTools
{
    public static string PowerShell => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    public static string Cmd => Path.Combine(Environment.SystemDirectory, "cmd.exe");
    public static string Notepad => Path.Combine(Environment.SystemDirectory, "notepad.exe");
}
