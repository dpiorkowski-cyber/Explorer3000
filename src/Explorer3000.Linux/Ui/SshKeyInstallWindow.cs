using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Zainstaluj na serwerach”: wybór hostów (szukanie jak w pasku, drzewo grup z polami wyboru), instalacja klucza
/// po kolei z wynikiem przy każdym hoście i przerwaniem, potem „Przełącz udane na logowanie tym kluczem”.
/// Także „Tylko przełącz zaznaczone na ten klucz” (bez instalacji). Logika w Core: <see cref="SshKeyPicker"/>, <see cref="SshKeyBatch"/>.
/// </summary>
public sealed class SshKeyInstallWindow : DialogWindow
{
    static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#3BAA5C"));
    static readonly IBrush Bad = Brushes.IndianRed;

    readonly SshKeyInfo _key;
    readonly string? _editedHostId;
    SshKeyPicker _picker;
    readonly TextBox _search = new() { PlaceholderText = L.T("Szukaj hosta…") };
    readonly StackPanel _rows = new() { Spacing = 2 };
    readonly List<(CheckBox Box, Func<bool?> State)> _boxes = new();
    readonly Dictionary<string, TextBlock> _resultText = new();
    readonly Dictionary<string, SshKeyInstallItem> _results = new();
    readonly HashSet<string> _hostKeysStored = new();
    readonly TextBlock _summary = Look.Text("", 12, muted: true);
    readonly Button _install;
    readonly Button _switchOnly;
    readonly Button _stop;
    readonly Button _switchDone;
    SshKeys.PublicKey? _pk;
    SshKeyBatch? _batch;
    CancellationTokenSource? _cts;
    bool _closeWhenDone;

    /// <summary>Okno otwarte z okna hosta: ten host przełączono na klucz - okno hosta dostaje go jako wybrany plik.</summary>
    public bool EditedHostSwitched { get; private set; }

    bool Running => _cts != null;

