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
    public CommandApprovalDialog(HostEntry host, HostMethod method, LaunchCommand cmd, string template) : base("Uruchomić program?", 640)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var mono = new FontFamily("Cascadia Mono, Consolas");
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label($"„{host.DisplayName}” → „{method.DisplayName}” uruchomi program z bazy hostów. Sprawdź go przed pierwszym uruchomieniem."));

        var grid = RemoteUi.Form(out var row);
        row("Program", new TextBox { Text = cmd.Program, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap }, null);
        var args = cmd.Arguments.Count == 0 ? "(brak)" : string.Join("\n", cmd.Arguments.Select((a, i) => $"{i + 1}: {a}"));
        row("Argumenty", new TextBox { Text = args, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, null);
        row("Szablon", new TextBox { Text = template, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap }, null);
        grid.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(grid);

        var warn = Label("Uruchom tylko, jeśli znasz ten program i jego argumenty. Baza hostów zaimportowana od kogoś innego może zawierać szkodliwe polecenie. " +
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

/// <summary>Programy połączeń: Pulpit zdalny (mstsc), VNC (TightVNC albo inny program z argumentami).</summary>
public sealed class HostViewersDialog : DialogBase
{
    readonly HostViewerSettings _s;
    readonly RadioButton _tight = new() { Content = "TightVNC Viewer", GroupName = "vnc" };
    readonly RadioButton _custom = new() { Content = "Inny program", GroupName = "vnc", Margin = new Thickness(0, 14, 0, 0) };
    readonly TextBlock _tightStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(22, 4, 0, 0) };
    readonly TextBox _program = new();
    readonly TextBox _args = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas") };

    public HostViewerSettings Result => _s;

    public HostViewersDialog(HostViewerSettings settings) : base("Programy połączeń", 620)
    {
        _s = new HostViewerSettings
        {
            VncMode = settings.VncMode,
            TightVncPath = settings.TightVncPath,
            VncProgram = settings.VncProgram,
            VncArguments = settings.VncArguments,
            RdpLinux = settings.RdpLinux,
        };
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        body.Children.Add(Header("Pulpit zdalny (RDP)"));
        var mstsc = HostLaunch.MstscPath;
        body.Children.Add(Status(File.Exists(mstsc) ? $"mstsc.exe: wbudowany w Windows ({mstsc})" : "mstsc.exe: nie znaleziono w folderze systemowym", File.Exists(mstsc)));

        body.Children.Add(Header("VNC", top: 18));
        body.Children.Add(_tight);
        body.Children.Add(_tightStatus);
        var tightButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22, 6, 0, 0) };
        var pickTight = new Button { Content = "Wskaż tvnviewer.exe…" };
        var download = new Button { Content = "Strona pobierania", Margin = new Thickness(6, 0, 0, 0) };
        tightButtons.Children.Add(pickTight);
        tightButtons.Children.Add(download);
        body.Children.Add(tightButtons);

        body.Children.Add(_custom);
        var grid = RemoteUi.Form(out var row);
        var browse = new Button { Content = "Przeglądaj…" };
        _program.Text = _s.VncProgram ?? "";
        _args.Text = _s.VncArguments;
        row("Program", _program, browse);
        row("Argumenty", _args, null);
        grid.Margin = new Thickness(22, 4, 0, 0);
        body.Children.Add(grid);
        var help = Label("Zmienne: {host} (adres), {name} (nazwa hosta), {port}, {user}. Argumenty dzielą spacje, \"…\" grupuje; wartości zawsze zostają w jednym argumencie. " +
                         "RealVNC, UltraVNC i TigerVNC rozumieją „{host}::{port}”.", secondary: true, size: 12);
        help.Margin = new Thickness(22, 4, 0, 0);
        body.Children.Add(help);

        // Wykryte inne przeglądarki: jeden klik ustawia „Inny program”.
        var found = HostTools.OtherVncCandidates(Environment.GetEnvironmentVariable).Where(c => File.Exists(c.Path))
            .GroupBy(c => c.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        if (found.Count > 0)
        {
            var others = new WrapPanel { Margin = new Thickness(22, 6, 0, 0) };
            others.Children.Add(new TextBlock { Text = "Znalezione:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 12 });
            foreach (var (name, path) in found)
            {
                var b = new Button { Content = name, Margin = new Thickness(0, 0, 6, 0), ToolTip = path };
                b.Click += (_, _) =>
                {
                    _custom.IsChecked = true;
                    _program.Text = path;
                    _args.Text = HostViewerSettings.DefaultVncArguments;
                };
                others.Children.Add(b);
            }
            body.Children.Add(others);
        }

        body.Children.Add(Header("Własne programy w hostach", top: 18));
        body.Children.Add(Label("Program z bazy hostów (sposób „Własny program” albo inny program RDP/VNC w hoście) przy pierwszym uruchomieniu i po każdej zmianie " +
                                "pokazuje dokładne polecenie i czeka na zgodę.", secondary: true, size: 12));
        var reset = new Button { Content = "Cofnij wszystkie zgody…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        body.Children.Add(reset);

        _tight.IsChecked = _s.VncMode != HostViewerSettings.Custom;
        _custom.IsChecked = _s.VncMode == HostViewerSettings.Custom;
        void UpdateEnabled()
        {
            bool custom = _custom.IsChecked == true;
            _program.IsEnabled = _args.IsEnabled = browse.IsEnabled = custom;
        }
        _tight.Checked += (_, _) => UpdateEnabled();
        _custom.Checked += (_, _) => UpdateEnabled();
        UpdateEnabled();
        UpdateTightStatus();

        pickTight.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Wskaż TightVNC Viewer", Filter = "tvnviewer.exe|tvnviewer.exe|Programy|*.exe" };
            if (dlg.ShowDialog(this) != true) return;
            _s.TightVncPath = dlg.FileName;
            _tight.IsChecked = true;
            UpdateTightStatus();
        };
        download.Click += (_, _) =>
        {
            try { using (Process.Start(new ProcessStartInfo(HostLaunch.TightVncDownload) { UseShellExecute = true })) { } }
            catch { }
        };
        browse.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Title = "Wskaż przeglądarkę VNC", Filter = "Programy|*.exe|Wszystkie pliki|*.*" };
            if (dlg.ShowDialog(this) == true) _program.Text = dlg.FileName;
        };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Każdy własny program w hostach zapyta znowu o zgodę przed uruchomieniem. Kontynuować?", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            HostLaunch.ResetApprovals();
        };

        body.Children.Add(RemoteUi.Footer("Zapisz", Save));
        SetBody(body);
    }

    void UpdateTightStatus()
    {
        var path = _s.TightVncPath is { } own && File.Exists(own) ? own
            : HostTools.FirstExisting(HostTools.TightVncCandidates(Environment.GetEnvironmentVariable), File.Exists);
        _tightStatus.Text = path != null
            ? $"TightVNC: znaleziono w {path}"
            : "TightVNC: nie znaleziono. Pobierz ze strony tightvnc.com (wystarczy „TightVNC Viewer”, bez serwera) albo wskaż tvnviewer.exe.";
        _tightStatus.Foreground = path != null ? StatusOk : StatusMissing;
    }

    static readonly Brush StatusOk = new SolidColorBrush(Color.FromRgb(0x3B, 0xAA, 0x5C));
    static readonly Brush StatusMissing = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x2E));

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
        bool custom = _custom.IsChecked == true;
        var program = _program.Text.Trim();
        var args = _args.Text.Trim();
        if (custom)
        {
            string? problem = HostCommand.CheckProgram(program);
            if (problem == null)
            {
                try { HostCommand.SplitTemplate(args); }
                catch (HostCommandException ex) { problem = ex.Message; }
            }
            if (problem == null && HostLaunch.ResolveProgram(program) == null) problem = $"Nie znaleziono programu „{program}”.";
            if (problem != null)
            {
                MessageBox.Show(this, problem, Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        _s.VncMode = custom ? HostViewerSettings.Custom : HostViewerSettings.Auto;
        _s.VncProgram = program.Length > 0 ? program : null;
        _s.VncArguments = args.Length > 0 ? args : HostViewerSettings.DefaultVncArguments;
        _s.Normalize();
        DialogResult = true;
    }
}
