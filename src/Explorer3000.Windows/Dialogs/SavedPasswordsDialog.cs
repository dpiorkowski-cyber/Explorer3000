using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Baza hostów” → „Zapisane hasła…”: hasła zapamiętane przez program, pogrupowane po hoście z licznikiem, wpisy bez hosta
/// i zapominanie wielu naraz. Samych haseł okno nie pokazuje ani nie kopiuje (tylko do czego są i gdzie leżą).
/// </summary>
public sealed class SavedPasswordsDialog : DialogBase
{
    readonly StackPanel _body = new() { Margin = new Thickness(20, 4, 20, 20) };
    readonly StackPanel _list = new();
    readonly ListMessage _empty = new(); // pusto, sprawdzanie, zablokowana: w miejscu listy
    readonly Notice _note = new(3) { Margin = new Thickness(0, 6, 0, 0) };
    readonly List<(CheckBox Box, SavedPassword Item)> _rows = new();
    readonly Button _forget, _all, _refresh;
    int _generation;
    readonly Action _onChanged;

    static string SystemPlace => L.T("Menedżer poświadczeń Windows");
    static HostsStore Hosts => App.Hosts;

    public SavedPasswordsDialog() : base(L.T("Zapisane hasła"), 680)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.NoResize;

        _body.Children.Add(VaultUi.Note(L.T("Hasła zapamiętane przez program: do którego hosta i sposobu połączenia należą i gdzie leżą. Samych haseł lista nie pokazuje ani nie kopiuje. Każdy sposób połączenia ma własny wpis (np. pliki SFTP na dwóch portach to dwa hasła).")));
        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 8, 0, 0),
            Child = new Grid
            {
                Height = 400,
                Children = { new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, _empty },
            },
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _body.Children.Add(frame);
        _body.Children.Add(_note);
        _forget = Steady.Captions(Small(L.T("Zapomnij zaznaczone…"), () => _ = ForgetSelectedAsync(), L.T("Usuwa zaznaczone hasła z magazynu i rozłącza połączenia, które ich używają")),
            L.T("Zapomnij zaznaczone…"), L.T($"Zapomnij zaznaczone ({9999})…"));
        _all = Small(L.T("Zaznacz wszystkie"), () =>
        {
            bool all = _rows.All(r => r.Box.IsChecked == true);
            foreach (var (b, _) in _rows) b.IsChecked = !all;
        }, L.T("Drugie kliknięcie odznacza wszystkie"));
        _refresh = Small(L.T("Odśwież"), () => _ = RefreshAsync());
        _body.Children.Add(new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Children = { _forget, _all, _refresh } });
        var close = new Button { Content = L.T("Zamknij"), IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => Close();
        _body.Children.Add(close);
        UpdateButtons();
        SetBody(_body);

        _onChanged = () => Dispatcher.BeginInvoke(() => _ = RefreshAsync());
        Hosts.Changed += _onChanged;
        Closed += (_, _) => Hosts.Changed -= _onChanged;
        Loaded += (_, _) => _ = RefreshAsync();
    }

    static Button Small(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        if (tip != null) b.ToolTip = tip;
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>Lista zapisanych haseł (sprawdzanie magazynów w tle). Starsze odświeżenie, które skończy się później, jest pomijane.</summary>
    async Task RefreshAsync()
    {
        int generation = ++_generation;
        Clear();
        if (Hosts.IsLocked)
        {
            var unlock = new Button { Content = L.T("Odblokuj…") };
            unlock.Click += (_, _) => _ = HostsVaultUi.EnsureUnlockedAsync(this);
            _empty.Show(L.T("Baza hostów jest zablokowana"), L.T("Lista zapisanych haseł pokaże się po odblokowaniu."), unlock);
            return;
        }
        _empty.Show(L.T("Sprawdzanie zapisanych haseł…"));
        var candidates = SavedPasswords.Candidates(Hosts.Database, App.Config.RemoteConnections.ToList());
        var system = HostsVaultUi.Vault?.System;
        SavedPasswordScan scan;
        try
        {
            scan = await Task.Run(() => SavedPasswords.Scan(candidates, Hosts, system, SystemPlace));
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            var again = new Button { Content = L.T("Spróbuj ponownie") };
            again.Click += (_, _) => _ = RefreshAsync();
            _empty.Show(L.T("Nie udało się sprawdzić zapisanych haseł"), L.T("Sprawdź, czy Menedżer poświadczeń Windows działa, i spróbuj ponownie."), again);
            _note.Error(ex.Message);
            return;
        }
        if (generation != _generation) return;
        if (Hosts.IsLocked)
        {
            _ = RefreshAsync(); // zablokowana w międzyczasie
            return;
        }
        Render(scan);
    }

    void Clear()
    {
        _list.Children.Clear(); // układ: lista przewija się w ramce o stałej wysokości
        _rows.Clear();
        _note.Clear();
        _empty.Hide();
        UpdateButtons();
    }

    void Render(SavedPasswordScan scan)
    {
        Clear();
        if (scan.Items.Count == 0 && scan.SystemError != null)
            _empty.Show(L.T("Nie udało się sprawdzić zapisanych haseł"), L.T("Szczegóły są pod listą."));
        else if (scan.Items.Count == 0)
            _empty.Show(L.T("Brak zapisanych haseł"), L.T("Hasło zapisze się, gdy przy łączeniu zaznaczysz „Zapamiętaj”."));
        else if (!scan.Items.Any(i => i.Section == SavedPasswordSection.Hosts))
            _list.Children.Add(VaultUi.Note(L.T("Żaden host nie ma zapisanego hasła."), size: 13)); // układ: lista w ramce
        foreach (var section in scan.Items.GroupBy(i => i.Section))
        {
            var head = Pieces.Text(section.Key switch
            {
                SavedPasswordSection.Hosts => L.T("Hosty"),
                SavedPasswordSection.Backup => L.T("Kopie zapasowe bazy hostów"),
                _ => L.T("Bez hosta"),
            }, 14, bold: true);
            head.Margin = new Thickness(0, _list.Children.Count == 0 ? 2 : 12, 0, 2);
            _list.Children.Add(head); // układ: lista w ramce
            if (section.Key == SavedPasswordSection.Orphan)
            {
                var note = VaultUi.Note(L.T("Wpisy programu, których nie używa żaden host (host usunięty albo zmieniony adres, użytkownik lub port). Można je zapomnieć."));
                note.Margin = new Thickness(0, 0, 0, 4);
                _list.Children.Add(note); // układ: lista w ramce
            }
            if (section.Key == SavedPasswordSection.Hosts)
            {
                // Host z licznikiem, pod nim jego hasła (wcięte).
                foreach (var (hostName, group, items) in SavedPasswords.ByHost(section))
                {
                    var title = Pieces.Line($"{hostName}   ({SavedPasswords.CountText(items.Count)}){(group.Length > 0 ? L.T($"   · grupa {group}") : "")}", 14, bold: true);
                    title.Margin = new Thickness(0, 6, 0, 0);
                    _list.Children.Add(title); // układ: lista w ramce
                    foreach (var item in items) AddRow(item, indent: 32, showHost: false);
                }
            }
            else
                foreach (var item in section) AddRow(item, indent: 0, showHost: true);
        }

        var lines = new List<string>();
        if (scan.Items.Count > 0) lines.Add(L.T($"Zapisane: {SavedPasswords.CountText(scan.Items.Count)}."));
        if (scan.SystemError != null)
            _note.Warn(string.Join(" ", lines.Append(L.T($"Menedżer poświadczeń: nie wszystko udało się sprawdzić. Kliknij „Odśwież”. ({SystemMessages.Explain(scan.SystemError)})"))));
        else
        {
            if (scan.SystemChecked && !scan.SystemListed)
                lines.Add(L.T("Menedżer poświadczeń nie podał listy wpisów - wpisy bez hosta mogą się nie pokazać."));
            _note.Info(string.Join(" ", lines));
        }
        UpdateButtons();
    }

    void AddRow(SavedPassword item, double indent, bool showHost)
    {
        var title = Pieces.Line(showHost ? item.HostName + (item.Group.Length > 0 ? L.T($"   (grupa {item.Group})") : "") : item.KindName, 14, bold: showHost);
        var parts = new List<string>();
        if (showHost) parts.Add(item.KindName);
        if (SavedPasswords.AddressOf(item) is { } address) parts.Add(address);
        else if (item.User.Length > 0) parts.Add(L.T($"użytkownik {item.User}"));
        parts.Add(item.LocationName);
        var sub = Pieces.Line(string.Join("   ·   ", parts), 12, muted: true);
        var box = new CheckBox
        {
            Content = new StackPanel { Children = { title, sub } },
            Margin = new Thickness(indent, 2, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = L.T($"Wpis: {item.Target}"),
        };
        box.Checked += (_, _) => UpdateButtons();
        box.Unchecked += (_, _) => UpdateButtons();
        _rows.Add((box, item));
        _list.Children.Add(box); // układ: lista w ramce
    }

    void UpdateButtons()
    {
        int n = _rows.Count(r => r.Box.IsChecked == true);
        Pieces.Enable(_forget, n > 0, _rows.Count == 0 ? L.T("Nie ma haseł do zapomnienia.") : L.T("Najpierw zaznacz hasła na liście."));
        Pieces.Enable(_all, _rows.Count > 1, L.T("Działa, gdy na liście są co najmniej dwa hasła."));
        _forget.Content = n > 1 ? L.T($"Zapomnij zaznaczone ({n})…") : L.T("Zapomnij zaznaczone…");
    }

    async Task ForgetSelectedAsync()
    {
        var items = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Item).ToList();
        if (items.Count == 0) return;
        if (!Pieces.Confirm(this, Title, SavedPasswords.ConfirmText(items), L.T("Zapomnij"), L.T("Anuluj"), danger: true)) return;
        if (Hosts.IsLocked && items.Any(i => i.Location == SecretLocation.Vault) && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;

        // RDP przez HostLaunch.ForgetRdpPassword: usuwa też poświadczenie TERMSRV/host, z którego korzysta mstsc.
        var rdp = new Dictionary<string, (HostEntry Host, HostMethod Method)>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in items.Where(i => i.Kind == SavedPasswordKind.Rdp && i.HostId != null))
        {
            var h = Hosts.Database.Hosts.FirstOrDefault(x => x.Id == i.HostId);
            var m = h?.Methods.FirstOrDefault(x => x.Id == i.MethodId);
            if (h != null && m != null) rdp[i.Target] = (h, m);
        }
        var system = HostsVaultUi.Vault?.System;
        SavedPasswordForget result;
        _body.IsEnabled = false;
        Cursor = Cursors.Wait;
        try
        {
            result = await Task.Run(() => SavedPasswords.Forget(Hosts, system, items, i =>
            {
                if (rdp.TryGetValue(i.Target, out var hm)) HostLaunch.ForgetRdpPassword(hm.Host, hm.Method);
            }));
        }
        catch (Exception ex)
        {
            Cursor = null;
            _body.IsEnabled = true;
            if (ChoiceDialog.Retry(this, Title, L.T("Nie udało się zapomnieć haseł. Sprawdź, czy Menedżer poświadczeń Windows działa, i spróbuj ponownie.") + "\n\n" + ex.Message))
                await ForgetSelectedAsync();
            return;
        }
        finally
        {
            Cursor = null;
            _body.IsEnabled = true;
        }

        var busyNote = DisconnectUsing(result.RemovedTargets);
        if (result.Removed.Count > 0)
            App.Ops.Status(result.Removed.Count == 1 ? L.T("Zapomniano zapisane hasło") : L.T($"Zapomniano zapisane hasła: {result.Removed.Count}"));
        if (result.Failed.Count > 0)
            MessageBox.Show(this, L.T($"Nie udało się zapomnieć {result.Failed.Count} haseł:\n{string.Join("\n", result.Failed.Take(10).Select(f => $"• {f.Item.Describe()}: {SystemMessages.Explain(f.Error)}"))}") + "\n\n" + L.T("Sprawdź, czy Menedżer poświadczeń Windows działa, zaznacz je na liście i zapomnij jeszcze raz.") + busyNote, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else if (busyNote.Length > 0)
            MessageBox.Show(this, busyNote.Trim(), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        await RefreshAsync();
    }

    /// <summary>
    /// Rozłącza połączenia, które biorą hasło spod zapomnianych celów (SSH.NET i pula FTP trzymają je w pamięci, dopóki
    /// sesja żyje). Połączenia z trwającym kopiowaniem zostają do jego końca - zwraca o nich uwagę albo pusty tekst.
    /// </summary>
    static string DisconnectUsing(HashSet<string> targets)
    {
        if (targets.Count == 0) return "";
        var all = (Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()).Concat(Hosts.Connections);
        var inUse = SavedPasswords.ConnectionsUsing(all, targets);
        var busy = inUse.Where(Remote.IsBusy).ToList();
        var close = inUse.Where(c => !busy.Contains(c)).ToList();
        if (close.Count > 0)
            _ = Task.Run(() =>
            {
                foreach (var c in close)
                {
                    try { Remote.Disconnect(c); } catch { }
                }
            });
        return busy.Count == 0 ? ""
            : "\n\n" + L.T($"Połączenia z trwającym kopiowaniem zostają do jego końca ({string.Join(", ", busy.Select(c => c.DisplayName))}) - potem rozłącz je w menu hosta, żeby program zapomniał hasło także w pamięci.");
    }
}
