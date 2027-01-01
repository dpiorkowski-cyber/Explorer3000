using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Klucze SSH: lista kluczy z ~/.ssh, nowy klucz (ssh-keygen), import pliku, eksport klucza publicznego,
/// instalacja klucza na wielu hostach (authorized_keys przez SFTP, okno <see cref="SshKeyInstallWindow"/>) i przełączenie
/// hostów na klucz. Hasła do kluczy program tylko przekazuje dalej - nie zapisuje ich na dysku.
/// </summary>
public sealed class SshKeysWindow : DialogWindow
{
    readonly ListBox _list = new() { Height = 424 }; // osiem kluczy naraz
    readonly ListMessage _empty = new(); // brak kluczy albo nieczytelny folder: w miejscu listy
    readonly List<Button> _needKey = new();
    readonly bool _pick;
    readonly string? _hostId;

    /// <summary>Wybrany klucz (tryb wyboru z okna połączenia).</summary>
    public string? SelectedKeyPath { get; private set; }

    static List<RemoteConnection> Connections => App.Hosts.Connections.Where(c => c.Protocol == RemoteProtocol.Sftp).ToList();

    /// <summary>Host, z którego otwarto okno (menu hosta, okno hosta); null = brak albo już go nie ma.</summary>
    HostEntry? ContextHost => _hostId == null || App.Hosts.IsLocked ? null : App.Hosts.Database.Hosts.FirstOrDefault(h => h.Id == _hostId);

