using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Loguj się kluczem”: tabela serwerów w grupach z tym, jak logują się teraz, i jeden zielony przycisk, czyli następny krok:
/// najpierw „Wgraj klucz na 3 serwery”, a po wgraniu w tym samym miejscu „Przełącz 3 serwery na klucz”.
/// Rzadsze czynności są w „Więcej”. Logika w Core: <see cref="SshKeyPicker"/>, <see cref="SshKeySteps"/>, <see cref="SshKeyBatch"/>.
/// </summary>
public sealed class SshKeyInstallWindow : DialogWindow
{
    const string Columns = "*,190,130,140";
    const double Tab = 28;

    readonly SshKeyInfo _key;
    readonly string? _editedHostId;
    readonly SshKeySteps _steps;
    readonly TextBox _search = new() { PlaceholderText = L.T("Szukaj serwera…") };
    readonly StackPanel _rows = new() { Margin = new Thickness(0, 4) };
    readonly ListMessage _empty = new();
    readonly List<(CheckBox Box, Func<bool?> State)> _boxes = new();
    readonly Dictionary<string, TextBlock> _resultText = new();
    readonly HashSet<string> _hostKeysStored = new();
    readonly HashSet<string> _collapsedGroups = new(StringComparer.CurrentCultureIgnoreCase); // przy szukaniu grupy są rozwinięte
    readonly Button _more, _main;
    SshKeys.PublicKey? _pk;
    CancellationTokenSource? _cts;
    bool _closeWhenDone;

    /// <summary>Okno otwarte z okna hosta: ten host przełączono na klucz - okno hosta dostaje go jako wybrany plik.</summary>
    public bool EditedHostSwitched { get; private set; }

    bool Running => _cts != null;

