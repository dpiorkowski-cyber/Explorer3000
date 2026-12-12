using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using PasswordBox = System.Windows.Controls.PasswordBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>RDP: zapamiętać hasło (połączy bez pytania) albo zostawić pytanie Pulpitowi zdalnemu.</summary>
public sealed class RdpPasswordDialog : DialogBase
{
    readonly PasswordBox _box = new() { IsEnabled = false, Margin = new Thickness(0, 8, 0, 0) };
    readonly CheckBox _remember = new() { Content = "Zapamiętaj hasło w Menedżerze poświadczeń Windows", Margin = new Thickness(0, 12, 0, 0) };

    public bool Remember => _remember.IsChecked == true;
    public string Password => _box.Password;

    public RdpPasswordDialog(HostTarget t) : base("Pulpit zdalny", 480)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label($"Połączenie z {t.HostPort} jako {t.User}."));
        body.Children.Add(_remember);
        body.Children.Add(_box);
        var hint = Label("Bez zapamiętania Pulpit zdalny sam zapyta o hasło. Zapamiętane hasło możesz usunąć w Menedżerze poświadczeń " +
                         "(wpis „Explorer3000/rdp/…”).", secondary: true, size: 12);
        hint.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(hint);
        _remember.Checked += (_, _) =>
        {
            _box.IsEnabled = true;
            _box.Focus();
        };
        _remember.Unchecked += (_, _) =>
        {
            _box.IsEnabled = false;
            _box.Clear();
        };
        body.Children.Add(RemoteUi.Footer("Połącz", () =>
        {
            if (Remember && _box.Password.Length == 0)
            {
                MessageBox.Show(this, "Wpisz hasło albo odznacz „Zapamiętaj”.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            DialogResult = true;
        }));
        SetBody(body);
    }
}

/// <summary>
/// Potwierdzenie programu z bazy hostów: dokładny program i argumenty. Pierwsze uruchomienie i każda zmiana
/// programu albo argumentów pytają ponownie (baza od kogoś innego może zawierać szkodliwe polecenie).
/// </summary>
public sealed class CommandApprovalDialog : DialogBase
{
    /// <param name="launcherName">Własny rodzaj połączenia (ustawienia tego komputera); null = program zapisany w bazie hostów.</param>
    public CommandApprovalDialog(HostEntry host, HostMethod method, LaunchCommand cmd, string template, string? launcherName = null) : base("Uruchomić program?", 640)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(launcherName != null
            ? $"„{host.DisplayName}” → „{method.DisplayName}” uruchomi program rodzaju połączenia „{launcherName}” (Programy połączeń na tym komputerze). " +
              "Sprawdź go przed pierwszym uruchomieniem."
            : $"„{host.DisplayName}” → „{method.DisplayName}” uruchomi program z bazy hostów. Sprawdź go przed pierwszym uruchomieniem."));

        var grid = RemoteUi.Form(out var row);
        row("Program", new TextBox { Text = cmd.Program, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap }, null);
        var args = cmd.Arguments.Count == 0 ? "(brak)" : string.Join("\n", cmd.Arguments.Select((a, i) => $"{i + 1}: {a}"));
        row("Argumenty", new TextBox { Text = args, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, null);
        row("Szablon", new TextBox { Text = template, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap }, null);
        grid.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(grid);

        var warn = Label(launcherName != null
            ? "Uruchom tylko, jeśli znasz ten program i jego argumenty. Adres, port i użytkownik pochodzą z hosta. " +
              "Każdy argument trafia do programu osobno (bez powłoki). Po zmianie programu albo argumentów rodzaju program zapyta ponownie."
            : "Uruchom tylko, jeśli znasz ten program i jego argumenty. Baza hostów zaimportowana od kogoś innego może zawierać szkodliwe polecenie. " +
              "Każdy argument trafia do programu osobno (bez powłoki). Po zmianie programu albo argumentów program zapyta ponownie.", size: 12);
        warn.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x2E));
        warn.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(warn);

        // Enter nie uruchamia: domyślny jest „Anuluj”.
        var run = new Button { Content = "Uruchom", MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        run.Click += (_, _) => DialogResult = true;
        var cancel = new Wpf.Ui.Controls.Button { Content = "Anuluj", IsCancel = true, IsDefault = true, MinWidth = 90, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        footer.Children.Add(run);
        footer.Children.Add(cancel);
        body.Children.Add(footer);
        SetBody(body);
        Loaded += (_, _) => cancel.Focus();
    }
}

