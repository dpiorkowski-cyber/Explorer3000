using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Baza hostów” → „Zapisane hasła…”: hasła zapamiętane przez program, pogrupowane po hoście z licznikiem, wpisy bez hosta
/// i zapominanie wielu naraz. Samych haseł okno nie pokazuje ani nie kopiuje (tylko do czego są i gdzie leżą).
/// </summary>
public sealed class SavedPasswordsWindow : DialogWindow
{
    readonly Border _frame = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6), BorderBrush = Look.Stroke };
    readonly StackPanel _list = new() { Spacing = 2 };
    readonly TextBlock _note = Look.Text("", 12, muted: true);
    readonly WrapPanel _actions = new();
    readonly List<(CheckBox Box, SavedPassword Item)> _rows = new();
    Button? _forget;
    int _generation;
    readonly Action _onChanged;

    static string SystemPlace => L.T("pęk kluczy (Secret Service)");
    static HostsStore Hosts => App.Hosts;

    public SavedPasswordsWindow() : base(L.T("Zapisane hasła"), 680)
    {
        Body.Children.Add(Look.Text(L.T("Hasła zapamiętane przez program: do którego hosta i sposobu połączenia należą i gdzie leżą. Samych haseł lista nie pokazuje ani nie kopiuje. Każdy sposób połączenia ma własny wpis (np. pliki SFTP na dwóch portach to dwa hasła)."), 12, muted: true));
        _frame.Child = new ScrollViewer { Content = _list, Height = 400 };
        Body.Children.Add(_frame);
        _note.MinHeight = 32;
        _actions.MinHeight = 36;
        Body.Children.Add(_note);
        Body.Children.Add(_actions);
        AddButton(L.T("Zamknij"), () => Close(true), primary: true);
        _onChanged = () => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = RefreshAsync());
        Hosts.Changed += _onChanged;
        Closed += (_, _) => Hosts.Changed -= _onChanged;
        Opened += (_, _) => _ = RefreshAsync();
    }

    static Button Small(string text, Action action, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4) };
        b.Click += (_, _) => action();
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>Lista zapisanych haseł (sprawdzanie magazynów w tle). Starsze odświeżenie, które skończy się później, jest pomijane.</summary>
    async Task RefreshAsync()
    {
        int generation = ++_generation;
        _list.Children.Clear();
        _rows.Clear();
        _actions.Children.Clear();
        _forget = null;
        if (Hosts.IsLocked)
        {
            _frame.IsVisible = false;
            _note.Text = L.T("Baza hostów jest zablokowana. Lista zapisanych haseł pokaże się po odblokowaniu.");
            _actions.Children.Add(Small(L.T("Odblokuj…"), () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
            return;
        }
        // Bez secret-tool program nie zapisuje haseł w pęku kluczy i nie umie ich z niego usunąć.
        bool tool = SecretToolStore.Available;
        if (!tool && !Hosts.IsEncrypted)
        {
            _frame.IsVisible = false;
            _note.Text = L.T($"Brak programu secret-tool, więc program nie zapamiętuje haseł w pęku kluczy i nie pokaże ich listy. Instalacja: {SystemPackages.Hint(SystemPackages.SecretTool)}");
            _actions.Children.Add(Small(L.T("Odśwież"), () => _ = RefreshAsync()));
            return;
        }
        _frame.IsVisible = true;
        _note.Text = L.T("Sprawdzanie zapisanych haseł…");
        var candidates = SavedPasswords.Candidates(Hosts.Database, App.Config.RemoteConnections.ToList());
        var system = tool ? HostsVaultUi.Vault?.System : null;
        SavedPasswordScan scan;
        try
        {
            scan = await Task.Run(() => SavedPasswords.Scan(candidates, Hosts, system, SystemPlace));
        }
        catch (Exception ex)
        {
            if (generation == _generation) _note.Text = L.T($"Nie udało się sprawdzić zapisanych haseł: {ex.Message}");
            return;
        }
        if (generation != _generation) return;
        if (Hosts.IsLocked)
        {
            _ = RefreshAsync(); // zablokowana w międzyczasie
            return;
        }
        Render(scan, tool);
    }

    void Render(SavedPasswordScan scan, bool tool)
    {
        _list.Children.Clear();
        _rows.Clear();
        if (scan.Items.Count == 0) _list.Children.Add(Look.Text(L.T("Brak zapisanych haseł."), 13, muted: true));
        else if (!scan.Items.Any(i => i.Section == SavedPasswordSection.Hosts))
            _list.Children.Add(Look.Text(L.T("Żaden host nie ma zapisanego hasła."), 13, muted: true));
        foreach (var section in scan.Items.GroupBy(i => i.Section))
        {
            var head = Look.Text(section.Key switch
            {
                SavedPasswordSection.Hosts => L.T("Hosty"),
                SavedPasswordSection.Backup => L.T("Kopie zapasowe bazy hostów"),
                _ => L.T("Bez hosta"),
            }, 14, bold: true);
            head.Margin = new Thickness(0, _list.Children.Count == 0 ? 2 : 12, 0, 2);
            _list.Children.Add(head);
            if (section.Key == SavedPasswordSection.Orphan)
                _list.Children.Add(Look.Text(L.T("Wpisy programu, których nie używa żaden host (host usunięty albo zmieniony adres, użytkownik lub port). Można je zapomnieć."), 12, muted: true));
            if (section.Key == SavedPasswordSection.Hosts)
            {
                // Host z licznikiem, pod nim jego hasła (wcięte).
                foreach (var (hostName, group, items) in SavedPasswords.ByHost(section))
                {
                    var title = Look.Text($"{hostName}   ({SavedPasswords.CountText(items.Count)}){(group.Length > 0 ? L.T($"   · grupa {group}") : "")}", 13, bold: true);
                    title.Margin = new Thickness(0, 6, 0, 0);
                    _list.Children.Add(title);
                    foreach (var item in items) AddRow(item, indent: 18, showHost: false);
                }
            }
            else
                foreach (var item in section) AddRow(item, indent: 0, showHost: true);
        }

        var lines = new List<string>();
        if (scan.Items.Count > 0) lines.Add(L.T($"Zapisane: {SavedPasswords.CountText(scan.Items.Count)}."));
        if (!tool) lines.Add(L.T($"Pęk kluczy nie został sprawdzony: brak programu secret-tool ({SystemPackages.Hint(SystemPackages.SecretTool)})."));
        else if (scan.SystemError != null) lines.Add(L.T($"Pęk kluczy: nie wszystko udało się sprawdzić ({scan.SystemError})."));
        else if (scan.SystemChecked && !scan.SystemListed)
            lines.Add(L.T("Pęk kluczy nie podał listy wpisów (usługa Secret Service przez D-Bus niedostępna) - wpisy bez hosta mogą się nie pokazać."));
        _note.Text = string.Join(" ", lines);

        _actions.Children.Clear();
        _forget = Small(L.T("Zapomnij zaznaczone…"), () => _ = ForgetSelectedAsync(), L.T("Usuwa zaznaczone hasła z magazynu i rozłącza połączenia, które ich używają"));
        _forget.IsEnabled = false;
        _actions.Children.Add(_forget);
        if (_rows.Count > 1)
            _actions.Children.Add(Small(L.T("Zaznacz wszystkie"), () =>
            {
                bool all = _rows.All(r => r.Box.IsChecked == true);
                foreach (var (b, _) in _rows) b.IsChecked = !all;
            }, L.T("Drugie kliknięcie odznacza wszystkie")));
        _actions.Children.Add(Small(L.T("Odśwież"), () => _ = RefreshAsync()));
    }

    void AddRow(SavedPassword item, double indent, bool showHost)
    {
        var title = Look.Text(showHost ? item.HostName + (item.Group.Length > 0 ? L.T($"   (grupa {item.Group})") : "") : item.KindName, 13, bold: showHost);
        var parts = new List<string>();
        if (showHost) parts.Add(item.KindName);
        if (SavedPasswords.AddressOf(item) is { } address) parts.Add(address);
        else if (item.User.Length > 0) parts.Add(L.T($"użytkownik {item.User}"));
        parts.Add(item.LocationName);
        var sub = Look.Text(string.Join("   ·   ", parts), 12, muted: true);
        var box = new CheckBox { Content = new StackPanel { Children = { title, sub } }, Margin = new Thickness(indent, 0, 0, 0) };
        ToolTip.SetTip(box, L.T($"Wpis: {item.Target}"));
        box.IsCheckedChanged += (_, _) => UpdateForgetButton();
        _rows.Add((box, item));
        _list.Children.Add(box);
    }

    void UpdateForgetButton()
    {
        if (_forget == null) return;
        int n = _rows.Count(r => r.Box.IsChecked == true);
        _forget.IsEnabled = n > 0;
        _forget.Content = n > 1 ? L.T($"Zapomnij zaznaczone ({n})…") : L.T("Zapomnij zaznaczone…");
    }

    async Task ForgetSelectedAsync()
    {
        var items = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Item).ToList();
        if (items.Count == 0) return;
        if (!await Dialogs.Confirm(this, Title ?? "", SavedPasswords.ConfirmText(items), L.T("Zapomnij"), L.T("Anuluj"))) return;
        if (Hosts.IsLocked && items.Any(i => i.Location == SecretLocation.Vault) && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var system = SecretToolStore.Available ? HostsVaultUi.Vault?.System : null;
        SavedPasswordForget result;
        Body.IsEnabled = false;
        Cursor = new Cursor(StandardCursorType.Wait);
        try
        {
            result = await Task.Run(() => SavedPasswords.Forget(Hosts, system, items));
        }
        catch (Exception ex)
        {
            await Dialogs.Info(this, Title ?? "", L.T($"Nie udało się zapomnieć haseł:\n{ex.Message}"));
            return;
        }
        finally
        {
            Cursor = null;
            Body.IsEnabled = true;
        }

        var busyNote = DisconnectUsing(result.RemovedTargets);
        if (result.Removed.Count > 0)
            App.Ops.Status(result.Removed.Count == 1 ? L.T("Zapomniano zapisane hasło") : L.T($"Zapomniano zapisane hasła: {result.Removed.Count}"));
        if (result.Failed.Count > 0)
            await Dialogs.Info(this, Title ?? "", L.T($"Nie udało się zapomnieć {result.Failed.Count} haseł:\n{string.Join("\n", result.Failed.Take(10).Select(f => $"• {f.Item.Describe()}: {f.Error}"))}") + busyNote);
        else if (busyNote.Length > 0)
            await Dialogs.Info(this, Title ?? "", busyNote.Trim());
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
