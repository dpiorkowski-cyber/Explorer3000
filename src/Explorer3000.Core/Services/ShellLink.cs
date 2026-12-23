using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Skróty Windows (pliki <c>.lnk</c>), te same, które tworzy Eksplorator. Dowiązania symboliczne Windows daje
/// zwykłemu użytkownikowi tylko w trybie dewelopera, a skrót zadziała u każdego i na każdym dysku.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShellLink
{
    public const string Extension = ".lnk";

    /// <summary>Zapisuje skrót do <paramref name="target"/> pod nową nazwą; istniejącego pliku nie zastępuje.</summary>
    public static void Create(string target, string path)
    {
        // Zapis skrótu przez powłokę zastępuje plik bez pytania, więc nazwę zajmujemy najpierw sami.
        new FileStream(path, FileMode.CreateNew).Dispose();
        try
        {
            OnShellThread(() =>
            {
                var link = (IShellLinkW)new CShellLink();
                try
                {
                    link.SetPath(target);
                    // Program uruchomiony ze skrótu ma działać w swoim folderze, jak po dwukliku na nim samym.
                    if (!Directory.Exists(target) && Path.GetDirectoryName(target) is { } dir) link.SetWorkingDirectory(dir);
                    ((IPersistFile)link).Save(path, true);
                    return true;
                }
                finally { Marshal.ReleaseComObject(link); }
            });
        }
        catch
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Ścieżka zapisana w skrócie; null, gdy to nie skrót do pliku ani folderu (np. do elementu Panelu sterowania).</summary>
    public static string? Target(string path)
    {
        try
        {
            return OnShellThread(() =>
            {
                var link = (IShellLinkW)new CShellLink();
                try
                {
                    ((IPersistFile)link).Load(path, 0);
                    var text = new StringBuilder(32768);
                    link.GetPath(text, text.Capacity, IntPtr.Zero, 0);
                    return text.Length > 0 ? text.ToString() : null;
                }
                finally { Marshal.ReleaseComObject(link); }
            });
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Folder, do którego prowadzi skrót - otwiera się w panelu; null: skrót do pliku albo folderu już nie ma.</summary>
    public static string? TargetFolder(string path) =>
        path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) && Target(path) is { } target && Directory.Exists(target) ? target : null;

    /// <summary>Obiekty powłoki działają w wątku STA, a wątki puli takie nie są.</summary>
    static T OnShellThread<T>(Func<T> work)
    {
        T result = default!;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class CShellLink;

    /// <summary>Kolejność metod jest częścią interfejsu - także tych, których program nie woła.</summary>
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
