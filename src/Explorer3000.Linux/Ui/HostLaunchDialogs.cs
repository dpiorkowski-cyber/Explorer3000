using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okna uruchamiania metod hosta: hasło RDP (xfreerdp), zgoda na program z bazy hostów, programy połączeń.</summary>
public static class HostLaunchDialogs
{
    static readonly IBrush StatusOk = new SolidColorBrush(Color.Parse("#3BAA5C"));
    static readonly IBrush StatusMissing = new SolidColorBrush(Color.Parse("#E08A2E"));

    /// <summary>Hasło dla xfreerdp (idzie na standardowe wejście programu); null = anulowano.</summary>
    public static async Task<(string Password, bool Remember)?> AskRdpPassword(Window owner, HostTarget t, bool canRemember)
    {
        var w = new DialogWindow("Pulpit zdalny", 460);
        w.Body.Children.Add(Look.Text($"Hasło dla {t.User} na {t.HostPort}"));
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        var remember = new CheckBox
        {
            Content = canRemember ? "Zapamiętaj w pęku kluczy systemu" : "Zapamiętaj (wymaga pakietu libsecret-tools)",
            IsEnabled = canRemember,
        };
        w.Body.Children.Add(remember);
        w.Body.Children.Add(Look.Text("Hasło trafia do xfreerdp przez standardowe wejście, nie w linii poleceń.", 12, muted: true));
        (string, bool)? answer = null;
        w.AddButton("Połącz", () =>
        {
            answer = (box.Text ?? "", remember.IsChecked == true);
            w.Close(true);
        }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        w.Opened += (_, _) => box.Focus();
        await w.ShowDialog<bool>(owner);
        return answer;
    }

    /// <summary>
    /// Zgoda na program z bazy hostów: dokładny program i argumenty. Domyślny przycisk to „Anuluj” (Enter nie uruchamia).
    /// </summary>
    public static async Task<bool> ApproveCommand(Window owner, HostEntry host, HostMethod method, LaunchCommand cmd, string template)
    {
        var w = new DialogWindow("Uruchomić program?", 640);
        w.Body.Children.Add(Look.Text($"„{host.DisplayName}” → „{method.DisplayName}” uruchomi program z bazy hostów. Sprawdź go przed pierwszym uruchomieniem."));
        var mono = new FontFamily("monospace");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*") };
        void Row(string label, string value)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            l.VerticalAlignment = VerticalAlignment.Top;
            l.Margin = new Thickness(0, 6, 10, 0);
            var v = new TextBox { Text = value, IsReadOnly = true, FontFamily = mono, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxHeight = 220, Margin = new Thickness(0, 3) };
            Grid.SetRow(l, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
        }
        Row("Program", cmd.Program);
        Row("Argumenty", cmd.Arguments.Count == 0 ? "(brak)" : string.Join("\n", cmd.Arguments.Select((a, i) => $"{i + 1}: {a}")));
        Row("Szablon", template);
        w.Body.Children.Add(grid);
        w.Body.Children.Add(new TextBlock
        {
            Text = "Uruchom tylko, jeśli znasz ten program i jego argumenty. Baza hostów zaimportowana od kogoś innego może zawierać szkodliwe polecenie. " +
                   "Każdy argument trafia do programu osobno (bez powłoki). Po zmianie programu albo argumentów program zapyta ponownie.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = StatusMissing,
        });
        bool run = false;
        var runButton = new Button { Content = "Uruchom", MinWidth = 90 };
        runButton.Click += (_, _) =>
        {
            run = true;
            w.Close(true);
        };
        var cancel = new Button { Content = "Anuluj", MinWidth = 90, IsDefault = true };
        cancel.Classes.Add("accent");
        cancel.Click += (_, _) => w.Close(false);
        w.Footer.Children.Add(runButton);
        w.Footer.Children.Add(cancel);
        w.Opened += (_, _) => cancel.Focus();
        await w.ShowDialog<bool>(owner);
        return run;
    }

    static TextBlock Status(string text, bool ok) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = ok ? StatusOk : StatusMissing, Margin = new Thickness(4, 0, 0, 0),
    };

