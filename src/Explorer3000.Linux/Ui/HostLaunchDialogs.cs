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
    static readonly IBrush StatusOk = Look.Ok;
    static readonly IBrush StatusMissing = Look.Warning;

    /// <summary>Hasło dla xfreerdp (idzie na standardowe wejście programu); null = anulowano.</summary>
    public static async Task<(string Password, bool Remember)?> AskRdpPassword(Window owner, HostTarget t, bool canRemember)
    {
        var w = new DialogWindow(L.T("Pulpit zdalny"), 460);
        w.Body.Children.Add(Look.Text(L.T($"Hasło dla {t.User} na {t.HostPort}")));
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        bool vault = App.Hosts?.IsEncrypted == true; // przy haśle głównym hasło idzie do zaszyfrowanej bazy, secret-tool niepotrzebny
        var remember = new CheckBox
        {
            Content = vault ? L.T("Zapamiętaj w bazie hostów (zaszyfrowanej hasłem głównym)")
                : canRemember ? L.T("Zapamiętaj w pęku kluczy systemu") : L.T($"Zapamiętaj (wymaga pakietu {SystemPackages.SecretTool.Name(SystemPackages.Current)})"),
            IsEnabled = canRemember || vault,
        };
        w.Body.Children.Add(remember);
        w.Body.Children.Add(Look.Text(L.T("Hasło trafia do xfreerdp przez standardowe wejście, nie w linii poleceń."), 12, muted: true));
        (string, bool)? answer = null;
        w.AddButton(L.T("Połącz"), () =>
        {
            answer = (box.Text ?? "", remember.IsChecked == true);
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => box.Focus();
        await w.ShowDialog<bool>(owner);
        return answer;
    }

    /// <summary>
    /// Zgoda na program z bazy hostów: dokładny program i argumenty. Domyślny przycisk to „Anuluj” (Enter nie uruchamia).
    /// </summary>
    /// <param name="launcherName">Własny rodzaj połączenia (ustawienia tego komputera); null = program zapisany w bazie hostów.</param>
    public static async Task<bool> ApproveCommand(Window owner, HostEntry host, HostMethod method, LaunchCommand cmd, string template, string? launcherName = null)
    {
        var w = new DialogWindow(L.T("Uruchomić program?"), 640);
        var intro = Look.Text(launcherName != null
            ? L.T($"„{host.DisplayName}” → „{method.DisplayName}” uruchomi program rodzaju połączenia „{launcherName}” (Programy połączeń na tym komputerze). Sprawdź go przed pierwszym uruchomieniem.")
            : L.T($"„{host.DisplayName}” → „{method.DisplayName}” uruchomi program z bazy hostów. Sprawdź go przed pierwszym uruchomieniem."));
        intro.TextWrapping = TextWrapping.Wrap;
        w.Body.Children.Add(intro);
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
        Row(L.T("Program"), cmd.Program);
        Row(L.T("Argumenty"), cmd.Arguments.Count == 0 ? L.T("(brak)") : string.Join("\n", cmd.Arguments.Select((a, i) => $"{i + 1}: {a}")));
        Row(L.T("Szablon"), template);
        w.Body.Children.Add(grid);
        w.Body.Children.Add(new TextBlock
        {
            Text = launcherName != null
                ? L.T("Uruchom tylko, jeśli znasz ten program i jego argumenty. Adres, port i użytkownik pochodzą z hosta. Każdy argument trafia do programu osobno (bez powłoki). Po zmianie programu albo argumentów rodzaju program zapyta ponownie.")
                : L.T("Uruchom tylko, jeśli znasz ten program i jego argumenty. Baza hostów zaimportowana od kogoś innego może zawierać szkodliwe polecenie. Każdy argument trafia do programu osobno (bez powłoki). Po zmianie programu albo argumentów program zapyta ponownie."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = StatusMissing,
        });
        bool run = false;
        var runButton = new Button { Content = L.T("Uruchom"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        runButton.Click += (_, _) =>
        {
            run = true;
            w.Close(true);
        };
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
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

    static Grid Form(out Action<string, Control, Control?> row)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*,Auto") };
        row = (label, c, extra) =>
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            l.VerticalAlignment = VerticalAlignment.Center;
            c.Margin = new Thickness(0, 3);
            Grid.SetRow(l, r);
            Grid.SetRow(c, r);
            Grid.SetColumn(c, 1);
            grid.Children.Add(l);
            grid.Children.Add(c);
            if (extra == null) return;
            extra.Margin = new Thickness(6, 3, 0, 3);
            Grid.SetRow(extra, r);
            Grid.SetColumn(extra, 2);
            grid.Children.Add(extra);
        };
        return grid;
    }

    /// <summary>
    /// Programy połączeń: RDP (Remmina / xfreerdp), domyślny program VNC (automatycznie albo własny rodzaj) i lista
    /// własnych rodzajów połączeń - ustawienia tego komputera, nie bazy hostów. Null = anulowano.
    /// </summary>
    public static async Task<HostViewerSettings?> ViewerSettings(Window owner, HostViewerSettings current)
    {
        var s = current.Clone();
        var w = new DialogWindow(L.T("Programy połączeń"), 680);

        // RDP
        w.Body.Children.Add(Look.Text(L.T("Pulpit zdalny (RDP)"), 14, bold: true));
        string[] rdpModes = [HostViewerSettings.Auto, HostViewerSettings.Remmina, HostViewerSettings.FreeRdp];
        var rdp = new ComboBox
        {
            ItemsSource = new[] { L.T("Automatycznie (Remmina, potem xfreerdp)"), "Remmina", "xfreerdp (FreeRDP)" },
            SelectedIndex = Math.Max(0, Array.IndexOf(rdpModes, s.RdpLinux)), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        w.Body.Children.Add(rdp);
        var remmina = Desktop.Which("remmina");
        var remminaRdp = HostLaunch.Remmina("rdp");
        var remminaVnc = HostLaunch.Remmina("vnc");
        var freerdp = HostLaunch.FreeRdp;
        var remminaAll = SystemPackages.Hint(SystemPackages.RemminaRdp.With(SystemPackages.RemminaVncPlugin));
        w.Body.Children.Add(Status(remmina == null ? L.T($"Remmina: nie znaleziono ({remminaAll})")
            : remminaRdp != null ? L.T($"Remmina: znaleziono w {remmina}") : L.T($"Remmina: znaleziono w {remmina}, ale bez wtyczki RDP ({SystemPackages.Hint(SystemPackages.RemminaRdpPlugin)})"),
            remminaRdp != null));
        w.Body.Children.Add(Status(freerdp != null ? L.T($"FreeRDP: znaleziono w {freerdp} (hasło przez standardowe wejście, certyfikat zapamiętany przy pierwszym połączeniu)")
            : L.T($"FreeRDP: nie znaleziono ({HostLaunch.FreeRdpHint})"), freerdp != null));

        // VNC: domyślny program
        var vncHeader = Look.Text("VNC", 14, bold: true);
        vncHeader.Margin = new Thickness(0, 10, 0, 0);
        w.Body.Children.Add(vncHeader);
        var vnc = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTip.SetTip(vnc, L.T("Program dla sposobów VNC z „Program: domyślny z ustawień”. Inny program dla jednego hosta wybierzesz w oknie sposobu."));
        w.Body.Children.Add(vnc);
        w.Body.Children.Add(Status(remmina == null ? L.T("Remmina: nie znaleziono")
            : remminaVnc != null ? L.T($"Remmina: znaleziono w {remmina}") : L.T($"Remmina: bez wtyczki VNC ({SystemPackages.Hint(SystemPackages.RemminaVncPlugin)})"), remminaVnc != null));
        var vncviewer = Desktop.Which("vncviewer");
        w.Body.Children.Add(Status(vncviewer != null ? L.T($"vncviewer: znaleziono w {vncviewer}") : L.T($"vncviewer: nie znaleziono ({SystemPackages.Hint(SystemPackages.TigerVnc)})"), vncviewer != null));
        var gvnc = Desktop.Which("gvncviewer");
        var noGvnc = SystemPackages.GVncViewer.Name(SystemPackages.Current).Length == 0
            ? L.T("gvncviewer: nie znaleziono (ta dystrybucja nie ma go w repozytorium)")
            : L.T($"gvncviewer: nie znaleziono ({SystemPackages.Hint(SystemPackages.GVncViewer)})");
        w.Body.Children.Add(Status(gvnc != null ? L.T($"gvncviewer: znaleziono w {gvnc}") : noGvnc, gvnc != null));

        // Własne rodzaje
        var launchersHeader = Look.Text(L.T("Własne rodzaje połączeń"), 14, bold: true);
        launchersHeader.Margin = new Thickness(0, 10, 0, 0);
        w.Body.Children.Add(launchersHeader);
        var about = Look.Text(L.T("Rodzaj to program z argumentami, np. Remmina dla jednych hostów, vncviewer dla innych. W oknie hosta: „Dodaj ▾” pokazuje rodzaje pod wbudowanymi, a sposób VNC / RDP może wybrać rodzaj jako program."), 12, muted: true);
        about.TextWrapping = TextWrapping.Wrap;
        w.Body.Children.Add(about);
        var list = new ListBox { Height = 170 };
        w.Body.Children.Add(list);

        string? vncChoice = s.VncMode == HostViewerSettings.Launcher ? s.VncLauncherId : null;
        bool filling = false;
        void Refresh(int select)
        {
            list.ItemsSource = s.Launchers.Select(l =>
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                line.Children.Add(Look.Text(l.Name, 13, bold: true));
                var info = Look.Text($"{HostLauncher.BaseKindName(l.BaseKind)} · :{l.DefaultPort} · {l.Program} {l.Arguments}".Replace(" · :0", ""), 12, muted: true);
                info.TextTrimming = TextTrimming.CharacterEllipsis;
                line.Children.Add(info);
                if (HostLaunch.ResolveProgram(l.Program) == null)
                    line.Children.Add(new TextBlock { Text = L.T("nie znaleziono programu"), FontSize = 12, Foreground = StatusMissing });
                ToolTip.SetTip(line, $"{l.Program}\n{l.Arguments}");
                return line;
            }).ToList();
            if (s.Launchers.Count > 0) list.SelectedIndex = Math.Clamp(select, 0, s.Launchers.Count - 1);

            // Domyślny program VNC: wybór po Id (lista budowana od nowa).
            filling = true;
            var vncLaunchers = HostLaunchers.ForKind(s, HostMethodKind.Vnc);
            vnc.ItemsSource = new[] { L.T("Automatycznie (Remmina, vncviewer, gvncviewer)") }
                .Concat(vncLaunchers.Select(l => $"{l.Name}  ({HostLauncher.BaseKindName(l.BaseKind)})")).ToList();
            int index = vncLaunchers.FindIndex(l => l.Id == vncChoice);
            vnc.SelectedIndex = index + 1;
            vnc.Tag = vncLaunchers;
            if (index < 0) vncChoice = null;
            filling = false;
        }
        vnc.SelectionChanged += (_, _) =>
        {
            if (filling) return;
            var items = vnc.Tag as List<HostLauncher>;
            vncChoice = vnc.SelectedIndex > 0 && items != null && vnc.SelectedIndex - 1 < items.Count ? items[vnc.SelectedIndex - 1].Id : null;
        };

        HostLauncher? Selected() => list.SelectedIndex >= 0 && list.SelectedIndex < s.Launchers.Count ? s.Launchers[list.SelectedIndex] : null;
        async Task Add(HostLauncher l)
        {
            var baseName = l.Name;
            for (int i = 2; baseName.Length > 0 && s.Launchers.Any(x => string.Equals(x.Name, l.Name, StringComparison.CurrentCultureIgnoreCase)); i++) l.Name = $"{baseName} ({i})";
            if (await EditLauncher(w, l, s.Launchers, isNew: true) is not { } added) return;
            s.Launchers.Add(added);
            Refresh(s.Launchers.Count - 1);
        }
        async Task Edit()
        {
            if (Selected() is not { } l) return;
            int i = s.Launchers.IndexOf(l);
            if (await EditLauncher(w, l, s.Launchers, isNew: false) is not { } edited) return;
            s.Launchers[i] = edited;
            Refresh(i);
        }
        list.DoubleTapped += async (_, _) => await Edit();

        var add = new Button { Content = L.T("Dodaj ▾") };
        add.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            var templates = HostLaunch.DetectTemplates();
            foreach (var t in templates)
            {
                var mi = new MenuItem { Header = L.T($"{t.Name} (znaleziono)") };
                ToolTip.SetTip(mi, t.Program);
                mi.Click += async (_, _) => await Add(t.Create());
                menu.Items.Add(mi);
            }
            if (templates.Count > 0) menu.Items.Add(new Separator());
            var other = new MenuItem { Header = L.T("Inny program…") };
            other.Click += async (_, _) => await Add(new HostLauncher { BaseKind = HostMethodKind.Vnc, Arguments = HostViewerSettings.DefaultVncArguments });
            menu.Items.Add(other);
            menu.Open(add);
        };
        var buttons = new WrapPanel();
        void Btn(Control b)
        {
            b.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(b);
        }
        Btn(add);
        Btn(Look.Button(L.T("Edytuj…"), async () => await Edit()));
        Btn(Look.Button(L.T("Usuń"), async () =>
        {
            if (Selected() is not { } l) return;
            int used = 0;
            try
            {
                if (App.Hosts is { IsLocked: false } store) used = HostLaunchers.UsageCount(s, store.Database, l);
            }
            catch { }
            var text = used > 0
                ? L.T($"Usunąć rodzaj „{l.Name}”?\n\nUżywa go {used} {L.Pl(used, "sposób", "sposoby", "sposobów")} w hostach - po usunięciu pokażą „brak programu”, dopóki nie dodasz rodzaju o tej nazwie albo nie wybierzesz innego.")
                : L.T($"Usunąć rodzaj „{l.Name}”?");
            if (!await Dialogs.Confirm(w, L.T("Programy połączeń"), text)) return;
            int i = s.Launchers.IndexOf(l);
            s.Launchers.RemoveAt(i);
            Refresh(i);
        }));
        void Move(int d)
        {
            int i = list.SelectedIndex, j = i + d;
            if (i < 0 || j < 0 || j >= s.Launchers.Count) return;
            (s.Launchers[i], s.Launchers[j]) = (s.Launchers[j], s.Launchers[i]);
            Refresh(j);
        }
        Btn(Look.Button(L.T("W górę"), () => Move(-1)));
        Btn(Look.Button(L.T("W dół"), () => Move(1)));
        w.Body.Children.Add(buttons);
        Refresh(0);

        // Zgody
        var approvalsHeader = Look.Text(L.T("Zgody"), 14, bold: true);
        approvalsHeader.Margin = new Thickness(0, 10, 0, 0);
        w.Body.Children.Add(approvalsHeader);
        var approvals = Look.Text(L.T("Własny rodzaj i program zapisany w hoście (sposób „Własny program” albo inny program RDP/VNC) przy pierwszym uruchomieniu i po każdej zmianie programu albo argumentów pokazują dokładne polecenie i czekają na zgodę."), 12, muted: true);
        approvals.TextWrapping = TextWrapping.Wrap;
        w.Body.Children.Add(approvals);
        w.Body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Look.Button(L.T("Cofnij wszystkie zgody…"), async () =>
                {
                    if (await Dialogs.Confirm(w, L.T("Programy połączeń"), L.T("Każdy własny rodzaj i własny program w hostach zapyta znowu o zgodę przed uruchomieniem. Kontynuować?")))
                        HostLaunch.ResetApprovals();
                }),
            },
        });

        bool saved = false;
        w.AddButton(L.T("Zapisz"), () =>
        {
            s.RdpLinux = rdpModes[Math.Max(0, rdp.SelectedIndex)];
            if (vncChoice != null && s.FindLauncher(vncChoice) != null)
            {
                s.VncMode = HostViewerSettings.Launcher;
                s.VncLauncherId = vncChoice;
            }
            else
            {
                s.VncMode = HostViewerSettings.Auto;
                s.VncLauncherId = null;
            }
            s.Normalize();
            saved = true;
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        return saved ? s : null;
    }

    /// <summary>Jeden własny rodzaj połączenia (kopia); null = anulowano. Gotowe szablony wykrytych programów wypełniają pola.</summary>
    public static async Task<HostLauncher?> EditLauncher(Window owner, HostLauncher launcher, List<HostLauncher> all, bool isNew)
    {
        var l = launcher.Clone();
        var w = new DialogWindow(isNew ? L.T("Nowy rodzaj połączenia") : L.T("Rodzaj połączenia"), 620);
        var name = new TextBox { Text = l.Name, PlaceholderText = L.T("np. Remmina VNC, TigerVNC") };
        ToolTip.SetTip(name, L.T("Nazwa w menu „Dodaj ▾” w oknie hosta i w menu hosta. Po tej nazwie baza z innego komputera znajduje rodzaj."));
        var kind = new ComboBox
        {
            ItemsSource = HostLauncher.BaseKinds.Select(HostLauncher.BaseKindName).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(HostLauncher.BaseKinds, l.BaseKind)), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var program = new TextBox { Text = l.Program, PlaceholderText = L.T("np. remmina albo /usr/bin/vncviewer") };
        var args = new TextBox { Text = l.Arguments, FontFamily = new FontFamily("monospace") };
        var port = new TextBox { Width = 90, Text = l.Port?.ToString() ?? (HostMethod.DefaultPort(l.BaseKind) is int dp and > 0 ? dp.ToString() : "") };
        var portHint = Look.Text("", 12, muted: true);
        portHint.VerticalAlignment = VerticalAlignment.Center;
        var portLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        portLine.Children.Add(port);
        portLine.Children.Add(portHint);
        HostMethodKind Kind() => HostLauncher.BaseKinds[Math.Max(0, kind.SelectedIndex)];
        void Hint() => portHint.Text = HostMethod.DefaultPort(Kind()) is int p and > 0 ? L.T($"domyślnie {p}") : L.T("puste = bez portu");

        var templates = HostLaunch.DetectTemplates();
        if (templates.Count > 0)
        {
            var wrap = new WrapPanel();
            var label = Look.Text(L.T("Gotowe szablony:"), 12, muted: true);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 8, 4);
            wrap.Children.Add(label);
            foreach (var t in templates)
            {
                var b = Look.Button(t.Name, () =>
                {
                    var current = (name.Text ?? "").Trim();
                    if (current.Length == 0 || all.All(x => x.Id == l.Id || !string.Equals(x.Name, t.Name, StringComparison.CurrentCultureIgnoreCase)))
                        name.Text = t.Name;
                    kind.SelectedIndex = Math.Max(0, Array.IndexOf(HostLauncher.BaseKinds, t.BaseKind));
                    program.Text = t.Program;
                    args.Text = t.Arguments;
                    port.Text = HostMethod.DefaultPort(t.BaseKind) is int p and > 0 ? p.ToString() : "";
                });
                b.Margin = new Thickness(0, 0, 6, 4);
                ToolTip.SetTip(b, $"{t.Program}\n{t.Arguments}");
                wrap.Children.Add(b);
            }
            w.Body.Children.Add(wrap);
        }

        var browse = new Button { Content = L.T("Przeglądaj…") };
        var grid = Form(out var row);
        row(L.T("Nazwa"), name, null);
        row(L.T("Rodzaj bazowy"), kind, null);
        row(L.T("Program"), program, browse);
        row(L.T("Argumenty"), args, null);
        row(L.T("Domyślny port"), portLine, null);
        w.Body.Children.Add(grid);
        var help = Look.Text(L.T("Zmienne: {host} i {address} (adres), {name} (nazwa hosta), {port}, {user}, {key} (plik klucza). Argumenty dzielą spacje, \"…\" grupuje; wartości zawsze zostają w jednym argumencie (bez powłoki). Hasła nigdy nie trafiają do argumentów. Rodzaj bazowy ustala domyślny port i domyślne argumenty (VNC: {host}::{port}, RDP: /v:{host}:{port})."), 12, muted: true);
        help.TextWrapping = TextWrapping.Wrap;
        w.Body.Children.Add(help);
        var error = new TextBlock { Foreground = Look.Error, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        w.Body.Children.Add(error);

        var shown = l.BaseKind;
        kind.SelectionChanged += (_, _) =>
        {
            // Port idzie za rodzajem bazowym, dopóki użytkownik nie wpisał własnego.
            var t = (port.Text ?? "").Trim();
            if (t.Length == 0 || t == HostMethod.DefaultPort(shown).ToString())
                port.Text = HostMethod.DefaultPort(Kind()) is int p and > 0 ? p.ToString() : "";
            shown = Kind();
            Hint();
        };
        browse.Click += async (_, _) =>
        {
            var files = await w.StorageProvider.OpenAsync(new FilePickerOpenOptions { Title = L.T("Wybierz program") });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } p) return;
            program.Text = p;
            if ((name.Text ?? "").Trim().Length == 0) name.Text = HostLauncher.ProgramName(p);
        };
        Hint();

        bool saved = false;
        w.AddButton(isNew ? L.T("Dodaj") : L.T("Zapisz"), () =>
        {
            int? portValue = null;
            var pt = (port.Text ?? "").Trim();
            if (pt.Length > 0)
            {
                if (!int.TryParse(pt, out int p) || p is < 1 or > 65535)
                {
                    error.Text = L.T("Port musi być liczbą od 1 do 65535 (albo pusty).");
                    error.IsVisible = true;
                    return;
                }
                portValue = p;
            }
            var candidate = l.Clone();
            candidate.Name = (name.Text ?? "").Trim();
            candidate.BaseKind = Kind();
            candidate.Program = (program.Text ?? "").Trim();
            candidate.Arguments = (args.Text ?? "").Trim();
            candidate.Port = portValue == HostMethod.DefaultPort(Kind()) ? null : portValue;
            var problem = HostLaunchers.Problem(candidate, all);
            if (problem == null && HostLaunch.ResolveProgram(candidate.Program) == null) problem = L.T($"Nie znaleziono programu „{candidate.Program}”.");
            if (problem != null)
            {
                error.Text = problem;
                error.IsVisible = true;
                return;
            }
            candidate.Normalize();
            l = candidate;
            saved = true;
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => ((name.Text ?? "").Length == 0 ? name : program).Focus();
        await w.ShowDialog<bool>(owner);
        return saved ? l : null;
    }
}
