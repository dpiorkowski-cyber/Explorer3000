using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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
    readonly ListBox _list = new() { Height = 250 };
    readonly TextBlock _empty = Look.Text(L.T("Brak kluczy. Utwórz nowy albo zaimportuj plik klucza."), 13, muted: true);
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
        _pick = pick;
        _hostId = hostId;
        Body.Children.Add(Look.Text(L.T($"Klucze prywatne w {SshKeys.Folder}. Hasła do kluczy nie są zapisywane przez program; przy połączeniu możesz je zapamiętać w pęku kluczy systemu."), 12, muted: true));
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.DoubleTapped += (_, _) => { if (_pick && Selected != null) PickSelected(); };
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.IsHitTestVisible = false;
        var listHost = new Grid();
        listHost.Children.Add(_list);
        listHost.Children.Add(_empty);
        Body.Children.Add(listHost);

        var keyButtons = new WrapPanel();
        keyButtons.Children.Add(Small(L.T("Nowy klucz…"), () => _ = GenerateAsync()));
        keyButtons.Children.Add(Small(L.T("Importuj…"), () => _ = ImportAsync()));
        keyButtons.Children.Add(Small(L.T("Kopiuj klucz publiczny"), () => _ = CopyPublicAsync(), needKey: true));
        keyButtons.Children.Add(Small(L.T("Zapisz klucz publiczny…"), () => _ = SavePublicAsync(), needKey: true));
        keyButtons.Children.Add(Small(L.T("Usuń…"), () => _ = DeleteKeyAsync(), needKey: true));
        keyButtons.Children.Add(Small(L.T("Otwórz folder"), OpenFolder));
        Body.Children.Add(keyButtons);

        Body.Children.Add(Look.Text(L.T("Serwer"), 13, bold: true));
        var serverRow = new WrapPanel();
        var install = Small(L.T("Zainstaluj na serwerach…"), () => _ = InstallAsync(), needKey: true);
        ToolTip.SetTip(install, L.T("Wybór hostów (z szukaniem i grupami), instalacja po kolei, potem przełączenie udanych na logowanie tym kluczem"));
        serverRow.Children.Add(install);
        if (!pick && ContextHost is { } host)
        {
            _toPassword = Small(L.T($"Przełącz „{host.DisplayName}” na hasło konta…"), () => _ = SwitchToPasswordAsync());
            ToolTip.SetTip(_toPassword, L.T("Np. gdy nie pamiętasz hasła do klucza: pliki SFTP hosta przestają używać klucza i logują się hasłem konta."));
            serverRow.Children.Add(_toPassword);
        }
        Body.Children.Add(serverRow);
        Body.Children.Add(Look.Text(L.T("„Zainstaluj na serwerach” dopisuje klucz publiczny do ~/.ssh/authorized_keys (jak ssh-copy-id) na wybranych hostach, logując się obecnym sposobem. Tam też jest „Tylko przełącz zaznaczone na ten klucz” (bez instalacji)."),
            12, muted: true));

        if (pick)
        {
            AddButton(L.T("Użyj tego klucza"), PickSelected, primary: true);
            AddButton(L.T("Anuluj"), () => Close(false));
        }
        else
        {
            AddButton(L.T("Zamknij"), () => Close(true), primary: true);
        }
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
        foreach (var b in _needKey) b.IsEnabled = Selected != null;
        if (_toPassword != null) _toPassword.IsEnabled = ContextKeyConnections().Count > 0;
    }

    Button? _toPassword;

    /// <summary>Pliki SFTP hosta logują się dalej hasłem konta zamiast kluczem (np. zapomniane hasło do klucza).</summary>
    async Task SwitchToPasswordAsync()
    {
        if (ContextHost is not { } h || ContextKeyConnections() is not { Count: > 0 } conns) return;
        var c = conns[0];
        if (!await Ask(L.T($"Host „{h.DisplayName}” (pliki SFTP) przestanie używać klucza {Path.GetFileName(c.KeyPath)} i będzie logować się hasłem konta {c.User}@{c.Host}.\n\n") +
                       L.T("Zapamiętane hasło do klucza zostanie usunięte z pęku kluczy. Sam plik klucza zostaje (terminal SSH dalej go używa).\n") +
                       L.T("O hasło konta program zapyta przy następnym połączeniu (serwer musi pozwalać na logowanie hasłem)."))) return;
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
        Reload(Selected?.Path);
    }
    void Reload(string? select = null)
    {
        List<SshKeyInfo> keys;
        try { keys = SshKeys.List(); }
        catch (Exception ex)
        {
            keys = new();
            _ = Warn(L.T($"Nie udało się odczytać folderu .ssh:\n{ex.Message}"));
        }
        var items = new List<Control>();
        Control? selected = null;
        foreach (var k in keys)
        {
            var used = Connections.Where(c => c.Auth is RemoteAuth.Key or RemoteAuth.Auto && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
            var item = new StackPanel { Tag = k, Margin = new Thickness(2, 3) };
            item.Children.Add(Look.Text(k.Name, 14, bold: true));
            item.Children.Add(Look.Text($"{k.Type} · {(k.Encrypted ? L.T("z hasłem") : L.T("bez hasła"))}" + (k.Comment.Length > 0 ? $" · {k.Comment}" : "") +
                                        (used.Count > 0 ? L.T($" · używa: {string.Join(", ", used)}") : ""), 12, muted: true));
            var fp = Look.Text(k.Fingerprint, 11, muted: true);
            fp.FontFamily = new FontFamily("monospace");
            item.Children.Add(fp);
            items.Add(item);
            if (select != null && SamePath(select, k.Path)) selected = item;
        }
        _list.ItemsSource = items;
        _list.SelectedItem = selected ?? items.FirstOrDefault();
        _empty.IsVisible = keys.Count == 0;
        UpdateButtons();
    }

    static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);

    Task Warn(string text) => Dialogs.Info(this, Title ?? L.T("Klucze SSH"), text);
    Task<bool> Ask(string text, string? yes = null, string? no = null) => Dialogs.Confirm(this, Title ?? L.T("Klucze SSH"), text, yes ?? L.T("Tak"), no ?? L.T("Nie"));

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
        var error = new TextBlock { Foreground = Look.Error, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        w.Body.Children.Add(error);
        bool ok = false;
        w.AddButton(L.T("Utwórz"), () =>
        {
            var n = (name.Text ?? "").Trim();
            string? problem = !SshKeys.IsValidName(n) ? L.T("Nieprawidłowa nazwa pliku (bez ukośników i końcówek .pub, .przed-importem).")
                : File.Exists(Path.Combine(SshKeys.Folder, n)) || File.Exists(Path.Combine(SshKeys.Folder, n + ".pub")) ? L.T("Taki plik już jest w folderze .ssh.")
                : (pass.Text ?? "") != (pass2.Text ?? "") ? L.T("Hasła się różnią.")
                : null;
            if (problem != null)
            {
                error.Text = problem;
                error.IsVisible = true;
                return;
            }
            ok = true;
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => name.Focus();
        await w.ShowDialog<bool>(this);
        if (!ok) return;
        IsEnabled = false;
        try
        {
            var p = string.IsNullOrEmpty(pass.Text) ? null : pass.Text;
            var path = await SshKeys.GenerateAsync(name.Text!.Trim(), (comment.Text ?? "").Trim(), p);
            Reload(path);
        }
        catch (Exception ex)
        {
            await Warn(ex.Message);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    async Task ImportAsync()
    {
        var files = await StorageProvider.OpenAsync(new FilePickerOpenOptions { Title = L.T("Importuj klucz prywatny") });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } source) return;
        if (SshKeys.CheckPrivateKeyFile(source) is { } problem)
        {
            await Warn(problem);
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
            var input = await Dialogs.Input(this, L.T("Importuj klucz"), L.T("Nazwa pliku klucza w folderze .ssh:"), SshKeys.FreeName(name));
            if (input == null) return;
            name = input.Trim();
            if (!SshKeys.IsValidName(name))
            {
                await Warn(L.T("Nieprawidłowa nazwa pliku (bez ukośników i końcówek .pub, .przed-importem)."));
                name = SshKeys.ImportName(source);
            }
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
            await Warn(L.T($"Nie udało się zaimportować klucza:\n{ex.Message}"));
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
            await Warn(L.T($"Nie udało się usunąć klucza:\n{ex.Message}"));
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
            _ = Warn(ex.Message);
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
            if (GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(pk.Line);
            App.Ops.Status(L.T($"Skopiowano klucz publiczny {k.Name} do schowka"));
        }
        catch (Exception ex)
        {
            await Warn(L.T($"Nie udało się skopiować do schowka:\n{ex.Message}"));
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
        }
        catch (Exception ex)
        {
            await Warn(L.T($"Nie udało się zapisać pliku:\n{ex.Message}"));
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
        string? pass = null;
        if (SshKeys.PublicKeyNeedsPassphrase(k.Path))
        {
            var w = new DialogWindow(L.T("Hasło do klucza"), 460);
            w.Body.Children.Add(Look.Text(L.T($"Klucz {k.Name} jest chroniony hasłem i nie ma pliku .pub. Podaj hasło, żeby odczytać klucz publiczny.")));
            var box = new TextBox { PasswordChar = '•' };
            w.Body.Children.Add(box);
            bool ok = false;
            w.AddButton("OK", () => { ok = true; w.Close(true); }, primary: true);
            w.AddButton(L.T("Anuluj"), () => w.Close(false));
            w.Opened += (_, _) => box.Focus();
            await w.ShowDialog<bool>(owner);
            if (!ok) return null;
            pass = box.Text ?? "";
        }
        try
        {
            return SshKeys.ReadPublicKey(k.Path, pass);
        }
        catch (Exception ex)
        {
            await Dialogs.Info(owner, L.T("Klucze SSH"), L.T($"Nie udało się odczytać klucza publicznego:\n{ex.Message}"));
            return null;
        }
    }
}
