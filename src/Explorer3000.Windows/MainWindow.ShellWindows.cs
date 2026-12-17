using System.IO;
using System.Windows.Interop;
using System.Windows.Threading;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>
/// „Pokaż w folderze” z innych programów (przeglądarki, „Otwórz lokalizację pliku”): okno jest zarejestrowane
/// w systemowej liście okien powłoki z folderem aktywnego panelu, więc <c>SHOpenFolderAndSelectItems</c> zaznacza
/// u nas plik wskazany przez system (szczegóły w <see cref="ShellWindowRegistration"/>).
/// <para>
/// Jeden wpis na okno, folder aktywnego panelu: tak jak jedno okno Eksploratora pokazuje jeden folder. Gdy system
/// pyta o inny folder, uruchamia Explorer3000 z „%1” (pojedyncza instancja → <see cref="OpenExternal"/>), panel
/// przechodzi do tego folderu, staje się aktywny, wpis rejestruje się od nowa i system dopiero wtedy wskazuje plik.
/// Tylko gdy Explorer3000 jest domyślnym eksploratorem - inaczej „Pokaż w folderze” zostaje przy Eksploratorze Windows.
/// </para>
/// </summary>
public partial class MainWindow
{
    ShellWindowRegistration? _shellWindow;
    DispatcherTimer? _shellWindowTimer;
    string? _shellWindowFolder;
    bool _shellWindowDefault;
    DateTime _shellWindowDefaultChecked;
    static readonly int TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    /// <summary>Diagnostyka „Pokaż w folderze”: ścieżka pliku w zmiennej EXPLORER3000_SHELL_TRACE (bez niej nic się nie zapisuje).</summary>
    static readonly string? ShellTracePath = Environment.GetEnvironmentVariable("EXPLORER3000_SHELL_TRACE");

    internal static void ShellTrace(string text)
    {
        if (ShellTracePath == null) return;
        try { File.AppendAllText(ShellTracePath, $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {text}{Environment.NewLine}"); }
        catch { }
    }

    void StartShellWindowRegistration()
    {
        if (_shellWindow != null) return;
        if (ShellTracePath != null) ShellWindowRegistration.Trace = ShellTrace;
        try
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            // Wywołania od systemu przychodzą na wątku RPC: zaznaczenie zawsze przez dispatcher okna.
            _shellWindow = new ShellWindowRegistration(hwnd, (path, add) => Dispatcher.BeginInvoke(() => SelectFromShell(path, add)))
            {
                Error = (ex, where) => ErrorLog.Write(ex, where),
            };
            HwndSource.FromHwnd(hwnd)?.AddHook(ShellWindowHook);
            _shellWindowTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _shellWindowTimer.Tick += (_, _) => UpdateShellWindowRegistration();
            _shellWindowTimer.Start();
            UpdateShellWindowRegistration();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "ShellWindowRegistration");
            StopShellWindowRegistration();
        }
    }

    void StopShellWindowRegistration()
    {
        _shellWindowTimer?.Stop();
        _shellWindowTimer = null;
        try { _shellWindow?.Dispose(); }
        catch (Exception ex) { ErrorLog.Write(ex, "ShellWindowRegistration.Dispose"); }
        _shellWindow = null;
        _shellWindowFolder = null;
    }

    /// <summary>Folder do rejestracji: aktywny panel z lokalnym folderem (bez Ten komputer, serwerów i ścieżek sieciowych).</summary>
    string? ShellWindowFolder()
    {
        if (DateTime.UtcNow - _shellWindowDefaultChecked > TimeSpan.FromSeconds(3))
        {
            _shellWindowDefault = DefaultExplorer.IsEnabled;
            _shellWindowDefaultChecked = DateTime.UtcNow;
        }
        if (!_shellWindowDefault) return null;

        var view = CurrentView;
        var pane = view?.Active ?? view?.Panes.FirstOrDefault();
        var path = pane?.State.CurrentPath;
        if (pane == null || pane.IsThisPc || pane.IsVirtual || string.IsNullOrEmpty(path)) return null;
        // Sieć pomijamy: odczyt folderu niedostępnego serwera na wątku okna trwałby kilkanaście sekund.
        if (path.StartsWith(@"\\") || !Path.IsPathFullyQualified(path)) return null;
        try
        {
            var root = Path.GetPathRoot(path);
            if (root == null || new DriveInfo(root).DriveType is DriveType.Network or DriveType.NoRootDirectory) return null;
        }
        catch
        {
            return null;
        }
        return path;
    }

    void UpdateShellWindowRegistration(bool force = false)
    {
        if (_shellWindow == null) return;
        var folder = ShellWindowFolder();
        if (!force && string.Equals(folder, _shellWindowFolder, StringComparison.OrdinalIgnoreCase)) return;
        _shellWindowFolder = folder; // także po nieudanej próbie: bez ponawiania co 250 ms
        ShellTrace($"update {folder ?? "(brak)"} force={force}");
        try { ShellTrace("update -> " + _shellWindow.Update(folder, force)); }
        catch (Exception ex) { ErrorLog.Write(ex, "ShellWindowRegistration.Update"); }
    }

    /// <summary>Eksplorator uruchomiony ponownie (nowy pasek zadań) ma pustą listę okien: zarejestruj się od nowa.</summary>
    IntPtr ShellWindowHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == TaskbarCreatedMessage && TaskbarCreatedMessage != 0)
            Dispatcher.BeginInvoke(() => UpdateShellWindowRegistration(force: true), DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    /// <summary>
    /// System wskazał element do zaznaczenia. Zaznaczamy tylko pierwszy (przeglądarki wskazują jeden plik);
    /// kolejne elementy tego samego wywołania (<paramref name="add"/>) pomijamy.
    /// </summary>
    void SelectFromShell(string path, bool add)
    {
        ShellTrace($"select {path} add={add}");
        if (add) return;
        try
        {
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path);
            if (dir == null || string.IsNullOrEmpty(name)) return;
            BringToFront();
            var view = CurrentView;
            if (view == null) return;
            var pane = view.Active is { } a && PathUtil.SamePath(a.State.CurrentPath, dir) ? a
                : view.Panes.FirstOrDefault(p => PathUtil.SamePath(p.State.CurrentPath, dir)) ?? view.Active ?? view.Panes.FirstOrDefault();
            if (pane == null) return;
            if (pane != view.Active) SetActivePane(view, pane);
            pane.NavigateTo(dir, addHistory: !PathUtil.SamePath(pane.State.CurrentPath, dir), selectName: name);
            pane.FocusList();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "SelectFromShell");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);
}