/// <summary>
/// Programy połączeń: Pulpit zdalny (mstsc), domyślny program VNC (TightVNC albo własny rodzaj) i lista własnych rodzajów
/// połączeń (TightVNC, RealVNC, PuTTY, WinSCP…) - ustawienia tego komputera, nie bazy hostów.
/// </summary>
public sealed class HostViewersDialog : DialogBase
{
    readonly HostViewerSettings _s;
    readonly ComboBox _vnc = new();
    readonly TextBlock _tightStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
    readonly ListBox _launchers = new() { Height = 170 };
    string? _vncChoice;
    bool _filling;

    public HostViewerSettings Result => _s;

    public HostViewersDialog(HostViewerSettings settings) : base("Programy połączeń", 660)
    {
        _s = settings.Clone();
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        body.Children.Add(Header("Pulpit zdalny (RDP)"));
        var mstsc = HostLaunch.MstscPath;
        body.Children.Add(Status(File.Exists(mstsc) ? $"mstsc.exe: wbudowany w Windows ({mstsc})" : "mstsc.exe: nie znaleziono w folderze systemowym", File.Exists(mstsc)));

        body.Children.Add(Header("VNC", top: 16));
        var vncGrid = RemoteUi.Form(out var vrow);
        vrow("Domyślny program", _vnc, null);
        body.Children.Add(vncGrid);
        body.Children.Add(_tightStatus);
        var tightButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var pickTight = new Button { Content = "Wskaż tvnviewer.exe…" };
        var download = new Button { Content = "Strona pobierania", Margin = new Thickness(6, 0, 0, 0) };
        tightButtons.Children.Add(pickTight);
        tightButtons.Children.Add(download);
        body.Children.Add(tightButtons);
        _vnc.ToolTip = "Program dla sposobów VNC z „Program: domyślny z ustawień”. Inny program dla jednego hosta wybierzesz w oknie sposobu.";

        body.Children.Add(Header("Własne rodzaje połączeń", top: 16));
        body.Children.Add(Label("Rodzaj to program z argumentami, np. TightVNC dla jednych hostów, RealVNC dla innych, PuTTY albo WinSCP. " +
                                "W oknie hosta: „Dodaj ▾” pokazuje rodzaje pod wbudowanymi, a sposób VNC / RDP może wybrać rodzaj jako program.",
                                secondary: true, size: 12));
        _launchers.Margin = new Thickness(0, 6, 0, 0);
        _launchers.MouseDoubleClick += (_, _) => EditLauncher();
        body.Children.Add(_launchers);
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var add = Small("Dodaj ▾", () => { });
        add.Click += (_, _) => ShowAddMenu(add);
        buttons.Children.Add(add);
        buttons.Children.Add(Small("Edytuj…", EditLauncher));
        buttons.Children.Add(Small("Usuń", RemoveLauncher));
        buttons.Children.Add(Small("W górę", () => MoveLauncher(-1)));
        buttons.Children.Add(Small("W dół", () => MoveLauncher(1)));
        body.Children.Add(buttons);

        body.Children.Add(Header("Zgody", top: 12));
        body.Children.Add(Label("Własny rodzaj i program zapisany w hoście (sposób „Własny program” albo inny program RDP/VNC) przy pierwszym uruchomieniu " +
                                "i po każdej zmianie programu albo argumentów pokazują dokładne polecenie i czekają na zgodę.", secondary: true, size: 12));
        var reset = new Button { Content = "Cofnij wszystkie zgody…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        body.Children.Add(reset);

        _vncChoice = _s.VncMode == HostViewerSettings.Launcher ? _s.VncLauncherId : null;
        _vnc.SelectionChanged += (_, _) =>
        {
            if (_filling) return;
            _vncChoice = _vnc.SelectedIndex > 0 ? (_vnc.SelectedItem as ComboBoxItem)?.Tag as string : null;
            UpdateTightStatus();
        };
        RefreshLaunchers(0);
        pickTight.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Wskaż TightVNC Viewer", Filter = "tvnviewer.exe|tvnviewer.exe|Programy|*.exe" };
            if (dlg.ShowDialog(this) != true) return;
            _s.TightVncPath = dlg.FileName;
            _vnc.SelectedIndex = 0;
            UpdateTightStatus();
        };
        download.Click += (_, _) =>
        {
            try { using (Process.Start(new ProcessStartInfo(HostLaunch.TightVncDownload) { UseShellExecute = true })) { } }
            catch { }
        };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Każdy własny rodzaj i własny program w hostach zapyta znowu o zgodę przed uruchomieniem. Kontynuować?", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            HostLaunch.ResetApprovals();
        };

