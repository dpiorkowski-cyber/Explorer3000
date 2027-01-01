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
    readonly ListMessage _empty = new(); // pusto, sprawdzanie, zablokowana: w miejscu listy
    readonly Notice _note = new(3);
    readonly List<(CheckBox Box, SavedPassword Item)> _rows = new();
    readonly Button _forget, _all, _refresh;
    int _generation;
    readonly Action _onChanged;

    static string SystemPlace => L.T("pęk kluczy (Secret Service)");
    static HostsStore Hosts => App.Hosts;

    public SavedPasswordsWindow() : base(L.T("Zapisane hasła"), 680)
    {
        Body.Children.Add(Look.Text(L.T("Hasła zapamiętane przez program: do którego hosta i sposobu połączenia należą i gdzie leżą. Samych haseł lista nie pokazuje ani nie kopiuje. Każdy sposób połączenia ma własny wpis (np. pliki SFTP na dwóch portach to dwa hasła)."), 12, muted: true));
        _frame.Child = new Grid { Height = 400, Children = { new ScrollViewer { Content = _list }, _empty } };
        Body.Children.Add(_frame);
        Body.Children.Add(_note);
        _forget = Steady.Captions(Small(L.T("Zapomnij zaznaczone…"), () => _ = ForgetSelectedAsync(), L.T("Usuwa zaznaczone hasła z magazynu i rozłącza połączenia, które ich używają")),
            L.T("Zapomnij zaznaczone…"), L.T($"Zapomnij zaznaczone ({9999})…"));
        _all = Small(L.T("Zaznacz wszystkie"), () =>
        {
            bool all = _rows.All(r => r.Box.IsChecked == true);
            foreach (var (box, _) in _rows) box.IsChecked = !all;
        }, L.T("Drugie kliknięcie odznacza wszystkie"));
        _refresh = Small(L.T("Odśwież"), () => _ = RefreshAsync());
        Body.Children.Add(new WrapPanel { Children = { _forget, _all, _refresh } });
        AddButton(L.T("Zamknij"), () => Close(true), primary: true);
        UpdateButtons();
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
        Clear();
        if (Hosts.IsLocked)
        {
            _empty.Show(L.T("Baza hostów jest zablokowana"), L.T("Lista zapisanych haseł pokaże się po odblokowaniu."),
                Look.Button(L.T("Odblokuj…"), () => _ = HostsVaultUi.EnsureUnlockedAsync(this)));
            return;
        }
        // Bez secret-tool program nie zapisuje haseł w pęku kluczy i nie umie ich z niego usunąć.
        bool tool = SecretToolStore.Available;
        if (!tool && !Hosts.IsEncrypted)
        {
            _empty.Show(L.T("Nie da się pokazać listy haseł"), L.T("Program nie zapamiętuje haseł bez programu secret-tool."));
            MissingSecretTool(L.T("Brakuje programu secret-tool, więc haseł nie ma gdzie zapisać."));
            return;
        }
        _empty.Show(L.T("Sprawdzanie zapisanych haseł…"));
        var candidates = SavedPasswords.Candidates(Hosts.Database, App.Config.RemoteConnections.ToList());
        var system = tool ? HostsVaultUi.Vault?.System : null;
        SavedPasswordScan scan;
        try
        {
            scan = await Task.Run(() => SavedPasswords.Scan(candidates, Hosts, system, SystemPlace));
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            _empty.Show(L.T("Nie udało się sprawdzić zapisanych haseł"), L.T("Odblokuj pęk kluczy systemu i spróbuj ponownie."), // z przyciskiem, szczegóły pod listą
                Look.Button(L.T("Spróbuj ponownie"), () => _ = RefreshAsync()));
            _note.Error(ex.Message);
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

    void Clear()
    {
        _list.Children.Clear(); // układ: lista przewija się w ramce o stałej wysokości
        _rows.Clear();
        _note.Clear();
        _empty.Hide();
        UpdateButtons();
    }

    void MissingSecretTool(string text) =>
        Pieces.MissingPackage(_note, this, text, SystemPackages.SecretTool, () => _ = RefreshAsync());

    void Render(SavedPasswordScan scan, bool tool)
    {
        Clear();
        if (scan.Items.Count == 0 && scan.SystemError != null)
            _empty.Show(L.T("Nie udało się sprawdzić zapisanych haseł"), L.T("Szczegóły są pod listą."));
        else if (scan.Items.Count == 0)
            _empty.Show(L.T("Brak zapisanych haseł"), L.T("Hasło zapisze się, gdy przy łączeniu zaznaczysz „Zapamiętaj”."));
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
                    var title = Steady.Line(Look.Text($"{hostName}   ({SavedPasswords.CountText(items.Count)}){(group.Length > 0 ? L.T($"   · grupa {group}") : "")}", 13, bold: true));
                    title.Margin = new Thickness(0, 6, 0, 0);
                    _list.Children.Add(title);
                    foreach (var item in items) AddRow(item, indent: 32, showHost: false);
                }
            }
            else
                foreach (var item in section) AddRow(item, indent: 0, showHost: true);
        }

        var lines = new List<string>();
        if (scan.Items.Count > 0) lines.Add(L.T($"Zapisane: {SavedPasswords.CountText(scan.Items.Count)}."));
        if (!tool) MissingSecretTool(string.Join(" ", lines.Append(L.T("Pęku kluczy nie sprawdzono, bo brakuje programu secret-tool."))));
        else if (scan.SystemError != null)
            _note.Warn(string.Join(" ", lines.Append(L.T($"Pęk kluczy: nie wszystko udało się sprawdzić. Odblokuj go i kliknij „Odśwież”. ({SystemMessages.Explain(scan.SystemError)})"))));
        else
        {
            if (scan.SystemChecked && !scan.SystemListed)
                lines.Add(L.T("Pęk kluczy nie podał listy wpisów (usługa Secret Service przez D-Bus niedostępna) - wpisy bez hosta mogą się nie pokazać."));
            _note.Info(string.Join(" ", lines));
        }
        UpdateButtons();
    }

    void AddRow(SavedPassword item, double indent, bool showHost)
    {
        var title = Steady.Line(Look.Text(showHost ? item.HostName + (item.Group.Length > 0 ? L.T($"   (grupa {item.Group})") : "") : item.KindName, 13, bold: showHost));
        var parts = new List<string>();
        if (showHost) parts.Add(item.KindName);
        if (SavedPasswords.AddressOf(item) is { } address) parts.Add(address);
        else if (item.User.Length > 0) parts.Add(L.T($"użytkownik {item.User}"));
        parts.Add(item.LocationName);
        var sub = Steady.Line(Look.Text(string.Join("   ·   ", parts), 12, muted: true));
        var box = new CheckBox { Content = new StackPanel { Children = { title, sub } }, Margin = new Thickness(indent, 0, 0, 0), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        ToolTip.SetTip(box, L.T($"Wpis: {item.Target}"));
        box.IsCheckedChanged += (_, _) => UpdateButtons();
        _rows.Add((box, item));
        _list.Children.Add(box);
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
        if (!await Dialogs.Confirm(this, Title ?? "", SavedPasswords.ConfirmText(items), L.T("Zapomnij"), L.T("Anuluj"), danger: true)) return;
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
            Cursor = null;
            Body.IsEnabled = true;
            if (await Dialogs.Retry(this, Title ?? "", L.T("Nie udało się zapomnieć haseł. Odblokuj pęk kluczy systemu i spróbuj ponownie.") + "\n\n" + SystemMessages.Explain(ex.Message)))
                await ForgetSelectedAsync();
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
            await Dialogs.Info(this, Title ?? "", L.T($"Nie udało się zapomnieć {result.Failed.Count} haseł:\n{string.Join("\n", result.Failed.Take(10).Select(f => $"• {f.Item.Describe()}: {SystemMessages.Explain(f.Error)}"))}") + "\n\n" + L.T("Odblokuj pęk kluczy systemu, zaznacz je na liście i zapomnij jeszcze raz.") + busyNote);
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
