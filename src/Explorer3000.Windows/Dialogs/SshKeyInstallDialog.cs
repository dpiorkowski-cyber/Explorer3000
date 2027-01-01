using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Loguj się kluczem”: tabela serwerów w grupach z tym, jak logują się teraz, i jeden główny przycisk, czyli następny krok:
/// najpierw „Wgraj klucz na 3 serwery”, a po wgraniu w tym samym miejscu „Przełącz 3 serwery na klucz”.
/// Rzadsze czynności są w „Więcej”. Logika w Core: <see cref="SshKeyPicker"/>, <see cref="SshKeySteps"/>, <see cref="SshKeyBatch"/>.
/// Linux: <c>SshKeyInstallWindow</c>.
/// </summary>
public sealed class SshKeyInstallDialog : DialogBase
{
    static readonly double[] Widths = [0, 190, 130, 140]; // pierwsza kolumna bierze resztę
    const double Tab = 28;

    readonly SshKeyInfo _key;
    readonly string? _editedHostId;
    readonly SshKeySteps _steps;
    readonly Wpf.Ui.Controls.TextBox _search = new()
    {
        PlaceholderText = L.T("Szukaj serwera…"), ClearButtonEnabled = true,
        ToolTip = L.T("Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)"),
    };
    readonly StackPanel _rows = new() { Margin = new Thickness(0, 4, 0, 4) };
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
    public SshKeyInstallDialog(SshKeyInfo key, string? preselectHostId, string? editedHostId) : base(L.T($"Loguj się kluczem „{key.Name}”"), 780)
    {
        _key = key;
        _editedHostId = editedHostId;
        _steps = new SshKeySteps(new SshKeyPicker(App.Hosts.Database), key.Path);
        if (preselectHostId != null) _steps.Picker.Set(preselectHostId, true);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Status.Clear(); // postęp i wynik wgrywania

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        _search.TextChanged += (_, _) => Rebuild();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _search.Text.Length == 0) return;
            e.Handled = true; // Esc czyści szukanie, a dopiero przy pustym zamyka okno
            _search.Text = "";
        };
        _more = new Button { Content = L.T("Więcej ▾"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
        _more.Click += (_, _) => OpenMore();
        var help = new HelpMark(L.T("Jak działa logowanie kluczem?"),
            L.T("Zamiast hasła serwer sprawdza klucz: plik, który masz tylko na tym komputerze. Żeby go rozpoznał, musi dostać jego publiczną część. Prywatna nigdzie nie jest wysyłana.") + "\n\n" +
            L.T("Krok 1: program loguje się na serwery po kolei, tak jak dotąd, i dopisuje klucz do pliku ~/.ssh/authorized_keys. O hasło pyta przy każdym serwerze osobno, ale możesz użyć tego samego dla pozostałych.") + "\n\n" +
            L.T("Krok 2: program zaczyna logować się tym kluczem, a zapamiętane hasła do tych serwerów usuwa. Hasło na serwerze działa dalej.")) { Margin = new Thickness(6, 0, 0, 0) };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var right in new FrameworkElement[] { help, _more })
        {
            DockPanel.SetDock(right, Dock.Right);
            top.Children.Add(right);
        }
        top.Children.Add(_search);
        body.Children.Add(top);

        var head = Cells(L.T("Serwer"), L.T("Adres"), L.T("Logowanie teraz"), L.T("Klucz"));
        foreach (var cell in head.Children.OfType<TextBlock>()) cell.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        // Pasek przewijania ma miejsce od początku, więc kolumny nie zwężają się, gdy lista urośnie.
        head.Margin = new Thickness(12, 6, 12 + Pieces.BarRoom, 6);
        var line = new Border { Child = head, BorderThickness = new Thickness(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        DockPanel.SetDock(line, Dock.Top);
        var scroll = new ScrollViewer { Content = _rows, Height = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        body.Children.Add(Card(new DockPanel { Children = { line, new Grid { Children = { scroll, _empty } } } }, new Thickness(0)));

        _main = Steady.Captions(Button(SshKeySteps.UploadText(0), Next, primary: true), [.. new[] { 1, 2, 999 }.SelectMany(n => new[] { SshKeySteps.UploadText(n), SshKeySteps.SwitchText(n) }), L.T("Wgrywam klucz…")]);
        _main.IsDefault = false; // Enter w polu szukania nie może niczego wgrać
        Hint.Text = "";
        body.Children.Add(Buttons(_main, Cancel(L.T("Zamknij"))));
        SetBody(body);
        Closing += (_, e) =>
        {
            if (!Running) return;
            // Zamknięcie w trakcie: przerwij i zamknij, gdy bieżący serwer skończy.
            e.Cancel = true;
            _closeWhenDone = true;
            Stop();
        };
        Rebuild();
        Loaded += (_, _) => _search.Focus();
    }

    void OpenMore()
    {
        var cm = new ContextMenu { PlacementTarget = _more, Placement = PlacementMode.Bottom };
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
        cm.IsOpen = true;
    }

    // ---------------------------------------------------------- lista

    /// <summary>Wiersze grup i serwerów dla bieżącego filtra; zaznaczenie i wyniki są w <see cref="_steps"/>.</summary>
    void Rebuild()
    {
        _rows.Children.Clear(); // układ: wiersze przewijają się w polu o stałej wysokości
        _boxes.Clear();
        _resultText.Clear();
        var filter = _search.Text.Trim();
        bool filtering = filter.Length > 0;
        var tree = _steps.Picker.Tree(filter);
        if (tree.Total > 0) _empty.Hide();
        else if (_steps.Picker.Count > 0) _empty.Show(L.T("Żaden serwer nie pasuje do szukanego tekstu"), L.T("Wyczyść pole nad tabelą, żeby zobaczyć wszystkie."), Button(L.T("Wyczyść"), () => _search.Text = ""));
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

    DockPanel GroupRow(HostGroupNode g, int level, bool collapsed, bool filtering)
    {
        var box = Box(Pieces.Line($"{g.Name}  ({g.Total})", 13, bold: true), () => _steps.Picker.State(g), () => _steps.Picker.Toggle(g));
        box.ToolTip = g.Path;
        var name = collapsed ? L.T("Rozwiń") : L.T("Zwiń");
        var chevron = new Button
        {
            Content = collapsed ? "▸" : "▾", Width = 24, Height = 24, MinHeight = 0, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = !filtering, ToolTip = name,
        };
        AutomationProperties.SetName(chevron, $"{name}: {g.Name}");
        chevron.Click += (_, _) =>
        {
            if (!_collapsedGroups.Remove(g.Path)) _collapsedGroups.Add(g.Path);
            Rebuild();
        };
        return new DockPanel { Margin = new Thickness(6 + level * Tab, 1, 12 + Pieces.BarRoom, 1), Children = { chevron, box } };
    }

    Border HostRow(SshKeyTarget t, int level)
    {
        var id = t.HostId;
        void Flip() => _steps.Picker.Set(id, !_steps.Picker.IsSelected(id));
        var row = Cells(null, t.ShortAddress, t.Login, "");
        var box = Box(Pieces.Line(t.Host.DisplayName, 13), () => _steps.Picker.IsSelected(id), Flip);
        box.Margin = new Thickness(18 + level * Tab, 0, 8, 0); // pod nazwą swojej grupy
        row.Children.Insert(0, box); // układ: wiersz powstaje raz, kolumny mają stałą szerokość
        ((TextBlock)row.Children[1]).SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _resultText[id] = (TextBlock)row.Children[3];
        var line = new Border { Child = row, Background = Brushes.Transparent, Padding = new Thickness(12, 1, 12 + Pieces.BarRoom, 1), ToolTip = t.Details };
        // Cały wiersz jest do klikania, nie tylko nazwa.
        line.MouseLeftButtonUp += (_, e) =>
        {
            if (Running || e.Handled || box.IsMouseOver) return;
            Flip();
            RefreshChecks();
        };
        return line;
    }

    CheckBox Box(TextBlock content, Func<bool?> state, Action flip)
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
        var grid = new Grid();
        foreach (var w in Widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        for (int i = 0; i < texts.Length; i++)
        {
            if (texts[i] is not { } text) continue;
            var cell = Pieces.Line(text, 13);
            cell.VerticalAlignment = VerticalAlignment.Center;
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
        _steps.Picker.Set(_steps.Picker.Tree(_search.Text.Trim()), on);
        RefreshChecks();
    }

    void ShowResult(string hostId)
    {
        if (_steps.ResultOf(hostId) is not { } item || !_resultText.TryGetValue(hostId, out var t)) return;
        t.Text = item.StateText;
        t.ToolTip = item.Message == null ? null : SystemMessages.Explain(item.Message);
        if (item.Succeeded) t.Foreground = Look.Ok;
        else if (item.State == SshKeyInstallState.Failed) t.Foreground = Look.Error;
        else t.SetResourceReference(TextBlock.ForegroundProperty, item.State == SshKeyInstallState.Running ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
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
        _pk ??= SshKeysDialog.ReadPublicKey(this, _key);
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
        if (_closeWhenDone) Close();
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
        if (!Pieces.Confirm(this, L.T("Przełącz na klucz"), text, SshKeySteps.SwitchText(targets.Count))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var others = targets.Where(t => t.HostId != _editedHostId).ToList();
        if (others.Count > 0)
        {
            SshKeySwitchResult? r = null;
            if (!HostActions.Save(db => r = SshKeyBatch.SwitchToKey(db, others, _key.Path, HostKeys.Sharing(App.Config))) || r == null) return;
            foreach (var c in r.Changed) Remote.Disconnect(c); // nowe logowanie = nowa sesja
            foreach (var target in r.SecretTargets)
            {
                try { Remote.Secrets?.Delete(target); } catch { }
            }
            var done = L.T($"Program loguje się teraz kluczem „{_key.Name}” na {r.Hosts} {L.Pl(r.Hosts, "serwerze", "serwerach", "serwerach")}.");
            App.Ops.Status(done);
            Status.Ok(done);
        }
        if (edited != null)
        {
            EditedHostSwitched = true;
            DialogResult = true;
            return;
        }
        _steps.Reload(App.Hosts.Database); // kolumna „Logowanie teraz” pokazuje już klucz
        Rebuild();
    }
}
