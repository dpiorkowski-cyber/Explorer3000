using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Grupa folderów w panelu przy oknie dialogowym (kolumna), np. „Chmura” albo „Otwarte w Explorer3000”.</summary>
public sealed record FolderGroup(string Title, IReadOnlyList<(string Name, string Path)> Items, bool Accent = false);

/// <summary>
/// Panel szybkiego przełączania przy systemowych oknach otwierania / zapisu (np. „Prześlij plik” w przeglądarce).
/// Bez wstrzykiwania kodu do innych procesów: hak WinEvent poza procesem (WINEVENT_OUTOFCONTEXT) mówi, które okno
/// jest na pierwszym planie; gdy to okno dialogowe plików, obok pokazujemy panel z kolumnami folderów (jak pasek
/// boczny plus foldery otwarte w panelach), który nie zabiera fokusu i odświeża się na bieżąco.
/// Klik w folder wpisuje ścieżkę w pole „Nazwa pliku”, zatwierdza (okno przechodzi do folderu)
/// i przywraca wcześniej wpisaną nazwę.
/// </summary>
public sealed class FileDialogBar : IDisposable
{
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
    const int WM_SETTEXT = 0x000C, WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E, WM_COMMAND = 0x0111;
    const int IDOK = 1;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
    // Okno należy do innego programu: zawieszony nie może zatrzymać paska (i reszty Explorer3000).
    const uint SMTO_ABORTIFHUNG = 0x0002, SendLimitMs = 2000;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, string l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, StringBuilder l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int value);

    readonly Func<IReadOnlyList<FolderGroup>> _groups;
    readonly WinEventProc _proc; // referencja trzymana, żeby GC nie zebrał delegata
    readonly IntPtr _hook;
    readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(200) };
    Window? _bar;
    Grid? _columns;
    IntPtr _dialog, _edit;
    IntPtr _dismissed;
    string _signature = "";
    int _tick;
    bool _wasForeground;

    /// <param name="groups">Kolumny folderów; wołane przy pokazaniu i co sekundę, gdy panel jest widoczny.</param>
    public FileDialogBar(Func<IReadOnlyList<FolderGroup>> groups)
    {
        _groups = groups;
        _proc = OnEvent;
        // Wywołania przychodzą przez pętlę komunikatów wątku, który założył hak (tu: wątek UI).
        // Także nasz proces: okna otwierania i zapisu Explorer3000 (import klucza, wybór pliku) dostają ten sam panel.
        // Systemowe okno plików kręci własną pętlę komunikatów na wątku UI, więc panel dalej się rysuje i reaguje.
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT);
        _follow.Tick += (_, _) => Follow();
        Check(GetForegroundWindow()); // okno już otwarte w chwili włączenia
    }

    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time) => Check(hwnd);

    void Check(IntPtr fg)
    {
        if (fg == IntPtr.Zero) return;
        if (_bar != null && fg == new WindowInteropHelper(_bar).Handle) return;
        if (fg == _dialog && _bar is { IsVisible: true })
        {
            Refresh(force: true); // powrót do okna (np. z Explorer3000, gdzie zmieniono folder)
            return;
        }
        var edit = FindFileNameBox(fg);
        if (edit == IntPtr.Zero)
        {
            // Inne okno na pierwszym planie (także okno Explorer3000): panel znika.
            Hide();
            // Okno dialogowe dostaje fokus, zanim powstaną jego kontrolki (pole nazwy, widok folderu):
            // sprawdzamy jeszcze przez kilka sekund, dopóki to okno jest na pierwszym planie.
            if (ClassOf(fg) == "#32770") Retry(fg);
            return;
        }
        _dialog = fg;
        _edit = edit;
        if (_dismissed == fg) return;
        ShowBar();
    }

    DispatcherTimer? _retry;

    void Retry(IntPtr dlg)
    {
        _retry?.Stop();
        int left = 25; // 25 × 200 ms = 5 s
        _retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _retry.Tick += (_, _) =>
        {
            if (--left < 0 || GetForegroundWindow() != dlg || !IsWindow(dlg))
            {
                _retry!.Stop();
                return;
            }
            if (FindFileNameBox(dlg) != IntPtr.Zero)
            {
                _retry!.Stop();
                Check(dlg);
            }
        };
        _retry.Start();
    }

    /// <summary>
    /// Pole „Nazwa pliku” w oknie dialogowym plików (klasa #32770): nowe okna (IFileDialog) mają je w polu
    /// o identyfikatorze 1148 (otwieranie) albo 1001 (zapis), stare okna w 1152. Inne okna dialogowe: brak.
    /// </summary>
    internal static IntPtr FindFileNameBox(IntPtr dlg)
    {
        if (ClassOf(dlg) != "#32770") return IntPtr.Zero;
        bool shellView = false;
        IntPtr combo = IntPtr.Zero, edit = IntPtr.Zero;
        EnumChildWindows(dlg, (h, _) =>
        {
            var cls = ClassOf(h);
            if (cls is "DirectUIHWND" or "SHELLDLL_DefView") shellView = true;
            int id = GetDlgCtrlID(h);
            if (combo == IntPtr.Zero && id is 1148 or 1001 && cls is "ComboBoxEx32" or "ComboBox" && IsWindowVisible(h)) combo = h;
            if (edit == IntPtr.Zero && id == 1152 && cls == "Edit" && IsWindowVisible(h)) edit = h;
            return true;
        }, IntPtr.Zero);
        if (!shellView) return IntPtr.Zero;
        if (combo != IntPtr.Zero)
        {
            IntPtr inner = IntPtr.Zero;
            EnumChildWindows(combo, (h, _) =>
            {
                if (ClassOf(h) == "Edit") { inner = h; return false; }
                return true;
            }, IntPtr.Zero);
            if (inner != IntPtr.Zero) return inner;
        }
        return edit;
    }

    static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(64);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    void ShowBar()
    {
        if (_bar == null) CreateBar();
        _signature = "";
        if (!Refresh(force: true)) return;
        _bar!.Show();
        _wasForeground = true;
        Follow();
        _follow.Start();
    }

    /// <summary>Przebudowuje kolumny, gdy zmieniły się foldery (np. inny folder w panelu Explorer3000).</summary>
    bool Refresh(bool force)
    {
        if (_columns == null) return false;
        var groups = _groups().Where(g => g.Items.Count > 0).ToList();
        if (groups.Count == 0) { Hide(); return false; }
        var sig = string.Join("|", groups.Select(g => g.Title + ":" + string.Join(";", g.Items.Select(i => i.Path))));
        if (sig == _signature) return true; // bez zmian: nie przebudowujemy (nie miga)
        _signature = sig;

        _columns.Children.Clear(); // układ: kolumny mają stałą szerokość i wysokość, więc inne foldery niczego nie przesuwają
        _columns.ColumnDefinitions.Clear();
        int col = 0;
        foreach (var g in groups)
        {
            _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var column = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 10, 0, 0, 0), Width = 200 };
            var header = new TextBlock { Text = g.Title, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(6, 0, 0, 3), Opacity = g.Accent ? 1 : 0.7 };
            if (g.Accent) header.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            column.Children.Add(header);
            var items = new StackPanel();
            foreach (var (name, path) in g.Items) items.Children.Add(ItemButton(name, path));
            column.Children.Add(new ScrollViewer { Content = items, Height = 26 * 8, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Grid.SetColumn(column, col++);
            _columns.Children.Add(column);
        }
        return true;
    }

    FrameworkElement ItemButton(string name, string path)
    {
        var row = new Border
        {
            Padding = new Thickness(6, 3, 8, 3),
            CornerRadius = new CornerRadius(4),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = path,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Image { Source = ShellPathIcons.Get(path), Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) },
                    new TextBlock { Text = name, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        Click.On(row, () => Go(path));
        return row;
    }

    void CreateBar()
    {
        _columns = new Grid();
        var title = new TextBlock { Text = L.T("Explorer3000: przejdź do folderu"), FontSize = 11, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        var close = new Border { Child = new TextBlock { Text = "✕", FontSize = 11 }, Padding = new Thickness(6, 1, 6, 1), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = L.T("Schowaj dla tego okna") };
        Click.On(close, () =>
        {
            _dismissed = _dialog;
            Hide();
        });
        var top = new DockPanel { Margin = new Thickness(6, 0, 0, 6) };
        DockPanel.SetDock(close, Dock.Right);
        top.Children.Add(close);
        top.Children.Add(title);
        var root = new DockPanel { Margin = new Thickness(8, 6, 8, 8) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_columns);

        var border = new Border { Child = root, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
        border.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _bar = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Title = L.T("Explorer3000: foldery"),
            Content = border,
        };
        _bar.SetResourceReference(Window.ForegroundProperty, "TextFillColorPrimaryBrush");
        _bar.SizeChanged += (_, _) => Follow();
        // Klik w panel nie może zabrać fokusu oknu dialogowemu.
        _bar.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(_bar).Handle;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
    }

    /// <summary>
    /// Panel przy oknie dialogowym: nad nim, gdy jest miejsce, potem pod nim, z prawej, z lewej,
    /// a w ostateczności w górnym rogu okna. Schowany (przezroczysty), gdy okno nie jest na pierwszym planie.
    /// </summary>
    void Follow()
    {
        if (_bar == null || !_bar.IsVisible) return;
        if (!IsWindow(_dialog) || !IsWindowVisible(_dialog) || IsIconic(_dialog))
        {
            _dialog = IntPtr.Zero;
            Hide();
            return;
        }
        bool fg = GetForegroundWindow() == _dialog;
        if (!fg)
        {
            _bar.Opacity = 0;
            _bar.IsHitTestVisible = false;
            _wasForeground = false;
            return;
        }
        if (!_wasForeground) Refresh(force: true); // wrócono do okna: foldery mogły się zmienić
        else if (++_tick % 5 == 0) Refresh(force: false);
        _wasForeground = true;
        _bar.Opacity = 1;
        _bar.IsHitTestVisible = true;
        if (!GetWindowRect(_dialog, out var r)) return;
        var src = PresentationSource.FromVisual(_bar);
        double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
        double dl = r.Left * sx, dt = r.Top * sy, dr = r.Right * sx, db = r.Bottom * sy;
        double w = _bar.ActualWidth, h = _bar.ActualHeight;
        var screen = SystemParameters.WorkArea;
        double left, top;
        if (dt - h - 4 >= screen.Top) { left = dl + 8; top = dt - h - 4; }
        else if (db + h + 4 <= screen.Bottom) { left = dl + 8; top = db + 4; }
        else if (dr + w + 4 <= screen.Right) { left = dr + 4; top = dt; }
        else if (dl - w - 4 >= screen.Left) { left = dl - w - 4; top = dt; }
        else { left = dl + 8; top = dt + 40; }
        left = Math.Max(screen.Left, Math.Min(left, screen.Right - w));
        if (Math.Abs(_bar.Left - left) > 0.5) _bar.Left = left;
        if (Math.Abs(_bar.Top - top) > 0.5) _bar.Top = top;
    }

    /// <summary>Przejście okna dialogowego do folderu: ścieżka w polu nazwy, OK, a potem przywrócona wcześniejsza nazwa.</summary>
    async void Go(string folder)
    {
        IntPtr dlg = _dialog, edit = _edit;
        if (!IsWindow(dlg) || !IsWindow(edit)) { Hide(); return; }
        // W tle i z limitem: klik w folder z zawieszonego udziału nie zatrzymuje programu.
        bool exists;
        try { exists = await Task.Run(() => Directory.Exists(folder)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { exists = false; }
        if (!exists)
        {
            App.Ops.Warn(L.T("Folder nie istnieje albo jest niedostępny:\n") + folder);
            return;
        }
        if (!IsWindow(dlg) || !IsWindow(edit)) return;

        if (SendMessageTimeout(edit, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, SendLimitMs, out var len) == IntPtr.Zero) { NotAnswering(); return; }
        var sb = new StringBuilder((int)len + 1);
        if (len != IntPtr.Zero && SendMessageTimeout(edit, WM_GETTEXT, (IntPtr)sb.Capacity, sb, SMTO_ABORTIFHUNG, SendLimitMs, out _) == IntPtr.Zero) { NotAnswering(); return; }
        string before = sb.ToString();

        if (SendMessageTimeout(edit, WM_SETTEXT, IntPtr.Zero, folder, SMTO_ABORTIFHUNG, SendLimitMs, out _) == IntPtr.Zero) { NotAnswering(); return; }
        // Bez sprawdzania wyniku: okno przechodzące do wolnego folderu odpowiada później i to nie błąd.
        SendMessageTimeout(dlg, WM_COMMAND, (IntPtr)IDOK, IntPtr.Zero, SMTO_ABORTIFHUNG, SendLimitMs, out _);

        // Nazwa wpisana wcześniej (np. propozycja nazwy przy zapisie) wraca, gdy okno już przeszło do folderu.
        bool restore = before.Length > 0 && !before.Contains('\\') && !Directory.Exists(before);
        if (!restore) return;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (IsWindow(dlg) && IsWindow(edit)) SendMessageTimeout(edit, WM_SETTEXT, IntPtr.Zero, before, SMTO_ABORTIFHUNG, SendLimitMs, out _);
        };
        t.Start();
    }

    static void NotAnswering() => App.Ops.Warn(L.T("Okno innego programu nie odpowiada - folder nie został przełączony."));

    void Hide()
    {
        _follow.Stop();
        _bar?.Hide();
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _retry?.Stop();
        _follow.Stop();
        _bar?.Close();
        _bar = null;
    }
}