        body.Children.Add(RemoteUi.Footer("Zapisz", Save));
        SetBody(body);
    }

    static Button Small(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>Lista rodzajów i lista „Domyślny program” VNC (TightVNC + rodzaje, VNC najpierw).</summary>
    void RefreshLaunchers(int select)
    {
        _launchers.Items.Clear();
        foreach (var l in _s.Launchers)
        {
            var name = new TextBlock { Text = l.Name, FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            bool found = HostLaunch.ResolveProgram(l.Program) != null;
            var info = new TextBlock
            {
                Text = $"{HostLauncher.BaseKindName(l.BaseKind)} · :{l.DefaultPort} · {l.Program} {l.Arguments}".Replace(" · :0", ""),
                FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            info.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var line = new StackPanel { Orientation = Orientation.Horizontal, Tag = l, Margin = new Thickness(2), ToolTip = $"{l.Program}\n{l.Arguments}" };
            line.Children.Add(name);
            line.Children.Add(info);
            if (!found) line.Children.Add(new TextBlock { Text = "nie znaleziono programu", FontSize = 12, Foreground = StatusMissing, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            _launchers.Items.Add(line);
        }
        if (_s.Launchers.Count > 0) _launchers.SelectedIndex = Math.Clamp(select, 0, _s.Launchers.Count - 1);

        // Domyślny program VNC: wybór trzymany po Id (lista budowana od nowa).
        var current = _vncChoice;
        _filling = true;
        _vnc.Items.Clear();
        _vnc.Items.Add(new ComboBoxItem { Content = "TightVNC Viewer (wykrywany automatycznie)" });
        foreach (var l in HostLaunchers.ForKind(_s, HostMethodKind.Vnc))
            _vnc.Items.Add(new ComboBoxItem { Content = $"{l.Name}  ({HostLauncher.BaseKindName(l.BaseKind)})", Tag = l.Id });
        int index = 0;
        for (int i = 1; i < _vnc.Items.Count; i++)
            if ((string?)((ComboBoxItem)_vnc.Items[i]).Tag == current) index = i;
        _vnc.SelectedIndex = index;
        _filling = false;
        _vncChoice = index > 0 ? current : null;
        UpdateTightStatus();
    }

    HostLauncher? SelectedLauncher => (_launchers.SelectedItem as FrameworkElement)?.Tag as HostLauncher;

    void ShowAddMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var templates = HostLaunch.DetectTemplates();
        foreach (var t in templates)
        {
            var mi = new MenuItem { Header = $"{t.Name} (znaleziono)", ToolTip = t.Program };
            mi.Click += (_, _) => AddLauncher(t.Create());
            cm.Items.Add(mi);
        }
        if (templates.Count > 0) cm.Items.Add(new Separator());
        var empty = new MenuItem { Header = "Inny program…" };
        empty.Click += (_, _) => AddLauncher(new HostLauncher { BaseKind = HostMethodKind.Vnc, Arguments = HostViewerSettings.DefaultVncArguments });
        cm.Items.Add(empty);
        cm.IsOpen = true;
    }

    void AddLauncher(HostLauncher l)
    {
        // Ta sama nazwa co istniejący rodzaj: numer na końcu (nazwy muszą się różnić).
        var baseName = l.Name;
        for (int i = 2; baseName.Length > 0 && _s.Launchers.Any(x => string.Equals(x.Name, l.Name, StringComparison.CurrentCultureIgnoreCase)); i++) l.Name = $"{baseName} ({i})";
        var dlg = new HostLauncherDialog(l, _s.Launchers, isNew: true) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _s.Launchers.Add(dlg.Result);
        RefreshLaunchers(_s.Launchers.Count - 1);
    }

    void EditLauncher()
    {
        if (SelectedLauncher is not { } l) return;
        int i = _s.Launchers.IndexOf(l);
        var dlg = new HostLauncherDialog(l, _s.Launchers, isNew: false) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _s.Launchers[i] = dlg.Result;
        RefreshLaunchers(i);
    }

    void RemoveLauncher()
    {
        if (SelectedLauncher is not { } l) return;
        int used = 0;
        try
        {
            if (App.Hosts is { IsLocked: false } store) used = HostLaunchers.UsageCount(_s, store.Database, l);
        }
        catch { }
        var text = used > 0
            ? $"Usunąć rodzaj „{l.Name}”?\n\nUżywa go {used} {(used == 1 ? "sposób" : "sposobów")} w hostach - po usunięciu pokażą „brak programu”, dopóki nie dodasz rodzaju o tej nazwie albo nie wybierzesz innego."
            : $"Usunąć rodzaj „{l.Name}”?";
        if (MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        int i = _s.Launchers.IndexOf(l);
        _s.Launchers.RemoveAt(i);
        RefreshLaunchers(i);
    }

    void MoveLauncher(int delta)
    {
        if (SelectedLauncher is not { } l) return;
        int i = _s.Launchers.IndexOf(l), j = i + delta;
        if (j < 0 || j >= _s.Launchers.Count) return;
        (_s.Launchers[i], _s.Launchers[j]) = (_s.Launchers[j], _s.Launchers[i]);
        RefreshLaunchers(j);
    }

    void UpdateTightStatus()
    {
        if (_vncChoice != null)
        {
            var l = _s.FindLauncher(_vncChoice);
            bool ok = l != null && HostLaunch.ResolveProgram(l.Program) != null;
            _tightStatus.Text = l == null ? "" : ok ? $"{l.Name}: {l.Program} {l.Arguments}" : $"{l.Name}: nie znaleziono programu „{l.Program}”.";
            _tightStatus.Foreground = ok ? StatusOk : StatusMissing;
            return;
        }
        var path = _s.TightVncPath is { } own && File.Exists(own) ? own
            : HostTools.FirstExisting(HostTools.TightVncCandidates(Environment.GetEnvironmentVariable), File.Exists);
        _tightStatus.Text = path != null
            ? $"TightVNC: znaleziono w {path}"
            : "TightVNC: nie znaleziono. Pobierz ze strony tightvnc.com (wystarczy „TightVNC Viewer”, bez serwera), wskaż tvnviewer.exe albo wybierz własny rodzaj.";
        _tightStatus.Foreground = path != null ? StatusOk : StatusMissing;
    }

    internal static readonly Brush StatusOk = new SolidColorBrush(Color.FromRgb(0x3B, 0xAA, 0x5C));
    internal static readonly Brush StatusMissing = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x2E));

    static TextBlock Header(string text, double top = 0) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, top, 0, 6),
    };

    static TextBlock Status(string text, bool ok) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ok ? StatusOk : StatusMissing,
    };

    void Save()
    {
        if (_vncChoice is { } id && _s.FindLauncher(id) != null)
        {
            _s.VncMode = HostViewerSettings.Launcher;
            _s.VncLauncherId = id;
        }
        else
        {
            _s.VncMode = HostViewerSettings.Auto;
            _s.VncLauncherId = null;
        }
        _s.Normalize();
        DialogResult = true;
    }
}