    /// <summary>Programy połączeń: RDP (Remmina / xfreerdp), VNC (automatycznie albo inny program). Null = anulowano.</summary>
    public static async Task<HostViewerSettings?> ViewerSettings(Window owner, HostViewerSettings current)
    {
        var s = new HostViewerSettings
        {
            VncMode = current.VncMode,
            TightVncPath = current.TightVncPath,
            VncProgram = current.VncProgram,
            VncArguments = current.VncArguments,
            RdpLinux = current.RdpLinux,
        };
        var w = new DialogWindow("Programy połączeń", 640);

        // RDP
        w.Body.Children.Add(Look.Text("Pulpit zdalny (RDP)", 14, bold: true));
        string[] rdpModes = [HostViewerSettings.Auto, HostViewerSettings.Remmina, HostViewerSettings.FreeRdp];
        var rdp = new ComboBox
        {
            ItemsSource = new[] { "Automatycznie (Remmina, potem xfreerdp)", "Remmina", "xfreerdp (FreeRDP)" },
            SelectedIndex = Math.Max(0, Array.IndexOf(rdpModes, s.RdpLinux)), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        w.Body.Children.Add(rdp);
        var remmina = Desktop.Which("remmina");
        var remminaRdp = HostLaunch.Remmina("rdp");
        var remminaVnc = HostLaunch.Remmina("vnc");
        var freerdp = HostLaunch.FreeRdp;
        w.Body.Children.Add(Status(remmina == null ? "Remmina: nie znaleziono (sudo apt install remmina remmina-plugin-rdp remmina-plugin-vnc)"
            : remminaRdp != null ? $"Remmina: znaleziono w {remmina}" : $"Remmina: znaleziono w {remmina}, ale bez wtyczki RDP (sudo apt install remmina-plugin-rdp)",
            remminaRdp != null));
        w.Body.Children.Add(Status(freerdp != null ? $"FreeRDP: znaleziono w {freerdp} (hasło przez standardowe wejście, certyfikat zapamiętany przy pierwszym połączeniu)"
            : "FreeRDP: nie znaleziono (sudo apt install freerdp2-x11 albo freerdp3-x11)", freerdp != null));

        // VNC
        var vncHeader = Look.Text("VNC", 14, bold: true);
        vncHeader.Margin = new Thickness(0, 10, 0, 0);
        w.Body.Children.Add(vncHeader);
        var vnc = new ComboBox
        {
            ItemsSource = new[] { "Automatycznie (Remmina, vncviewer, gvncviewer)", "Inny program" },
            SelectedIndex = s.VncMode == HostViewerSettings.Custom ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        w.Body.Children.Add(vnc);
        w.Body.Children.Add(Status(remmina == null ? "Remmina: nie znaleziono"
            : remminaVnc != null ? $"Remmina: znaleziono w {remmina}" : "Remmina: bez wtyczki VNC (sudo apt install remmina-plugin-vnc)", remminaVnc != null));
        var vncviewer = Desktop.Which("vncviewer");
        w.Body.Children.Add(Status(vncviewer != null ? $"vncviewer: znaleziono w {vncviewer}" : "vncviewer: nie znaleziono (sudo apt install tigervnc-viewer)", vncviewer != null));
        var gvnc = Desktop.Which("gvncviewer");
        w.Body.Children.Add(Status(gvnc != null ? $"gvncviewer: znaleziono w {gvnc}" : "gvncviewer: nie znaleziono (sudo apt install gvncviewer)", gvnc != null));

        var program = new TextBox { Text = s.VncProgram ?? "", PlaceholderText = "np. /usr/bin/vncviewer albo realvnc-vnc-viewer" };
        var args = new TextBox { Text = s.VncArguments, FontFamily = new FontFamily("monospace") };
        var browse = new Button { Content = "Przeglądaj…", Margin = new Thickness(6, 0, 0, 0) };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*,Auto") };
        void Row(string label, Control c, Control? extra)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            c.Margin = new Thickness(0, 3);
            Grid.SetRow(l, r);
            Grid.SetRow(c, r);
            Grid.SetColumn(c, 1);
            grid.Children.Add(l);
            grid.Children.Add(c);
            if (extra == null) return;
            Grid.SetRow(extra, r);
            Grid.SetColumn(extra, 2);
            grid.Children.Add(extra);
        }
        Row("Program", program, browse);
        Row("Argumenty", args, null);
        w.Body.Children.Add(grid);
        w.Body.Children.Add(Look.Text("Zmienne: {host} (adres), {name} (nazwa hosta), {port}, {user}. Argumenty dzielą spacje, \"…\" grupuje; wartości zawsze zostają w jednym argumencie. " +
                                      "TigerVNC, RealVNC i TightVNC rozumieją „{host}::{port}”.", 12, muted: true));
        void UpdateEnabled() => program.IsEnabled = args.IsEnabled = browse.IsEnabled = vnc.SelectedIndex == 1;
        vnc.SelectionChanged += (_, _) => UpdateEnabled();
        UpdateEnabled();
        browse.Click += async (_, _) =>
        {
            var files = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Wskaż przeglądarkę VNC" });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) program.Text = p;
        };

        // Zgody
        var approvalsHeader = Look.Text("Własne programy w hostach", 14, bold: true);
        approvalsHeader.Margin = new Thickness(0, 10, 0, 0);
        w.Body.Children.Add(approvalsHeader);
        w.Body.Children.Add(Look.Text("Program z bazy hostów (sposób „Własny program” albo inny program RDP/VNC w hoście) przy pierwszym uruchomieniu i po każdej zmianie " +
                                      "pokazuje dokładne polecenie i czeka na zgodę.", 12, muted: true));
        w.Body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Look.Button("Cofnij wszystkie zgody…", async () =>
                {
                    if (await Dialogs.Confirm(w, "Programy połączeń", "Każdy własny program w hostach zapyta znowu o zgodę przed uruchomieniem. Kontynuować?"))
                        HostLaunch.ResetApprovals();
                }),
            },
        });

        var error = new TextBlock { Foreground = Brushes.IndianRed, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        w.Body.Children.Add(error);
        bool saved = false;
        w.AddButton("Zapisz", () =>
        {
            bool custom = vnc.SelectedIndex == 1;
            var prog = (program.Text ?? "").Trim();
            var a = (args.Text ?? "").Trim();
            string? problem = null;
            if (custom)
            {
                problem = HostCommand.CheckProgram(prog);
                if (problem == null)
                {
                    try { HostCommand.SplitTemplate(a); }
                    catch (HostCommandException ex) { problem = ex.Message; }
                }
                if (problem == null && HostLaunch.ResolveProgram(prog) == null) problem = $"Nie znaleziono programu „{prog}”.";
            }
            if (problem != null)
            {
                error.Text = problem;
                error.IsVisible = true;
                return;
            }
            s.RdpLinux = rdpModes[Math.Max(0, rdp.SelectedIndex)];
            s.VncMode = custom ? HostViewerSettings.Custom : HostViewerSettings.Auto;
            s.VncProgram = prog.Length > 0 ? prog : null;
            s.VncArguments = a.Length > 0 ? a : HostViewerSettings.DefaultVncArguments;
            s.Normalize();
            saved = true;
            w.Close(true);
        }, primary: true);
        w.AddButton("Anuluj", () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        return saved ? s : null;
    }
}