    /// <param name="hostId">Host zaznaczony na starcie w oknie instalacji (menu hosta, okno hosta).</param>
    /// <param name="pick">Otwarte z okna hosta / połączenia: przycisk „Użyj tego klucza” zwraca wybrany plik.</param>
    /// <param name="selectPath">Klucz zaznaczony na starcie (np. ten z okna połączenia).</param>
    public SshKeysWindow(string? hostId, bool pick, string? selectPath = null) : base(L.T("Klucze SSH"), 720)
    {
        Status.Clear(); // wynik i błąd czynności na kluczu
        _pick = pick;
        _hostId = hostId;
        Body.Children.Add(Look.Text(L.T($"Klucze z folderu {SshKeys.Folder}. Klucz na serwerze zastępuje hasło: program loguje się sam."), 12, muted: true));
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, new Thickness(12, 5)) } });
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += (_, _) => { if (_pick && Selected != null) PickSelected(); };
        var listHost = new Grid();
        listHost.Children.Add(_list);
        listHost.Children.Add(_empty);
        Body.Children.Add(listHost);

        var keyButtons = new WrapPanel();
        var generate = Small(L.T("Nowy klucz…"), () => _ = GenerateAsync());
        keyButtons.Children.Add(generate);
        keyButtons.Children.Add(Small(L.T("Importuj…"), () => _ = ImportAsync()));
        keyButtons.Children.Add(Small(L.T("Kopiuj klucz publiczny"), () => _ = CopyPublicAsync(), needKey: true));
        keyButtons.Children.Add(Small(L.T("Usuń…"), () => _ = DeleteKeyAsync(), needKey: true));
        Button more = null!;
        more = Small(L.T("Więcej ▾"), () => OpenMore(more));
        keyButtons.Children.Add(more);
        Body.Children.Add(keyButtons);
        void CheckKeygen()
        {
            bool found = SshKeys.FindSshKeygen() != null;
            Pieces.Enable(generate, found, L.T("Brakuje programu ssh-keygen. Zainstaluj go przyciskiem na dole okna."));
            if (!found)
                Pieces.MissingPackage(Status, this, L.T("Nowego klucza nie da się utworzyć, bo brakuje programu ssh-keygen."), SystemPackages.OpenSshClient, () =>
                {
                    CheckKeygen();
                    Status.Ok(L.T("Zainstalowano. Możesz utworzyć klucz."));
                });
        }
        CheckKeygen();

        var install = AddButton(L.T("Wgraj klucz na serwery…"), () => _ = InstallAsync(), primary: !pick);
        ToolTip.SetTip(install, L.T("Wybierzesz serwery, na które program ma logować się tym kluczem zamiast hasłem."));
        _needKey.Add(install);
        if (pick) AddButton(L.T("Użyj tego klucza"), PickSelected, primary: true);
        AddButton(pick ? L.T("Anuluj") : L.T("Zamknij"), () => Close(!pick));
        Reload(selectPath ?? ContextHost?.KeyPath);
    }

    Button Small(string text, Action action, bool needKey = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4) };
        b.Click += (_, _) => action();
        if (needKey) _needKey.Add(b);
        return b;
    }

    SshKeyInfo? Selected => (_list.SelectedItem as Control)?.Tag as SshKeyInfo;

    /// <summary>Pliki SFTP hosta z okna, które logują się kluczem (dla „Przełącz na hasło konta”).</summary>
    List<RemoteConnection> ContextKeyConnections() => ContextHost is { } h
        ? HostEdit.FileMethods(h).Select(x => x.Connection).Where(c => c.Protocol == RemoteProtocol.Sftp && c.Auth == RemoteAuth.Key).ToList()
        : new();

    void UpdateButtons()
    {
        foreach (var b in _needKey) Pieces.Enable(b, Selected != null, L.T("Najpierw zaznacz klucz na liście."));
    }

    void OpenMore(Control anchor)
    {
        var cm = new ContextMenu();
        MenuItem Add(string text, Action run)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            cm.Items.Add(item);
            return item;
        }
        Pieces.Enable(Add(L.T("Zapisz klucz publiczny…"), () => _ = SavePublicAsync()), Selected != null, L.T("Najpierw zaznacz klucz na liście."));
        Add(L.T("Otwórz folder"), OpenFolder);
        if (!_pick && ContextHost is { } host)
        {
            cm.Items.Add(new Separator());
            var name = host.DisplayName.Length > 30 ? host.DisplayName[..29] + "…" : host.DisplayName;
            Pieces.Enable(Add(L.T($"Przełącz „{name}” na hasło konta…"), () => _ = SwitchToPasswordAsync()), ContextKeyConnections().Count > 0,
                L.T("Pliki tego hosta nie logują się kluczem, więc nie ma czego przełączać."));
        }
        cm.PlacementTarget = anchor;
        cm.Placement = PlacementMode.BottomEdgeAlignedLeft;
        cm.Open(anchor);
    }

    /// <summary>Pliki SFTP hosta logują się dalej hasłem konta zamiast kluczem (np. zapomniane hasło do klucza).</summary>
    async Task SwitchToPasswordAsync()
    {
        if (ContextHost is not { } h || ContextKeyConnections() is not { Count: > 0 } conns) return;
        var c = conns[0];
        if (!await Ask(L.T($"Host „{h.DisplayName}” (pliki SFTP) przestanie używać klucza {Path.GetFileName(c.KeyPath)} i będzie logować się hasłem konta {c.User}@{c.Host}.\n\n") +
                       L.T("Zapamiętane hasło do klucza zostanie usunięte z pęku kluczy. Sam plik klucza zostaje (terminal SSH dalej go używa).\n") +
                       L.T("O hasło konta program zapyta przy następnym połączeniu (serwer musi pozwalać na logowanie hasłem)."), L.T("Loguj hasłem"))) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        SshKeySwitchResult? r = null;
        if (!HostActions.Save(db => r = SshKeyBatch.SwitchToPassword(db, h.Id)) || r == null) return;
        foreach (var x in r.Changed) Remote.Disconnect(x);
        var targets = r.SecretTargets;
        _ = Task.Run(() =>
        {
            foreach (var t in targets)
            {
                try { Remote.Secrets?.Delete(t); } catch { }
            }
        });
        App.Ops.Status(L.T($"Host {h.DisplayName} loguje się teraz hasłem konta"));
        Status.Ok(L.T($"Host {h.DisplayName} loguje się teraz hasłem konta."));
        Reload(Selected?.Path);
    }

    void Reload(string? select = null)
    {
        List<SshKeyInfo> keys;
        string? problem = null;
        try { keys = SshKeys.List(); }
        catch (Exception ex)
        {
            keys = new();
            problem = SystemMessages.Explain(ex.Message);
        }
        var items = new List<Control>();
        Control? selected = null;
        foreach (var k in keys)
        {
            var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
            // Odcisk stoi obok nazwy, nie pod nią: dwie linie na klucz zamiast trzech.
            var item = new Grid { Tag = k, Margin = new Thickness(2, 2), ColumnDefinitions = new ColumnDefinitions("*,350"), RowDefinitions = new RowDefinitions("Auto,Auto") }; // odcisk ma zawsze 50 znaków
            var name = Steady.Line(Look.Text(k.Name, 14, bold: true));
            var fp = Steady.Line(Look.Text(k.Fingerprint, 11, muted: true));
            fp.FontFamily = new FontFamily("monospace");
            fp.VerticalAlignment = VerticalAlignment.Center;
            fp.Margin = new Thickness(12, 0, 0, 0);
            var info = Steady.Line(Look.Text($"{k.Type} · {(k.Encrypted ? L.T("z hasłem") : L.T("bez hasła"))}" + (k.Comment.Length > 0 ? $" · {k.Comment}" : "") +
                                        (used.Count > 0 ? L.T($" · używa: {string.Join(", ", used)}") : ""), 12, muted: true));
            Grid.SetColumn(fp, 1);
            Grid.SetRow(info, 1);
            Grid.SetColumnSpan(info, 2);
            item.Children.Add(name);
            item.Children.Add(fp);
            item.Children.Add(info);
            items.Add(item);
            if (select != null && SamePath(select, k.Path)) selected = item;
        }
        _list.ItemsSource = items;
        _list.SelectedItem = selected ?? items.FirstOrDefault();
        if (problem != null)
            _empty.Show(L.T("Nie udało się odczytać folderu .ssh"), L.T("Sprawdź, czy masz prawo do tego folderu.") + "\n" + problem,
                Look.Button(L.T("Spróbuj ponownie"), () => Reload(select)), Look.Button(L.T("Otwórz folder"), OpenFolder));
        else if (keys.Count == 0)
            _empty.Show(L.T("Brak kluczy"), L.T("Utwórz nowy („Nowy klucz…”) albo zaimportuj plik klucza („Importuj…”)."));
        else _empty.Hide();
        UpdateButtons();
    }

    static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);

    Task Warn(string text) => Dialogs.Info(this, Title ?? L.T("Klucze SSH"), text);
    Task<bool> Ask(string text, string yes, string? no = null) => Dialogs.Confirm(this, Title ?? L.T("Klucze SSH"), text, yes, no);

    void PickSelected()
    {
        if (Selected is not { } k) return;
        SelectedKeyPath = k.Path;
        Close(true);
    }

    // ---------------------------------------------------------- nowy, import, usuwanie

    async Task GenerateAsync()
    {
        var w = new DialogWindow(L.T("Nowy klucz SSH"), 520);
        w.Body.Children.Add(Look.Text(L.T($"Klucz ed25519 w {SshKeys.Folder}, tworzony systemowym ssh-keygen."), 12, muted: true));
        var name = new TextBox { Text = SshKeys.FreeName() };
        var comment = new TextBox { Text = SshKeys.DefaultComment };
        var pass = new TextBox { PasswordChar = '•' };
        var pass2 = new TextBox { PasswordChar = '•' };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        void Row(string label, Control c)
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
        }
        Row(L.T("Nazwa pliku"), name);
        Row(L.T("Komentarz"), comment);
        Row(L.T("Hasło (opcjonalne)"), pass);
        Row(L.T("Powtórz hasło"), pass2);
        w.Body.Children.Add(grid);
        w.Body.Children.Add(Look.Text(L.T("Hasło chroni klucz, gdyby ktoś skopiował plik. Program go nie zapisuje; przy połączeniu możesz je zapamiętać w pęku kluczy systemu."), 12, muted: true));
        var status = w.Status;
        bool ok = false;
        var create = w.AddButton(L.T("Utwórz"), () => { ok = true; w.Close(true); }, primary: true);
        // Powód stoi w oknie już w trakcie pisania, a przycisk jest szary.
        void Check()
        {
            var n = (name.Text ?? "").Trim();
            string? problem = !SshKeys.IsValidName(n) ? L.T("Wpisz nazwę pliku bez ukośników i bez końcówek .pub i .przed-importem.")
                : File.Exists(Path.Combine(SshKeys.Folder, n)) || File.Exists(Path.Combine(SshKeys.Folder, n + ".pub")) ? L.T("Taki plik już jest w folderze .ssh. Wpisz inną nazwę.")
                : (pass.Text ?? "") != (pass2.Text ?? "") ? L.T("Hasła się różnią. Wpisz to samo hasło w obu polach.")
                : null;
            if (problem == null) status.Clear();
            else status.Warn(problem);
            Pieces.Enable(create, problem == null, problem ?? "");
        }
        foreach (var box in new[] { name, pass, pass2 }) box.TextChanged += (_, _) => Check();
        Check();
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => name.Focus();
        await w.ShowDialog<bool>(this);
        if (!ok) return;
        await CreateAsync(name.Text!.Trim(), (comment.Text ?? "").Trim(), string.IsNullOrEmpty(pass.Text) ? null : pass.Text);
    }

    async Task CreateAsync(string name, string comment, string? passphrase)
    {
        Body.IsEnabled = false;
        Status.Info(L.T($"Tworzę klucz {name}…"));
        try
        {
            var path = await SshKeys.GenerateAsync(name, comment, passphrase);
            Reload(path);
            Status.Ok(L.T($"Utworzono klucz {name}. Żeby logować się nim na serwery, kliknij „Wgraj klucz na serwery…”."));
        }
        catch (Exception ex)
        {
            Status.Error(ex.Message, (L.T("Spróbuj ponownie"), () => _ = CreateAsync(name, comment, passphrase)));
        }
        finally
        {
            Body.IsEnabled = true;
        }
    }

    async Task ImportAsync()
    {
        var files = await StorageProvider.OpenAsync(new FilePickerOpenOptions { Title = L.T("Importuj klucz prywatny") });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } source) return;
        if (SshKeys.CheckPrivateKeyFile(source) is { } problem)
        {
            Status.Error(problem, (L.T("Wybierz inny plik…"), () => _ = ImportAsync()));
            return;
        }
        var name = SshKeys.ImportName(source);
        bool overwrite = false;
        while (SshKeys.Conflict(source, name) is { } taken)
        {
            var choice = await Dialogs.Choose(this, Title ?? L.T("Klucze SSH"),
                L.T($"W folderze .ssh jest już klucz „{name}”.\nZastąpienie zmieni plik {taken}. Poprzedni klucz zostanie obok jako kopia „.przed-importem”."),
                L.T("Inna nazwa…"), L.T("Zastąp"), L.T("Anuluj"));
            if (choice is not (0 or 1)) return;
            if (choice == 1)
            {
                overwrite = true;
                break;
            }
            var input = await Dialogs.Input(this, L.T("Importuj klucz"), L.T("Nazwa pliku klucza w folderze .ssh:"), SshKeys.FreeName(name), ok: L.T("Dalej"),
                check: text => NameRules.Any(text) ?? (SshKeys.IsValidName(text) ? null : L.T("Nazwa bez ukośników i bez końcówek .pub i .przed-importem.")));
            if (input == null) return;
            name = input.Trim();
        }
        try
        {
            var path = SshKeys.Import(source, name, overwrite, out var previous);
            Reload(path);
            await Dialogs.Info(this, Title ?? L.T("Klucze SSH"), L.T($"Zaimportowano klucz do {path}.\nUprawnienia pliku: 600 (tylko właściciel), tego wymaga OpenSSH.")
                + (previous == null ? "" : "\n\n" + L.T($"Poprzedni klucz został jako {previous}.")));
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się zaimportować klucza. Sprawdź, czy w folderze .ssh można zapisywać. {SystemMessages.Explain(ex.Message)}"),
                (L.T("Spróbuj ponownie"), () => _ = ImportAsync()));
        }
    }

    async Task DeleteKeyAsync()
    {
        if (Selected is not { } k) return;
        var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
        var text = L.T($"Usunąć klucz prywatny „{k.Name}”?\n{k.Path}") + (k.HasPublicFile ? L.T($"\n(razem z {k.Name}.pub)") : "") +
                   L.T("\n\nPliki trafią do kosza. Bez tego klucza nie zalogujesz się na serwery, które go używają.") +
                   (used.Count > 0 ? L.T($"\n\nUżywają go połączenia: {string.Join(", ", used)}.") : "");
        if (!await Ask(text, L.T("Usuń"), L.T("Anuluj"))) return;
        try
        {
            Trash.MoveToTrash(k.Path);
            if (File.Exists(k.Path + ".pub")) Trash.MoveToTrash(k.Path + ".pub");
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się usunąć klucza. Możesz go usunąć ręcznie w folderze .ssh. {SystemMessages.Explain(ex.Message)}"),
                (L.T("Otwórz folder"), OpenFolder));
        }
        Reload();
    }

    void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(SshKeys.Folder);
            Desktop.Open(SshKeys.Folder);
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się otworzyć folderu. Otwórz go ręcznie: {SshKeys.Folder}. {SystemMessages.Explain(ex.Message)}"));
        }
    }

    // ---------------------------------------------------------- klucz publiczny

    /// <summary>Klucz publiczny wybranego klucza; pyta o hasło, gdy bez niego nie da się go odczytać. Null = anulowano / błąd.</summary>
    Task<SshKeys.PublicKey?> PublicKeyOfAsync(SshKeyInfo k) => ReadPublicKeyAsync(this, k);

    async Task CopyPublicAsync()
    {
        if (Selected is not { } k || await PublicKeyOfAsync(k) is not { } pk) return;
        try
        {
            await Pieces.CopyAsync(this, pk.Line);
            App.Ops.Status(L.T($"Skopiowano klucz publiczny {k.Name} do schowka"));
            Status.Ok(L.T($"Skopiowano klucz publiczny {k.Name} do schowka."));
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się skopiować do schowka. Zapisz klucz do pliku. {SystemMessages.Explain(ex.Message)}"),
                (L.T("Zapisz klucz publiczny…"), () => _ = SavePublicAsync()));
        }
    }

    async Task SavePublicAsync()
    {
        if (Selected is not { } k || await PublicKeyOfAsync(k) is not { } pk) return;
        var file = await StorageProvider.SaveAsync(new FilePickerSaveOptions { Title = L.T("Zapisz klucz publiczny"), SuggestedFileName = k.Name + ".pub" });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            File.WriteAllText(path, pk.Line + "\n");
            App.Ops.Status(L.T($"Zapisano {path}"));
            Status.Ok(L.T($"Zapisano {path}"));
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się zapisać pliku. Wybierz folder, w którym możesz zapisywać. {SystemMessages.Explain(ex.Message)}"),
                (L.T("Spróbuj ponownie"), () => _ = SavePublicAsync()));
        }
    }

    // ---------------------------------------------------------- serwer

    /// <summary>Okno wyboru hostów i instalacji; z okna hosta wraca wybór klucza, gdy edytowany host przełączono na klucz.</summary>
    async Task InstallAsync()
    {
        if (Selected is not { } k) return;
        if (App.Hosts.IsLocked && !await HostsVaultUi.EnsureUnlockedAsync(this)) return;
        var w = new SshKeyInstallWindow(k, _hostId, _pick ? _hostId : null);
        await w.ShowDialog<bool>(this);
        if (_pick && w.EditedHostSwitched)
        {
            PickSelected();
            return;
        }
        Reload(k.Path);
    }

    /// <summary>Klucz publiczny klucza; pyta o hasło, gdy bez niego nie da się go odczytać. Null = anulowano / błąd.</summary>
    public static async Task<SshKeys.PublicKey?> ReadPublicKeyAsync(Window owner, SshKeyInfo k)
    {
        if (!SshKeys.PublicKeyNeedsPassphrase(k.Path))
        {
            while (true)
            {
                try { return SshKeys.ReadPublicKey(k.Path); }
                catch (Exception ex)
                {
                    if (!await Dialogs.Retry(owner, L.T("Klucze SSH"), L.T($"Nie udało się odczytać klucza publicznego {k.Name}. Sprawdź, czy plik klucza nie jest uszkodzony i czy możesz go czytać.") + "\n\n" + SystemMessages.Explain(ex.Message)))
                        return null;
                }
            }
        }
        // Złe hasło zostawia okno otwarte z komunikatem.
        var w = new DialogWindow(L.T("Hasło do klucza"), 460) { StatusLines = 3 };
        w.Body.Children.Add(Look.Text(L.T($"Klucz {k.Name} jest chroniony hasłem i nie ma pliku .pub. Podaj hasło, żeby odczytać klucz publiczny.")));
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        var status = w.Status;
        SshKeys.PublicKey? key = null;
        w.AddButton(L.T("Odczytaj klucz"), () =>
        {
            try
            {
                key = SshKeys.ReadPublicKey(k.Path, box.Text ?? "");
                w.Close(true);
            }
            catch (Exception ex)
            {
                status.Error(SystemMessages.Explain(ex.Message) + " " + L.T("Wpisz hasło jeszcze raz."));
                box.Text = "";
                box.Focus();
            }
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => box.Focus();
        await w.ShowDialog<bool>(owner);
        return key;
    }
}
