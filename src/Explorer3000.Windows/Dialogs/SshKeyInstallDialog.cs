using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using MessageBox = System.Windows.MessageBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Zainstaluj na serwerach”: wybór hostów (szukanie jak w pasku, drzewo grup z polami wyboru), instalacja klucza
/// po kolei z wynikiem przy każdym hoście i przerwaniem, potem „Przełącz udane na logowanie tym kluczem”.
/// Także „Tylko przełącz zaznaczone na ten klucz” (bez instalacji). Logika w Core: <see cref="SshKeyPicker"/>, <see cref="SshKeyBatch"/>.
/// </summary>
public sealed class SshKeyInstallDialog : DialogBase
{
    static readonly Brush Ok = new SolidColorBrush(Color.FromRgb(0x3B, 0xAA, 0x5C));
    static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xE0, 0x4F, 0x4F));

    readonly SshKeyInfo _key;
    readonly string? _editedHostId;
    SshKeyPicker _picker;
    readonly Wpf.Ui.Controls.TextBox _search = new()
    {
        PlaceholderText = L.T("Szukaj hosta…"), ClearButtonEnabled = true,
        ToolTip = L.T("Szukaj w nazwie, adresie, użytkowniku, grupie i notatkach (Esc czyści)"),
    };
    readonly StackPanel _rows = new();
    readonly List<(CheckBox Box, Func<bool?> State)> _boxes = new();
    readonly Dictionary<string, TextBlock> _resultText = new();
    readonly Dictionary<string, SshKeyInstallItem> _results = new();
    readonly HashSet<string> _hostKeysStored = new();
    // Zwijanie (przy ~50 hostach): zwinięte grupy chowają zawartość, host domyślnie pokazuje samą nazwę i wynik,
    // a szczegóły połączenia po rozwinięciu. Przy szukaniu grupy są rozwinięte.
    readonly HashSet<string> _collapsedGroups = new(StringComparer.CurrentCultureIgnoreCase);
    readonly TextBlock _summary;
    readonly Button _install;
    readonly Button _switchOnly;
    readonly Button _stop;
    readonly Button _switchDone;
    readonly Button _close;
    SshKeys.PublicKey? _pk;
    SshKeyBatch? _batch;
    CancellationTokenSource? _cts;
    bool _closeWhenDone;

    /// <summary>Okno otwarte z okna hosta: ten host przełączono na klucz - okno hosta dostaje go jako wybrany plik.</summary>
    public bool EditedHostSwitched { get; private set; }

    bool Running => _cts != null;

    /// <param name="preselectHostId">Host zaznaczony na starcie (menu hosta, okno hosta).</param>
    /// <param name="editedHostId">Host edytowany w otwartym oknie hosta: jego przełączenie wraca do tego okna zamiast do bazy.</param>
    public SshKeyInstallDialog(SshKeyInfo key, string? preselectHostId, string? editedHostId) : base(L.T("Zainstaluj klucz na serwerach"), 780)
    {
        _key = key;
        _editedHostId = editedHostId;
        _picker = new SshKeyPicker(App.Hosts.Database);
        if (preselectHostId != null) _picker.Set(preselectHostId, true);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var title = Label(L.T($"Klucz „{key.Name}” ({key.Type}) · {key.Fingerprint}"), size: 13);
        title.FontWeight = FontWeights.SemiBold;
        body.Children.Add(title);
        body.Children.Add(Label(L.T("Klucz publiczny trafi do ~/.ssh/authorized_keys na zaznaczonych hostach (po kolei, logując się obecnym sposobem). Hosty z samym terminalem SSH: jednorazowe połączenie SFTP na porcie SSH. O hasło program pyta osobno dla każdego hosta."),
            secondary: true, size: 12));

        _search.Margin = new Thickness(0, 10, 0, 6);
        _search.TextChanged += (_, _) => Rebuild();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _search.Text.Length == 0) return;
            e.Handled = true; // Esc czyści szukanie, a dopiero przy pustym zamyka okno
            _search.Text = "";
        };
        body.Children.Add(_search);
        var scroll = new ScrollViewer { Content = _rows, Height = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var frame = new Border { Child = scroll, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 4, 6, 4) };
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        body.Children.Add(frame);

        var selection = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        selection.Children.Add(Small(L.T("Zaznacz widoczne"), () => SetVisible(true)));
        selection.Children.Add(Small(L.T("Odznacz widoczne"), () => SetVisible(false)));
        selection.Children.Add(Small(L.T("Rozwiń wszystkie"), () => ExpandAll(true)));
        selection.Children.Add(Small(L.T("Zwiń wszystkie"), () => ExpandAll(false)));
        _summary = Label("", secondary: true, size: 12);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        _summary.Margin = new Thickness(6, 0, 0, 6);
        selection.Children.Add(_summary);
        body.Children.Add(selection);

        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        _install = new Wpf.Ui.Controls.Button
        {
            Content = L.T("Zainstaluj na zaznaczonych"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
            Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(12, 5, 12, 5),
        };
        _install.Click += (_, _) => _ = InstallAsync();
        actions.Children.Add(_install);
        _stop = Small(L.T("Przerwij"), Stop);
        _stop.Visibility = Visibility.Collapsed;
        _stop.ToolTip = L.T("Bieżący host kończy się normalnie, pozostałe nie są instalowane");
        actions.Children.Add(_stop);
        _switchDone = Small(L.T("Przełącz udane na logowanie tym kluczem"), () => _ = SwitchAsync(SucceededTargets(), afterInstall: true));
        _switchDone.ToolTip = L.T("Aktywne po instalacji w tym oknie. Hosty z wynikiem „zainstalowano” albo „klucz już był”: klucz w hoście, pliki SFTP logują się kluczem, zapamiętane hasło konta usunięte");
        ToolTipService.SetShowOnDisabled(_switchDone, true); // wyszarzony też mówi, czemu
        _switchDone.IsEnabled = false;
        actions.Children.Add(_switchDone);
        _switchOnly = Small(L.T("Tylko przełącz zaznaczone na ten klucz"), () => _ = SwitchAsync(_picker.SelectedTargets(), afterInstall: false));
        _switchOnly.ToolTip = L.T("Bez instalacji (klucz publiczny już jest na serwerach)");
        actions.Children.Add(_switchOnly);
        body.Children.Add(actions);

        _close = new Button { Content = L.T("Zamknij"), IsCancel = true, MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(_close);
        SetBody(body);
        Closing += OnClosing;
        Rebuild();
        Loaded += (_, _) => _search.Focus();
    }

    static Button Small(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4) };
        b.Click += (_, _) => action();
        return b;
    }

    void Warn(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    bool Ask(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    // ---------------------------------------------------------- lista

    /// <summary>Wiersze grup i hostów dla bieżącego filtra; zaznaczenie i wyniki są w <see cref="_picker"/> i <see cref="_results"/>.</summary>
    void Rebuild()
    {
        _rows.Children.Clear();
        _boxes.Clear();
        _resultText.Clear();
        var filter = _search.Text.Trim();
        var tree = _picker.Tree(filter);
        if (tree.Total == 0)
        {
            var hint = Label(_picker.Count == 0 ? L.T("Brak hostów z plikami SFTP albo terminalem SSH.") : L.T("Brak hostów pasujących do wyszukiwania."), secondary: true, size: 12);
            hint.Margin = new Thickness(4, 6, 4, 6);
            _rows.Children.Add(hint);
        }

        bool filtering = filter.Length > 0;
        void AddNode(HostGroupNode node, int level)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = !filtering && _collapsedGroups.Contains(g.Path);
                var name = Label($"{g.Name}  ({g.Total})", size: 13);
                name.FontWeight = FontWeights.SemiBold;
                var box = new CheckBox { Content = name, ToolTip = g.Path };
                var node1 = g;
                box.Click += (_, _) =>
                {
                    if (!Running) _picker.Toggle(node1);
                    RefreshChecks();
                };
                _boxes.Add((box, () => _picker.State(node1)));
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

    FrameworkElement HostRow(HostEntry h, int level)
    {
        var t = _picker.TargetOf(h.Id)!;
        var text = new StackPanel();
        // Cel (użytkownik@adres:port) zawsze w linii z nazwą; zwijane są tylko szczegóły logowania.
        var name = Label(h.DisplayName, size: 13);
        name.FontWeight = FontWeights.SemiBold;
        var address = Label(t.Address, secondary: true, size: 12);
        address.Margin = new Thickness(10, 0, 0, 0);
        address.VerticalAlignment = VerticalAlignment.Center;
        text.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { name, address } });
        var details = L.T($"logowanie: {t.Login(_key.Path)} · {t.Via}");
        text.Children.Add(Label(details, secondary: true, size: 12)); // zawsze widoczne - zwijane są tylko grupy
        var result = Label("", size: 12);
        result.Visibility = Visibility.Collapsed;
        text.Children.Add(result);
        _resultText[h.Id] = result;
        var box = new CheckBox { Content = text, VerticalContentAlignment = VerticalAlignment.Top, ToolTip = h.Notes.Length > 0 ? h.Notes : null };
        box.Click += (_, _) =>
        {
            if (!Running) _picker.Set(h.Id, box.IsChecked == true);
            RefreshChecks();
        };
        _boxes.Add((box, () => _picker.IsSelected(h.Id)));
        return Line(level, null, null, box);
    }

    /// <summary>Wiersz listy: strzałka zwijania (▾ / ▸; host bez strzałki, z odstępem) i pole wyboru, wcięte o poziom.</summary>
    FrameworkElement Line(int level, bool? expanded, Action? toggle, CheckBox box)
    {
        if (expanded is not bool open || toggle == null)
        {
            var plain = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(level * 20 + 18, 3, 0, 3) };
            plain.Children.Add(box);
            return plain;
        }
        var expandedNow = open;
        var chevron = new TextBlock
        {
            Text = expandedNow ? "▾" : "▸", Width = 16, TextAlignment = TextAlignment.Center, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 2, 0), Background = Brushes.Transparent,
            ToolTip = expandedNow ? L.T("Zwiń") : L.T("Rozwiń"),
        };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        chevron.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            toggle();
        };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(level * 20, 3, 0, 3) };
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
        _picker.Set(_picker.Tree(_search.Text.Trim()), on);
        RefreshChecks();
    }

    void ShowResult(SshKeyInstallItem item)
    {
        if (!_resultText.TryGetValue(item.Target.HostId, out var t)) return;
        t.Visibility = Visibility.Visible;
        t.Text = item.StateText;
        if (item.Succeeded) t.Foreground = Ok;
        else if (item.State == SshKeyInstallState.Failed) t.Foreground = Bad;
        else t.SetResourceReference(TextBlock.ForegroundProperty, item.State == SshKeyInstallState.Running ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
    }

    List<SshKeyTarget> SucceededTargets() => _batch?.Items.Where(i => i.Succeeded).Select(i => i.Target).ToList() ?? new();

    // ---------------------------------------------------------- instalacja

    async Task InstallAsync()
    {
        var targets = _picker.SelectedTargets();
        if (Running || targets.Count == 0) return;
        _pk ??= SshKeysDialog.ReadPublicKey(this, _key);
        if (_pk == null) return;
        if (!Ask(L.T($"Dopisać klucz publiczny „{_key.Name}” do ~/.ssh/authorized_keys na {Hosts(targets.Count)}?\n\n") +
                 L.T("Hosty są obsługiwane po kolei. Każdy loguje się obecnym sposobem; o hasło program zapyta osobno dla każdego hosta (w oknie hasła możesz użyć tego samego hasła dla pozostałych - zostaje tylko w pamięci do końca instalacji)."))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;

        var batch = new SshKeyBatch(targets, _pk);
        _batch = batch;
        _results.Clear();
        foreach (var item in batch.Items) _results[item.Target.HostId] = item;
        foreach (var t in _resultText.Values) t.Visibility = Visibility.Collapsed;
        foreach (var item in batch.Items) ShowResult(item);
        var cts = new CancellationTokenSource();
        _cts = cts;
        _stop.IsEnabled = true;
        _stop.Content = L.T("Przerwij");
        _stop.Visibility = Visibility.Visible;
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
            _stop.Visibility = Visibility.Collapsed;
        }
        foreach (var item in batch.Items) ShowResult(item);
        RefreshChecks();
        var added = batch.Items.Count(i => i.State == SshKeyInstallState.Added);
        var present = batch.Items.Count(i => i.State == SshKeyInstallState.AlreadyPresent);
        var failed = batch.Items.Count(i => i.State == SshKeyInstallState.Failed);
        var skipped = batch.Items.Count(i => i.State is SshKeyInstallState.Skipped or SshKeyInstallState.Cancelled);
        App.Ops.Status(L.T($"Klucz {_key.Name}: zainstalowano {added}, już był {present}, błędy {failed}, pominięto {skipped}"));
        if (_closeWhenDone) Close();
    }

    void Stop()
    {
        if (_cts == null) return;
        _cts.Cancel();
        _stop.IsEnabled = false;
        _stop.Content = L.T("Przerywanie…");
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!Running) return;
        // Zamknięcie w trakcie: przerwij i zamknij, gdy bieżący host skończy.
        e.Cancel = true;
        _closeWhenDone = true;
        Stop();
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
                   L.T("Zapamiętane hasła kont tych połączeń zostaną usunięte (z Menedżera poświadczeń albo, przy haśle głównym, z bazy hostów).") +
                   (_key.Encrypted ? L.T("\nO hasło do klucza program zapyta przy połączeniu.") : "") +
                   (edited != null ? L.T($"\n\nHost „{edited.Host.DisplayName}” jest otwarty w oknie hosta: klucz trafi do tego okna - zapisz je, żeby zmiana weszła.") : "") +
                   (afterInstall ? "" : L.T("\n\nKlucz publiczny musi już być na tych serwerach (inaczej użyj „Zainstaluj na zaznaczonych”)."));
        if (!Ask(text)) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var others = targets.Where(t => t.HostId != _editedHostId).ToList();
        if (others.Count > 0)
        {
            SshKeySwitchResult? r = null;
            if (!HostActions.Save(db => r = SshKeyBatch.SwitchToKey(db, others, _key.Path)) || r == null) return;
            foreach (var c in r.Changed) Remote.Disconnect(c); // nowe logowanie = nowa sesja
            foreach (var target in r.SecretTargets)
            {
                try { Remote.Secrets?.Delete(target); } catch { }
            }
            App.Ops.Status((r.Hosts == 1 ? L.T($"1 host loguje się teraz kluczem {_key.Name}") : L.T($"{r.Hosts} hostów loguje się teraz kluczem {_key.Name}")));
        }
        if (edited != null)
        {
            EditedHostSwitched = true;
            DialogResult = true;
            return;
        }
        // Lista od nowa z bazy (nowy opis logowania); zaznaczenie i wyniki zostają.
        var fresh = new SshKeyPicker(App.Hosts.Database);
        foreach (var id in _picker.Selected) fresh.Set(id, true);
        _picker = fresh;
        Rebuild();
    }
}