    /// <param name="preselectHostId">Host zaznaczony na starcie (menu hosta, okno hosta).</param>
    /// <param name="editedHostId">Host edytowany w otwartym oknie hosta: jego przełączenie wraca do tego okna zamiast do bazy.</param>
    public SshKeyInstallWindow(SshKeyInfo key, string? preselectHostId, string? editedHostId) : base(L.T($"Loguj się kluczem „{key.Name}”"), 780)
    {
        Status.Clear(); // postęp i wynik wgrywania
        _key = key;
        _editedHostId = editedHostId;
        _steps = new SshKeySteps(new SshKeyPicker(App.Hosts.Database), key.Path);
        if (preselectHostId != null) _steps.Picker.Set(preselectHostId, true);

        ToolTip.SetTip(_search, L.T("Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)"));
        _search.TextChanged += (_, _) => Rebuild();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || string.IsNullOrEmpty(_search.Text)) return;
            e.Handled = true; // Esc czyści szukanie, a dopiero przy pustym zamyka okno
            _search.Text = "";
        };
        _more = new Button { Content = L.T("Więcej ▾"), Margin = new Thickness(6, 0, 0, 0) };
        _more.Click += (_, _) => OpenMore();
        var help = new HelpMark(L.T("Jak działa logowanie kluczem?"),
            L.T("Zamiast hasła serwer sprawdza klucz: plik, który masz tylko na tym komputerze. Żeby go rozpoznał, musi dostać jego publiczną część. Prywatna nigdzie nie jest wysyłana.") + "\n\n" +
            L.T("Krok 1: program loguje się na serwery po kolei, tak jak dotąd, i dopisuje klucz do pliku ~/.ssh/authorized_keys. O hasło pyta przy każdym serwerze osobno, ale możesz użyć tego samego dla pozostałych.") + "\n\n" +
            L.T("Krok 2: program zaczyna logować się tym kluczem, a zapamiętane hasła do tych serwerów usuwa. Hasło na serwerze działa dalej.")) { Margin = new Thickness(6, 0, 0, 0) };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { _search, _more, help } };
        Grid.SetColumn(_more, 1);
        Grid.SetColumn(help, 2);
        Body.Children.Add(top);

        var head = Cells(L.T("Serwer"), L.T("Adres"), L.T("Logowanie teraz"), L.T("Klucz"));
        foreach (var cell in head.Children.OfType<TextBlock>()) cell.Foreground = Look.Muted;
        head.Margin = new Thickness(12, 6);
        var line = new Border { Child = head, BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(line, Dock.Top);
        var scroll = new ScrollViewer { Content = _rows, Height = 400, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Body.Children.Add(new Border
        {
            Child = new DockPanel { Children = { line, new Panel { Children = { scroll, _empty } } } },
            Background = Look.Card, BorderBrush = Look.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
        });

        _main = Steady.Captions(AddButton(SshKeySteps.UploadText(0), Next), [.. new[] { 1, 2, 999 }.SelectMany(n => new[] { SshKeySteps.UploadText(n), SshKeySteps.SwitchText(n) }), L.T("Wgrywam klucz…")]);
        _main.Classes.Add("accent"); // bez IsDefault: Enter w polu szukania nie może niczego wgrać
        AddButton(L.T("Zamknij"), () => Close(true));
        Closing += (_, e) =>
        {
            if (!Running) return;
            // Zamknięcie w trakcie: przerwij i zamknij, gdy bieżący serwer skończy.
            e.Cancel = true;
            _closeWhenDone = true;
            Stop();
        };
        Rebuild();
        Opened += (_, _) => _search.Focus();
    }

    void OpenMore()
    {
        var cm = new ContextMenu();
        void Add(string text, Action run, bool on = true, string reason = "")
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            Pieces.Enable(item, on, reason);
            cm.Items.Add(item);
        }
        Add(L.T("Zaznacz widoczne"), () => SetVisible(true));
        Add(L.T("Odznacz widoczne"), () => SetVisible(false));
        cm.Items.Add(new Separator());
        Add(L.T("Rozwiń wszystkie"), () => ExpandAll(true));
        Add(L.T("Zwiń wszystkie"), () => ExpandAll(false));
        cm.Items.Add(new Separator());
        Add(L.T("Przełącz zaznaczone bez wgrywania klucza…"), () => _ = SwitchAsync(_steps.NotUsing, uploaded: false),
            _steps.NotUsing.Count > 0, L.T("Najpierw zaznacz serwery, które logują się jeszcze inaczej."));
        cm.PlacementTarget = _more;
        cm.Placement = PlacementMode.BottomEdgeAlignedRight;
        cm.Open(_more);
    }

    // ---------------------------------------------------------- lista

    /// <summary>Wiersze grup i serwerów dla bieżącego filtra; zaznaczenie i wyniki są w <see cref="_steps"/>.</summary>
    void Rebuild()
    {
        _rows.Children.Clear(); // układ: wiersze przewijają się w polu o stałej wysokości
        _boxes.Clear();
        _resultText.Clear();
        var filter = (_search.Text ?? "").Trim();
        bool filtering = filter.Length > 0;
        var tree = _steps.Picker.Tree(filter);
        if (tree.Total > 0) _empty.Hide();
        else if (_steps.Picker.Count > 0) _empty.Show(L.T("Żaden serwer nie pasuje do szukanego tekstu"), L.T("Wyczyść pole nad tabelą, żeby zobaczyć wszystkie."), Look.Button(L.T("Wyczyść"), () => _search.Text = ""));
        else _empty.Show(L.T("Nie ma jeszcze serwerów z SSH"), L.T("Dodaj serwer w sekcji „Hosty” w panelu bocznym. Musi mieć pliki SFTP albo terminal SSH."));

        void AddNode(HostGroupNode node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = !filtering && _collapsedGroups.Contains(g.Path);
                _rows.Children.Add(GroupRow(g, level, collapsed, filtering));
                if (!collapsed) AddNode(g, level + 1);
            }
            foreach (var h in node.Hosts) _rows.Children.Add(HostRow(_steps.Picker.TargetOf(h.Id)!, level));
        }
        AddNode(tree, 0);
        foreach (var id in _resultText.Keys) ShowResult(id);
        RefreshChecks();
    }

    Control GroupRow(HostGroupNode g, int level, bool collapsed, bool filtering)
    {
        var box = Box(Pieces.Line($"{g.Name}  ({g.Total})", 13, bold: true), () => _steps.Picker.State(g), () => _steps.Picker.Toggle(g));
        ToolTip.SetTip(box, g.Path);
        var chevron = new Button
        {
            Content = collapsed ? "▸" : "▾", Width = 24, Padding = default, MinHeight = 0, Height = 24, Background = Brushes.Transparent, BorderThickness = default,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Foreground = Look.Muted, IsEnabled = !filtering,
        };
        var name = collapsed ? L.T("Rozwiń") : L.T("Zwiń");
        ToolTip.SetTip(chevron, name);
        AutomationProperties.SetName(chevron, $"{name}: {g.Name}");
        chevron.Click += (_, _) =>
        {
            if (!_collapsedGroups.Remove(g.Path)) _collapsedGroups.Add(g.Path);
            Rebuild();
        };
        var row = new DockPanel { Margin = new Thickness(6 + level * Tab, 1, 12, 1), Children = { chevron, box } };
        return row;
    }

    Control HostRow(SshKeyTarget t, int level)
    {
        var id = t.HostId;
        void Flip() => _steps.Picker.Set(id, !_steps.Picker.IsSelected(id));
        var row = Cells(null, t.ShortAddress, t.Login, "");
        var box = Box(Pieces.Line(t.Host.DisplayName, 13), () => _steps.Picker.IsSelected(id), Flip);
        box.Margin = new Thickness(18 + level * Tab, 0, 8, 0); // pod nazwą swojej grupy
        row.Children.Insert(0, box); // układ: wiersz powstaje raz, kolumny mają stałą szerokość
        ((TextBlock)row.Children[1]).Foreground = Look.Muted;
        _resultText[id] = (TextBlock)row.Children[3];
        var line = new Border { Child = row, Background = Brushes.Transparent, Padding = new Thickness(12, 1) };
        ToolTip.SetTip(line, t.Details);
        // Cały wiersz jest do klikania, nie tylko nazwa.
        line.PointerReleased += (_, e) =>
        {
            if (Running || e.InitialPressMouseButton != MouseButton.Left || e.Handled || box.IsPointerOver) return;
            Flip();
            RefreshChecks();
        };
        return line;
    }

    CheckBox Box(Control content, Func<bool?> state, Action flip)
    {
        var box = new CheckBox { Content = content, MinHeight = 0, Height = 28, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
        box.Click += (_, _) =>
        {
            if (!Running) flip();
            RefreshChecks();
        };
        _boxes.Add((box, state));
        return box;
    }

    static Grid Cells(params string?[] texts)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns) };
        for (int i = 0; i < texts.Length; i++)
        {
            if (texts[i] is not { } text) continue;
            var cell = Pieces.Line(text, 13);
            if (i < texts.Length - 1) cell.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell); // układ: wiersz powstaje raz, kolumny mają stałą szerokość
        }
        return grid;
    }

    /// <summary>„Rozwiń wszystkie” / „Zwiń wszystkie”: wszystkie grupy naraz.</summary>
    void ExpandAll(bool on)
    {
        _collapsedGroups.Clear();
        void Walk(HostGroupNode n)
        {
            foreach (var g in n.Groups)
            {
                if (!on) _collapsedGroups.Add(g.Path);
                Walk(g);
            }
        }
        Walk(_steps.Picker.Tree(""));
        Rebuild();
    }

    void RefreshChecks()
    {
        foreach (var (box, state) in _boxes)
        {
            box.IsChecked = state();
            box.IsEnabled = !Running;
        }
        var busy = L.T("Trwa wgrywanie klucza. Poczekaj na koniec albo kliknij „Przerwij”.");
        int upload = _steps.ToUpload.Count, change = _steps.ToSwitch.Count;
        _main.Content = Running ? L.T("Wgrywam klucz…") : change > 0 ? SshKeySteps.SwitchText(change) : SshKeySteps.UploadText(upload);
        Pieces.Enable(_main, !Running && upload + change > 0, Running ? busy
            : _steps.Picker.Selected.Count == 0 ? L.T("Najpierw zaznacz serwery w tabeli.") : L.T("Zaznaczone serwery logują się już tym kluczem."));
        Hint.Text = _steps.Hint(_key.Encrypted); // układ: jeden wiersz, dłuższy tekst się skraca
        Pieces.Enable(_more, !Running, busy);
        Pieces.Enable(_search, !Running, busy);
    }

    void SetVisible(bool on)
    {
        _steps.Picker.Set(_steps.Picker.Tree((_search.Text ?? "").Trim()), on);
        RefreshChecks();
    }

    void ShowResult(string hostId)
    {
        if (_steps.ResultOf(hostId) is not { } item || !_resultText.TryGetValue(hostId, out var t)) return;
        t.Text = item.StateText;
        ToolTip.SetTip(t, item.Message == null ? null : SystemMessages.Explain(item.Message));
        t.Foreground = item.Succeeded ? Look.Ok : item.State switch
        {
            SshKeyInstallState.Failed => Look.Error,
            SshKeyInstallState.Running => Look.AccentText,
            _ => Look.Muted,
        };
    }

    void Next()
    {
        if (_steps.ToSwitch is { Count: > 0 } ready) _ = SwitchAsync(ready, uploaded: true);
        else _ = UploadAsync(_steps.ToUpload);
    }

    // ---------------------------------------------------------- krok 1

    async Task UploadAsync(List<SshKeyTarget> targets)
    {
        if (Running || targets.Count == 0) return;
        _pk ??= await SshKeysWindow.ReadPublicKeyAsync(this, _key);
        if (_pk == null) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;

        var batch = new SshKeyBatch(targets, _pk);
        _steps.Start(batch);
        foreach (var t in targets) ShowResult(t.HostId);
        var cts = new CancellationTokenSource();
        _cts = cts;
        RefreshChecks();
        var status = L.T($"Wgrywam klucz „{_key.Name}” na {targets.Count} {L.Pl(targets.Count, "serwer", "serwery", "serwerów")}…");
        App.Ops.Status(status);
        Status.Info(status + " " + L.T("Wynik widać w kolumnie „Klucz”."), (L.T("Przerwij"), Stop));
        var progress = new Progress<SshKeyInstallItem>(item =>
        {
            ShowResult(item.Target.HostId);
            // Terminal SSH: klucz serwera, któremu użytkownik zaufał, zapisany w sposobie SSH hosta.
            if (item.HostKeyLearned && _hostKeysStored.Add(item.Target.HostId))
                HostActions.Save(db => SshKeyBatch.StoreHostKey(db, item.Target));
        });
        try
        {
            await Task.Run(() => batch.RunAsync(progress, cts.Token));
        }
        finally
        {
            cts.Dispose();
            _cts = null;
        }
        foreach (var t in targets) ShowResult(t.HostId);
        RefreshChecks();
        ShowSummary(batch.Items);
        if (_closeWhenDone) Close(true);
    }

    void ShowSummary(IReadOnlyCollection<SshKeyInstallItem> items)
    {
        var (text, ok) = SshKeySteps.Summary(items);
        App.Ops.Status(text);
        if (ok) Status.Ok(text);
        else if (items.Any(i => i.State == SshKeyInstallState.Failed)) Status.Error(text, (L.T("Ponów nieudane"), () => _ = UploadAsync(_steps.Failed)));
        else Status.Warn(text, (L.T("Dokończ"), () => _ = UploadAsync(_steps.Failed)));
    }

    void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        Status.Info(_closeWhenDone ? L.T("Kończę bieżący serwer i zamykam okno…") : L.T("Kończę bieżący serwer, pozostałe zostaną pominięte…"));
    }

    // ---------------------------------------------------------- krok 2

    async Task SwitchAsync(List<SshKeyTarget> targets, bool uploaded)
    {
        if (Running || targets.Count == 0) return;
        var names = targets.Select(t => t.Host.DisplayName).ToList();
        var list = string.Join("\n", names.Take(15).Select(n => "• " + n)) + (names.Count > 15 ? L.T($"\n… i {names.Count - 15} innych") : "");
        var edited = targets.FirstOrDefault(t => t.HostId == _editedHostId);
        var text = L.T($"Program będzie logować się kluczem „{_key.Name}” na serwery:\n{list}\n\n") +
                   (targets.Any(t => t.Connection.Auth != RemoteAuth.Auto) ? L.T("Zapamiętane hasła do tych serwerów zostaną usunięte z tego komputera. Na serwerze działają dalej.") + "\n" : "") +
                   (_key.Encrypted ? L.T("O hasło do klucza program zapyta przy połączeniu.") : "") +
                   (edited != null ? "\n" + L.T($"Host „{edited.Host.DisplayName}” jest otwarty w oknie hosta: klucz trafi do tego okna. Zapisz je, żeby zmiana weszła.") : "") +
                   (uploaded ? "" : "\n" + L.T("Klucz musi już być na tych serwerach. Jeśli go tam nie ma, logowanie przestanie działać: wtedy najpierw wgraj klucz."));
        if (!await Dialogs.Confirm(this, L.T("Przełącz na klucz"), text, SshKeySteps.SwitchText(targets.Count))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var others = targets.Where(t => t.HostId != _editedHostId).ToList();
        if (others.Count > 0)
        {
            SshKeySwitchResult? r = null;
            if (!HostActions.Save(db => r = SshKeyBatch.SwitchToKey(db, others, _key.Path, HostKeys.Sharing(App.Config))) || r == null) return;
            foreach (var c in r.Changed) Remote.Disconnect(c); // nowe logowanie = nowa sesja
            var secretTargets = r.SecretTargets;
            _ = Task.Run(() =>
            {
                foreach (var target in secretTargets)
                {
                    try { Remote.Secrets?.Delete(target); } catch { }
                }
            });
            var done = L.T($"Program loguje się teraz kluczem „{_key.Name}” na {r.Hosts} {L.Pl(r.Hosts, "serwerze", "serwerach", "serwerach")}.");
            App.Ops.Status(done);
            Status.Ok(done);
        }
        if (edited != null)
        {
            EditedHostSwitched = true;
            Close(true);
            return;
        }
        _steps.Reload(App.Hosts.Database); // kolumna „Logowanie teraz” pokazuje już klucz
        Rebuild();
    }
}