/// <summary>Jeden własny rodzaj połączenia: nazwa, rodzaj bazowy, program, argumenty, domyślny port; gotowe szablony wykrytych programów.</summary>
public sealed class HostLauncherDialog : DialogBase
{
    readonly HostLauncher _l;
    readonly List<HostLauncher> _all;
    readonly TextBox _name = new();
    readonly ComboBox _kind = new();
    readonly TextBox _program = new();
    readonly TextBox _args = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    // Bez HorizontalAlignment.Left (szablon WPF-UI kurczy wtedy obramowanie) - do lewej trzyma poziomy StackPanel.
    readonly TextBox _port = new() { Width = 80 };
    readonly TextBlock _portHint = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(10, 0, 0, 0) };

    public HostLauncher Result => _l;

    HostMethodKind Kind => HostLauncher.BaseKinds[Math.Max(0, _kind.SelectedIndex)];

    public HostLauncherDialog(HostLauncher launcher, List<HostLauncher> all, bool isNew) : base(isNew ? "Nowy rodzaj połączenia" : "Rodzaj połączenia", 600)
    {
        _l = launcher.Clone();
        _all = all;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        var templates = HostLaunch.DetectTemplates();
        if (templates.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            wrap.Children.Add(new TextBlock { Text = "Gotowe szablony:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 12 });
            foreach (var t in templates)
            {
                var b = new Button { Content = t.Name, Margin = new Thickness(0, 0, 6, 4), ToolTip = $"{t.Program}\n{t.Arguments}" };
                b.Click += (_, _) => Apply(t);
                wrap.Children.Add(b);
            }
            body.Children.Add(wrap);
        }

        foreach (var k in HostLauncher.BaseKinds) _kind.Items.Add(HostLauncher.BaseKindName(k));
        _kind.SelectedIndex = Math.Max(0, Array.IndexOf(HostLauncher.BaseKinds, _l.BaseKind));
        _name.Text = _l.Name;
        _program.Text = _l.Program;
        _args.Text = _l.Arguments;
        _port.Text = _l.Port?.ToString() ?? (HostMethod.DefaultPort(_l.BaseKind) is int dp and > 0 ? dp.ToString() : "");
        _name.ToolTip = "Nazwa w menu „Dodaj ▾” w oknie hosta i w menu hosta. Po tej nazwie baza z innego komputera znajduje rodzaj.";

        var grid = RemoteUi.Form(out var row);
        row("Nazwa", _name, null);
        row("Rodzaj bazowy", _kind, null);
        var browse = new Button { Content = "Przeglądaj…" };
        row("Program", _program, browse);
        row("Argumenty", _args, null);
        var portLine = new StackPanel { Orientation = Orientation.Horizontal };
        portLine.Children.Add(_port);
        _portHint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        portLine.Children.Add(_portHint);
        row("Domyślny port", portLine, null);
        body.Children.Add(grid);
        body.Children.Add(Label("Zmienne: {host} i {address} (adres), {name} (nazwa hosta), {port}, {user}, {key} (plik klucza). Argumenty dzielą spacje, \"…\" grupuje; " +
                                "wartości zawsze zostają w jednym argumencie (bez powłoki). Hasła nigdy nie trafiają do argumentów. " +
                                "Rodzaj bazowy ustala domyślny port i domyślne argumenty (VNC: {host}::{port}, RDP: /v:{host}:{port}).",
                                secondary: true, size: 12));

        var shown = _l.BaseKind;
        _kind.SelectionChanged += (_, _) =>
        {
            // Port idzie za rodzajem bazowym, dopóki użytkownik nie wpisał własnego.
            var t = _port.Text.Trim();
            int oldDefault = HostMethod.DefaultPort(shown);
            if (t.Length == 0 || t == oldDefault.ToString())
                _port.Text = HostMethod.DefaultPort(Kind) is int p and > 0 ? p.ToString() : "";
            shown = Kind;
            UpdateHint();
        };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Wybierz program", Filter = "Programy|*.exe;*.cmd;*.bat|Wszystkie pliki|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            _program.Text = dlg.FileName;
            if (_name.Text.Trim().Length == 0) _name.Text = HostLauncher.ProgramName(dlg.FileName);
        };
        UpdateHint();
        body.Children.Add(RemoteUi.Footer(isNew ? "Dodaj" : "Zapisz", Save));
        SetBody(body);
        Loaded += (_, _) => (_name.Text.Length == 0 ? _name : _program).Focus();
    }

    void UpdateHint() => _portHint.Text = HostMethod.DefaultPort(Kind) is int p and > 0 ? $"domyślnie {p}" : "puste = bez portu";

    void Apply(LauncherTemplate t)
    {
        var current = _name.Text.Trim();
        if (current.Length == 0 || _all.All(x => x.Id == _l.Id || !string.Equals(x.Name, t.Name, StringComparison.CurrentCultureIgnoreCase)))
            _name.Text = t.Name;
        _kind.SelectedIndex = Math.Max(0, Array.IndexOf(HostLauncher.BaseKinds, t.BaseKind));
        _program.Text = t.Program;
        _args.Text = t.Arguments;
        _port.Text = HostMethod.DefaultPort(t.BaseKind) is int p and > 0 ? p.ToString() : "";
    }

    void Save()
    {
        int? port = null;
        var pt = _port.Text.Trim();
        if (pt.Length > 0)
        {
            if (!int.TryParse(pt, out int p) || p is < 1 or > 65535)
            {
                MessageBox.Show(this, "Port musi być liczbą od 1 do 65535 (albo pusty).", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            port = p;
        }
        var candidate = _l.Clone();
        candidate.Name = _name.Text.Trim();
        candidate.BaseKind = Kind;
        candidate.Program = _program.Text.Trim();
        candidate.Arguments = _args.Text.Trim();
        candidate.Port = port == HostMethod.DefaultPort(Kind) ? null : port;
        var problem = HostLaunchers.Problem(candidate, _all);
        if (problem == null && HostLaunch.ResolveProgram(candidate.Program) == null) problem = $"Nie znaleziono programu „{candidate.Program}”.";
        if (problem != null)
        {
            MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        candidate.Normalize();
        _l.Name = candidate.Name;
        _l.BaseKind = candidate.BaseKind;
        _l.Program = candidate.Program;
        _l.Arguments = candidate.Arguments;
        _l.Port = candidate.Port;
        DialogResult = true;
    }
}