    /// <param name="preselectHostId">Host zaznaczony na starcie (menu hosta, okno hosta).</param>
    /// <param name="editedHostId">Host edytowany w otwartym oknie hosta: jego przełączenie wraca do tego okna zamiast do bazy.</param>
    public SshKeyInstallWindow(SshKeyInfo key, string? preselectHostId, string? editedHostId) : base(L.T("Zainstaluj klucz na serwerach"), 780)
    {
        _key = key;
        _editedHostId = editedHostId;
        _picker = new SshKeyPicker(App.Hosts.Database);
        if (preselectHostId != null) _picker.Set(preselectHostId, true);

        Body.Children.Add(Look.Text(L.T($"Klucz „{key.Name}” ({key.Type}) · {key.Fingerprint}"), 13, bold: true));
        Body.Children.Add(Look.Text(L.T("Klucz publiczny trafi do ~/.ssh/authorized_keys na zaznaczonych hostach (po kolei, logując się obecnym sposobem). Hosty z samym terminalem SSH: jednorazowe połączenie SFTP na porcie SSH. O hasło program pyta osobno dla każdego hosta."),
            12, muted: true));

        ToolTip.SetTip(_search, L.T("Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)"));
        _search.TextChanged += (_, _) => Rebuild();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || string.IsNullOrEmpty(_search.Text)) return;
            e.Handled = true; // Esc czyści szukanie, a dopiero przy pustym zamyka okno
            _search.Text = "";
        };
        Body.Children.Add(_search);
        Body.Children.Add(new Border
        {
            Child = new ScrollViewer { Content = _rows, Height = 340 },
            BorderBrush = Look.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 4),
        });

        var selection = new WrapPanel();
        selection.Children.Add(Small(L.T("Zaznacz widoczne"), () => SetVisible(true)));
        selection.Children.Add(Small(L.T("Odznacz widoczne"), () => SetVisible(false)));
        selection.Children.Add(Small(L.T("Rozwiń wszystkie"), () => ExpandAll(true)));
        selection.Children.Add(Small(L.T("Zwiń wszystkie"), () => ExpandAll(false)));
        _summary.Margin = new Thickness(6, 0, 0, 6);
        selection.Children.Add(_summary);
        Body.Children.Add(selection);

        var actions = new WrapPanel();
        _install = Small(L.T("Zainstaluj na zaznaczonych"), () => _ = InstallAsync());
        _install.Classes.Add("accent");
        actions.Children.Add(_install);
        _stop = Small(L.T("Przerwij"), Stop);
        _stop.IsVisible = false;
        ToolTip.SetTip(_stop, L.T("Bieżący host kończy się normalnie, pozostałe nie są instalowane"));
        actions.Children.Add(_stop);
        _switchDone = Small(L.T("Przełącz udane na logowanie tym kluczem"), () => _ = SwitchAsync(SucceededTargets(), afterInstall: true));
        ToolTip.SetTip(_switchDone, L.T("Aktywne po instalacji w tym oknie. Hosty z wynikiem „zainstalowano” albo „klucz już był”: klucz w hoście, pliki SFTP logują się kluczem, zapamiętane hasło konta usunięte"));
        ToolTip.SetShowOnDisabled(_switchDone, true); // wyszarzony też mówi, czemu
        _switchDone.IsEnabled = false;
        actions.Children.Add(_switchDone);
        _switchOnly = Small(L.T("Tylko przełącz zaznaczone na ten klucz"), () => _ = SwitchAsync(_picker.SelectedTargets(), afterInstall: false));
        ToolTip.SetTip(_switchOnly, L.T("Bez instalacji (klucz publiczny już jest na serwerach)"));
        actions.Children.Add(_switchOnly);
        Body.Children.Add(actions);

        AddButton(L.T("Zamknij"), () => Close(true));
        Closing += (_, e) =>
        {
            if (!Running) return;
            // Zamknięcie w trakcie: przerwij i zamknij, gdy bieżący host skończy.
            e.Cancel = true;
            _closeWhenDone = true;
            Stop();
        };
        Rebuild();
        Opened += (_, _) => _search.Focus();
    }

    static Button Small(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4) };
        b.Click += (_, _) => action();
        return b;
    }

    Task<bool> Ask(string text) => Dialogs.Confirm(this, Title ?? L.T("Klucze SSH"), text);

    // ---------------------------------------------------------- lista

    /// <summary>Wiersze grup i hostów dla bieżącego filtra; zaznaczenie i wyniki są w <see cref="_picker"/> i <see cref="_results"/>.</summary>
    void Rebuild()
    {
        _rows.Children.Clear();
        _boxes.Clear();
        _resultText.Clear();
        var filter = (_search.Text ?? "").Trim();
        bool filtering = filter.Length > 0;
        var tree = _picker.Tree(filter);
        if (tree.Total == 0)
            _rows.Children.Add(Look.Text(_picker.Count == 0 ? L.T("Brak hostów z plikami SFTP albo terminalem SSH.") : L.T("Brak hostów pasujących do wyszukiwania."), 12, muted: true));

        void AddNode(HostGroupNode node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = !filtering && _collapsedGroups.Contains(g.Path);
                var box = new CheckBox { Content = Look.Text($"{g.Name}  ({g.Total})", 13, bold: true) };
                ToolTip.SetTip(box, g.Path);
                var group = g;
                box.Click += (_, _) =>
                {
                    if (!Running) _picker.Toggle(group);
                    RefreshChecks();
                };
                _boxes.Add((box, () => _picker.State(group)));
                var path = g.Path;
                _rows.Children.Add(Line(level, !collapsed, () =>
                {
                    if (filtering) return;
                    if (!_collapsedGroups.Remove(path)) _collapsedGroups.Add(path);
                    Rebuild();
                }, box));
                if (!collapsed) AddNode(g, level + 1);
            }
            foreach (var h in node.Hosts) _rows.Children.Add(HostRow(h, level));
        }
        AddNode(tree, 0);
        foreach (var item in _results.Values) ShowResult(item);
        RefreshChecks();
    }

    Control HostRow(HostEntry h, int level)
    {
        var t = _picker.TargetOf(h.Id)!;
        // Cel (użytkownik@adres:port) w linii z nazwą, pod nią szczegóły logowania - zawsze widoczne (zwijane są tylko grupy).
        var details = L.T($"logowanie: {t.Login(_key.Path)} · {t.Via}");
        var text = new StackPanel();
        var address = Look.Text(t.Address, 12, muted: true);
        address.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        text.Children.Add(new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { Look.Text(h.DisplayName, 13, bold: true), address } });
        text.Children.Add(Look.Text(details, 12, muted: true));
        var result = Look.Text("", 12);
        result.IsVisible = false;
        text.Children.Add(result);
        _resultText[h.Id] = result;
        var box = new CheckBox { Content = text, VerticalContentAlignment = VerticalAlignment.Top };
        if (h.Notes.Length > 0) ToolTip.SetTip(box, h.Notes);
        box.Click += (_, _) =>
        {
            if (!Running) _picker.Set(h.Id, box.IsChecked == true);
            RefreshChecks();
        };
        _boxes.Add((box, () => _picker.IsSelected(h.Id)));
        return Line(level, null, null, box);
    }

    // Zwijanie (przy ~50 hostach): zwinięte grupy chowają zawartość. Przy szukaniu grupy są rozwinięte.
    readonly HashSet<string> _collapsedGroups = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Wiersz listy: strzałka zwijania (▾ / ▸; host bez strzałki, z odstępem) i pole wyboru, wcięte o poziom.</summary>
    static Control Line(int level, bool? open, Action? toggle, CheckBox box)
    {
        if (open is not bool expanded || toggle == null)
        {
            var plain = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(level * 20 + 18, 1, 0, 1) };
            plain.Children.Add(box);
            return plain;
        }
        var chevron = new Border
        {
            Child = Look.Text(expanded ? "▾" : "▸", 13, muted: true), Width = 16, Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 2, 0), Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(chevron, expanded ? L.T("Zwiń") : L.T("Rozwiń"));
        chevron.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            toggle();
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(level * 20, 1, 0, 1) };
        line.Children.Add(chevron);
        line.Children.Add(box);
        return line;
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
        Walk(_picker.Tree(""));
        Rebuild();
    }

    void RefreshChecks()
    {
        foreach (var (box, state) in _boxes)
        {
            box.IsChecked = state();
            box.IsEnabled = !Running;
        }
        int n = _picker.Selected.Count;
        _summary.Text = L.T($"Zaznaczono {n} z {_picker.Count}");
        _install.IsEnabled = !Running && n > 0;
        _switchOnly.IsEnabled = !Running && n > 0;
        _switchDone.IsEnabled = !Running && SucceededTargets().Count > 0;
        _search.IsEnabled = !Running;
    }

    void SetVisible(bool on)
    {
        if (Running) return;
        _picker.Set(_picker.Tree((_search.Text ?? "").Trim()), on);
        RefreshChecks();
    }

    void ShowResult(SshKeyInstallItem item)
    {
        if (!_resultText.TryGetValue(item.Target.HostId, out var t)) return;
        t.IsVisible = true;
        t.Text = item.StateText;
        t.Foreground = item.Succeeded ? Ok
            : item.State == SshKeyInstallState.Failed ? Bad
            : item.State == SshKeyInstallState.Running ? Look.Accent
            : Look.Muted;
    }

    List<SshKeyTarget> SucceededTargets() => _batch?.Items.Where(i => i.Succeeded).Select(i => i.Target).ToList() ?? new();

    // ---------------------------------------------------------- instalacja

    async Task InstallAsync()
    {
        var targets = _picker.SelectedTargets();
        if (Running || targets.Count == 0) return;
        _pk ??= await SshKeysWindow.ReadPublicKeyAsync(this, _key);
        if (_pk == null) return;
        if (!await Ask(L.T($"Dopisać klucz publiczny „{_key.Name}” do ~/.ssh/authorized_keys na {Hosts(targets.Count)}?\n\n") +
                       L.T("Hosty są obsługiwane po kolei. Każdy loguje się obecnym sposobem; o hasło program zapyta osobno dla każdego hosta (w oknie hasła możesz użyć tego samego hasła dla pozostałych - zostaje tylko w pamięci do końca instalacji)."))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;

        var batch = new SshKeyBatch(targets, _pk);
        _batch = batch;
        _results.Clear();
        foreach (var item in batch.Items) _results[item.Target.HostId] = item;
        foreach (var t in _resultText.Values) t.IsVisible = false;
        foreach (var item in batch.Items) ShowResult(item);
        var cts = new CancellationTokenSource();
        _cts = cts;
        _stop.IsEnabled = true;
        _stop.Content = L.T("Przerwij");
        _stop.IsVisible = true;
        RefreshChecks();
        var progress = new Progress<SshKeyInstallItem>(item =>
        {
            ShowResult(item);
            // Terminal SSH: klucz serwera, któremu użytkownik zaufał, zapisany w sposobie SSH hosta.
            if (item.HostKeyLearned && _hostKeysStored.Add(item.Target.HostId))
                HostActions.Save(db => SshKeyBatch.StoreHostKey(db, item.Target));
        });
        App.Ops.Status(L.T($"Instalowanie klucza {_key.Name} na {Hosts(targets.Count)}…"));
        try
        {
            await Task.Run(() => batch.RunAsync(progress, cts.Token));
        }
        finally
        {
            cts.Dispose();
            _cts = null;
            _stop.IsVisible = false;
        }
        foreach (var item in batch.Items) ShowResult(item);
        RefreshChecks();
        var added = batch.Items.Count(i => i.State == SshKeyInstallState.Added);
        var present = batch.Items.Count(i => i.State == SshKeyInstallState.AlreadyPresent);
        var failed = batch.Items.Count(i => i.State == SshKeyInstallState.Failed);
        var skipped = batch.Items.Count(i => i.State is SshKeyInstallState.Skipped or SshKeyInstallState.Cancelled);
        App.Ops.Status(L.T($"Klucz {_key.Name}: zainstalowano {added}, już był {present}, błędy {failed}, pominięto {skipped}"));
        if (_closeWhenDone) Close(true);
    }

    void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        _stop.IsEnabled = false;
        _stop.Content = L.T("Przerywanie…");
    }

    static string Hosts(int n) => n == 1 ? L.T("1 hoście") : L.T($"{n} hostach");

    // ---------------------------------------------------------- przełączenie na klucz

    async Task SwitchAsync(List<SshKeyTarget> targets, bool afterInstall)
    {
        if (Running || targets.Count == 0) return;
        var names = targets.Select(t => t.Host.DisplayName).ToList();
        var list = string.Join("\n", names.Take(15).Select(n => "• " + n)) + (names.Count > 15 ? L.T($"\n… i {names.Count - 15} innych") : "");
        var edited = targets.FirstOrDefault(t => t.HostId == _editedHostId);
        var text = (targets.Count == 1 ? L.T($"Host będzie logować się kluczem „{_key.Name}”:\n{list}\n\n") : L.T($"Hosty ({targets.Count}) będą logować się kluczem „{_key.Name}”:\n{list}\n\n")) +
                   L.T("Klucz trafi do hosta (terminal SSH), a pliki SFTP tego samego użytkownika przejdą na logowanie kluczem. ") +
                   L.T("Zapamiętane hasła kont tych połączeń zostaną usunięte (z pęku kluczy albo, przy haśle głównym, z bazy hostów).") +
                   (_key.Encrypted ? L.T("\nO hasło do klucza program zapyta przy połączeniu.") : "") +
                   (edited != null ? L.T($"\n\nHost „{edited.Host.DisplayName}” jest otwarty w oknie hosta: klucz trafi do tego okna - zapisz je, żeby zmiana weszła.") : "") +
                   (afterInstall ? "" : L.T("\n\nKlucz publiczny musi już być na tych serwerach (inaczej użyj „Zainstaluj na zaznaczonych”)."));
        if (!await Ask(text)) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var others = targets.Where(t => t.HostId != _editedHostId).ToList();
        if (others.Count > 0)
        {
            SshKeySwitchResult? r = null;
            if (!HostActions.Save(db => r = SshKeyBatch.SwitchToKey(db, others, _key.Path)) || r == null) return;
            foreach (var c in r.Changed) Remote.Disconnect(c); // nowe logowanie = nowa sesja
            var secretTargets = r.SecretTargets;
            _ = Task.Run(() =>
            {
                foreach (var target in secretTargets)
                {
                    try { Remote.Secrets?.Delete(target); } catch { }
                }
            });
            App.Ops.Status((r.Hosts == 1 ? L.T($"1 host loguje się teraz kluczem {_key.Name}") : L.T($"{r.Hosts} hostów loguje się teraz kluczem {_key.Name}")));
        }
        if (edited != null)
        {
            EditedHostSwitched = true;
            Close(true);
            return;
        }
        // Lista od nowa z bazy (nowy opis logowania); zaznaczenie i wyniki zostają.
        var fresh = new SshKeyPicker(App.Hosts.Database);
        foreach (var id in _picker.Selected) fresh.Set(id, true);
        _picker = fresh;
        Rebuild();
    }
}
