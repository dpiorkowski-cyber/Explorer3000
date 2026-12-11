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
/// instalacja klucza na serwerze (authorized_keys przez SFTP) i przypisanie klucza do połączenia.
/// Hasła do kluczy program tylko przekazuje dalej - nie zapisuje ich na dysku.
/// </summary>
public sealed class SshKeysWindow : DialogWindow
{
    readonly ListBox _list = new() { Height = 250 };
    readonly ComboBox _connections = new() { MinWidth = 220 };
    readonly TextBlock _empty = Look.Text("Brak kluczy. Utwórz nowy albo zaimportuj plik klucza.", 13, muted: true);
    readonly List<Button> _needKey = new();
    readonly List<Button> _needConnection = new();
    readonly bool _pick;
    List<RemoteConnection> _conns = new();

    /// <summary>Wybrany klucz (tryb wyboru z okna połączenia).</summary>
    public string? SelectedKeyPath { get; private set; }

    static List<RemoteConnection> Connections => App.Hosts.Connections.Where(c => c.Protocol == RemoteProtocol.Sftp).ToList();

    /// <param name="connection">Połączenie wybrane na starcie (instalacja klucza, „Użyj dla połączenia”).</param>
    /// <param name="pick">Otwarte z okna połączenia: przycisk „Użyj tego klucza” zwraca wybrany plik.</param>
    /// <param name="selectPath">Klucz zaznaczony na starcie (np. ten z okna połączenia).</param>
    public SshKeysWindow(RemoteConnection? connection, bool pick, string? selectPath = null) : base("Klucze SSH", 720)
    {
        _pick = pick;
        Body.Children.Add(Look.Text($"Klucze prywatne w {SshKeys.Folder}. Hasła do kluczy nie są zapisywane przez program; " +
                                    "przy połączeniu możesz je zapamiętać w pęku kluczy systemu.", 12, muted: true));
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
        keyButtons.Children.Add(Small("Nowy klucz…", () => _ = GenerateAsync()));
        keyButtons.Children.Add(Small("Importuj…", () => _ = ImportAsync()));
        keyButtons.Children.Add(Small("Kopiuj klucz publiczny", () => _ = CopyPublicAsync(), needKey: true));
        keyButtons.Children.Add(Small("Zapisz klucz publiczny…", () => _ = SavePublicAsync(), needKey: true));
        keyButtons.Children.Add(Small("Usuń…", () => _ = DeleteKeyAsync(), needKey: true));
        keyButtons.Children.Add(Small("Otwórz folder", OpenFolder));
        Body.Children.Add(keyButtons);

        Body.Children.Add(Look.Text("Serwer", 13, bold: true));
        var serverRow = new WrapPanel();
        var connLabel = Look.Text("Połączenie:", 13, muted: true);
        connLabel.VerticalAlignment = VerticalAlignment.Center;
        connLabel.Margin = new Thickness(0, 0, 8, 6);
        serverRow.Children.Add(connLabel);
        _conns = Connections;
        _connections.ItemsSource = _conns.Select(c => c.DisplayName).ToList();
        _connections.SelectedIndex = _conns.Count == 0 ? -1 : Math.Max(0, _conns.FindIndex(c => c.Id == connection?.Id));
        _connections.Margin = new Thickness(0, 0, 8, 6);
        _connections.SelectionChanged += (_, _) => UpdateButtons();
        serverRow.Children.Add(_connections);
        serverRow.Children.Add(Small("Zainstaluj na serwerze…", () => _ = InstallAsync(), needKey: true, needConnection: true));
        if (!pick) serverRow.Children.Add(Small("Użyj dla połączenia", () => _ = UseForConnectionAsync(), needKey: true, needConnection: true));
        if (!pick)
        {
            _toPassword = Small("Przełącz na hasło konta…", () => _ = SwitchToPasswordAsync());
            ToolTip.SetTip(_toPassword, "Np. gdy nie pamiętasz hasła do klucza: połączenie przestaje używać klucza i loguje się hasłem konta.");
            serverRow.Children.Add(_toPassword);
        }
        Body.Children.Add(serverRow);
        Body.Children.Add(Look.Text("„Zainstaluj na serwerze” dopisuje klucz publiczny do ~/.ssh/authorized_keys (jak ssh-copy-id), logując się obecnym sposobem połączenia.",
            12, muted: true));

        if (pick)
        {
            AddButton("Użyj tego klucza", PickSelected, primary: true);
            AddButton("Anuluj", () => Close(false));
        }
        else
        {
            AddButton("Zamknij", () => Close(true), primary: true);
        }
        Reload(selectPath ?? connection?.KeyPath);
    }

    Button Small(string text, Action action, bool needKey = false, bool needConnection = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4) };
        b.Click += (_, _) => action();
        if (needKey) _needKey.Add(b);
        if (needConnection) _needConnection.Add(b);
        return b;
    }

    SshKeyInfo? Selected => (_list.SelectedItem as Control)?.Tag as SshKeyInfo;
    RemoteConnection? SelectedConnection => _connections.SelectedIndex >= 0 && _connections.SelectedIndex < _conns.Count ? _conns[_connections.SelectedIndex] : null;

    void UpdateButtons()
    {
        foreach (var b in _needKey) b.IsEnabled = Selected != null;
        foreach (var b in _needConnection) b.IsEnabled = Selected != null && SelectedConnection != null;
        if (_toPassword != null) _toPassword.IsEnabled = SelectedConnection?.Auth == RemoteAuth.Key;
    }

    Button? _toPassword;

    /// <summary>Połączenie loguje się dalej hasłem konta zamiast kluczem (np. zapomniane hasło do klucza).</summary>
    async Task SwitchToPasswordAsync()
    {
        if (SelectedConnection is not { Auth: RemoteAuth.Key } c) return;
        if (!await Ask($"Połączenie „{c.DisplayName}” przestanie używać klucza {Path.GetFileName(c.KeyPath)} i będzie logować się hasłem konta {c.User}@{c.Host}.\n\n" +
                       "Zapamiętane hasło do klucza zostanie usunięte z pęku kluczy. Sam plik klucza zostaje.\n" +
                       "O hasło konta program zapyta przy następnym połączeniu (serwer musi pozwalać na logowanie hasłem).")) return;
        Remote.Disconnect(c);
        var target = c.CredentialTarget;
        _ = Task.Run(() => { try { Remote.Secrets?.Delete(target); } catch { } });
        c.Auth = RemoteAuth.Password;
        HostActions.Save();
        App.Ops.Status($"Połączenie {c.DisplayName} loguje się teraz hasłem konta");
        Reload(Selected?.Path);
    }

    void Reload(string? select = null)
    {
        List<SshKeyInfo> keys;
        try { keys = SshKeys.List(); }
        catch (Exception ex)
        {
            keys = new();
            _ = Warn("Nie udało się odczytać folderu .ssh:\n" + ex.Message);
        }
        var items = new List<Control>();
        Control? selected = null;
        foreach (var k in keys)
        {
            var used = Connections.Where(c => c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
            var item = new StackPanel { Tag = k, Margin = new Thickness(2, 3) };
            item.Children.Add(Look.Text(k.Name, 14, bold: true));
            item.Children.Add(Look.Text($"{k.Type} · {(k.Encrypted ? "z hasłem" : "bez hasła")}" + (k.Comment.Length > 0 ? $" · {k.Comment}" : "") +
                                        (used.Count > 0 ? $" · używa: {string.Join(", ", used)}" : ""), 12, muted: true));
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

    Task Warn(string text) => Dialogs.Info(this, Title ?? "Klucze SSH", text);
    Task<bool> Ask(string text, string yes = "Tak", string no = "Nie") => Dialogs.Confirm(this, Title ?? "Klucze SSH", text, yes, no);

    void PickSelected()
    {
        if (Selected is not { } k) return;
        SelectedKeyPath = k.Path;
        Close(true);
    }

    // ---------------------------------------------------------- nowy, import, usuwanie

    async Task GenerateAsync()
    {
        var w = new DialogWindow("Nowy klucz SSH", 520);
        w.Body.Children.Add(Look.Text($"Klucz ed25519 w {SshKeys.Folder}, tworzony systemowym ssh-keygen.", 12, muted: true));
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
        Row("Nazwa pliku", name);
        Row("Komentarz", comment);
        Row("Hasło (opcjonalne)", pass);
        Row("Powtórz hasło", pass2);
        w.Body.Children.Add(grid);
        w.Body.Children.Add(Look.Text("Hasło chroni klucz, gdyby ktoś skopiował plik. Program go nie zapisuje; przy połączeniu możesz je zapamiętać w pęku kluczy systemu.", 12, muted: true));
        var error = new TextBlock { Foreground = Brushes.IndianRed, IsVisible = false, TextWrapping = TextWrapping.Wrap };
        w.Body.Children.Add(error);
        bool ok = false;
        w.AddButton("Utwórz", () =>
        {
            var n = (name.Text ?? "").Trim();
            string? problem = !SshKeys.IsValidName(n) ? "Nieprawidłowa nazwa pliku (bez ukośników i końcówki .pub)."
                : File.Exists(Path.Combine(SshKeys.Folder, n)) || File.Exists(Path.Combine(SshKeys.Folder, n + ".pub")) ? "Taki plik już jest w folderze .ssh."
                : (pass.Text ?? "") != (pass2.Text ?? "") ? "Hasła się różnią."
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
        w.AddButton("Anuluj", () => w.Close(false));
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
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Importuj klucz prywatny" });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } source) return;
        if (SshKeys.CheckPrivateKeyFile(source) is { } problem)
        {
            await Warn(problem);
            return;
        }
        var name = Path.GetFileName(source);
        bool overwrite = false;
        while (File.Exists(Path.Combine(SshKeys.Folder, name)) && !SamePath(source, Path.Combine(SshKeys.Folder, name)))
        {
            var choice = await Dialogs.Choose(this, Title ?? "Klucze SSH",
                $"W folderze .ssh jest już klucz „{name}”.\nZastąpienie nadpisze plik {Path.Combine(SshKeys.Folder, name)}.",
                "Inna nazwa…", "Zastąp", "Anuluj");
            if (choice is not (0 or 1)) return;
            if (choice == 1)
            {
                overwrite = true;
                break;
            }
            var input = await Dialogs.Input(this, "Importuj klucz", "Nazwa pliku klucza w folderze .ssh:", SshKeys.FreeName(name));
            if (input == null) return;
            name = input.Trim();
            if (!SshKeys.IsValidName(name))
            {
                await Warn("Nieprawidłowa nazwa pliku (bez ukośników i końcówki .pub).");
                name = Path.GetFileName(source);
            }
        }
        try
        {
            var path = SshKeys.Import(source, name, overwrite);
            Reload(path);
            await Dialogs.Info(this, Title ?? "Klucze SSH", $"Zaimportowano klucz do {path}.\nUprawnienia pliku: 600 (tylko właściciel), tego wymaga OpenSSH.");
        }
        catch (Exception ex)
        {
            await Warn("Nie udało się zaimportować klucza:\n" + ex.Message);
        }
    }

    async Task DeleteKeyAsync()
    {
        if (Selected is not { } k) return;
        var used = Connections.Where(c => c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path)).Select(c => c.DisplayName).ToList();
        var text = $"Usunąć klucz prywatny „{k.Name}”?\n{k.Path}" + (k.HasPublicFile ? $"\n(razem z {k.Name}.pub)" : "") +
                   "\n\nPliki trafią do kosza. Bez tego klucza nie zalogujesz się na serwery, które go używają." +
                   (used.Count > 0 ? $"\n\nUżywają go połączenia: {string.Join(", ", used)}." : "");
        if (!await Ask(text, "Usuń", "Anuluj")) return;
        try
        {
            Trash.MoveToTrash(k.Path);
            if (File.Exists(k.Path + ".pub")) Trash.MoveToTrash(k.Path + ".pub");
        }
        catch (Exception ex)
        {
            await Warn("Nie udało się usunąć klucza:\n" + ex.Message);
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
    async Task<SshKeys.PublicKey?> PublicKeyOfAsync(SshKeyInfo k)
    {
        string? pass = null;
        if (SshKeys.PublicKeyNeedsPassphrase(k.Path))
        {
            var w = new DialogWindow("Hasło do klucza", 460);
            w.Body.Children.Add(Look.Text($"Klucz {k.Name} jest chroniony hasłem i nie ma pliku .pub. Podaj hasło, żeby odczytać klucz publiczny."));
            var box = new TextBox { PasswordChar = '•' };
            w.Body.Children.Add(box);
            bool ok = false;
            w.AddButton("OK", () => { ok = true; w.Close(true); }, primary: true);
            w.AddButton("Anuluj", () => w.Close(false));
            w.Opened += (_, _) => box.Focus();
            await w.ShowDialog<bool>(this);
            if (!ok) return null;
            pass = box.Text ?? "";
        }
        try
        {
            return SshKeys.ReadPublicKey(k.Path, pass);
        }
        catch (Exception ex)
        {
            await Warn("Nie udało się odczytać klucza publicznego:\n" + ex.Message);
            return null;
        }
    }

    async Task CopyPublicAsync()
    {
        if (Selected is not { } k || await PublicKeyOfAsync(k) is not { } pk) return;
        try
        {
            if (GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(pk.Line);
            App.Ops.Status($"Skopiowano klucz publiczny {k.Name} do schowka");
        }
        catch (Exception ex)
        {
            await Warn("Nie udało się skopiować do schowka:\n" + ex.Message);
        }
    }

    async Task SavePublicAsync()
    {
        if (Selected is not { } k || await PublicKeyOfAsync(k) is not { } pk) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Zapisz klucz publiczny", SuggestedFileName = k.Name + ".pub" });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            File.WriteAllText(path, pk.Line + "\n");
            App.Ops.Status("Zapisano " + path);
        }
        catch (Exception ex)
        {
            await Warn("Nie udało się zapisać pliku:\n" + ex.Message);
        }
    }

    // ---------------------------------------------------------- serwer

    async Task InstallAsync()
    {
        if (Selected is not { } k || SelectedConnection is not { } c || await PublicKeyOfAsync(k) is not { } pk) return;
        if (!await Ask($"Dopisać klucz publiczny „{k.Name}” ({k.Fingerprint}) do ~/.ssh/authorized_keys na {c.User}@{c.Host}?\n\n" +
                       "Połączenie zaloguje się obecnym sposobem (" + (c.Auth == RemoteAuth.Key ? $"klucz {Path.GetFileName(c.KeyPath)}" : "hasło") + ").")) return;
        IsEnabled = false;
        SshKeyInstallResult result;
        try
        {
            App.Ops.Status($"Instalowanie klucza na {c.Host}…");
            result = await SshKeys.InstallAsync(c, pk);
            App.Ops.Status("");
        }
        catch (OperationCanceledException)
        {
            App.Ops.Status("");
            return;
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            await Warn($"Nie udało się zainstalować klucza na {c.DisplayName}:\n{ex.Message}");
            return;
        }
        finally
        {
            IsEnabled = true;
        }
        var text = result == SshKeyInstallResult.Added
            ? $"Klucz „{k.Name}” dopisany do ~/.ssh/authorized_keys na {c.Host}."
            : $"Ten klucz już jest w ~/.ssh/authorized_keys na {c.Host} - nic nie dopisano.";
        if (c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path))
        {
            await Dialogs.Info(this, Title ?? "Klucze SSH", text);
            return;
        }
        // Otwarte z okna połączenia: wybór wraca do tego okna (zapisze go „Zapisz”).
        if (_pick)
        {
            if (await Ask(text + "\n\nUżyć tego klucza w edytowanym połączeniu?")) PickSelected();
            return;
        }
        if (await Ask(text + $"\n\nPrzełączyć połączenie „{c.DisplayName}” na logowanie tym kluczem?" + SwitchNote(c, k))) Use(c, k);
    }

    static string SwitchNote(RemoteConnection c, SshKeyInfo k) =>
        (k.Encrypted ? "\nO hasło do klucza program zapyta przy połączeniu." : "") +
        (c.Auth == RemoteAuth.Password ? "\nZapamiętane hasło do konta zostanie usunięte z pęku kluczy." : "");

    async Task UseForConnectionAsync()
    {
        if (Selected is not { } k || SelectedConnection is not { } c) return;
        if (c.Auth == RemoteAuth.Key && SamePath(c.KeyPath, k.Path))
        {
            await Dialogs.Info(this, Title ?? "Klucze SSH", $"Połączenie „{c.DisplayName}” już używa tego klucza.");
            return;
        }
        if (!await Ask($"Połączenie „{c.DisplayName}” będzie logować się kluczem „{k.Name}”." + SwitchNote(c, k) +
                       "\n\nKlucz publiczny musi być na serwerze (przycisk „Zainstaluj na serwerze…”).")) return;
        Use(c, k);
    }

    void Use(RemoteConnection c, SshKeyInfo k)
    {
        bool hadPassword = c.Auth == RemoteAuth.Password;
        bool otherKey = c.Auth == RemoteAuth.Key && !SamePath(c.KeyPath, k.Path);
        Remote.Disconnect(c);
        c.Auth = RemoteAuth.Key;
        c.KeyPath = k.Path;
        // Hasło konta (albo hasło do poprzedniego klucza) w tym samym wpisie nie pasuje do nowego klucza.
        if (hadPassword || otherKey)
        {
            var target = c.CredentialTarget;
            _ = Task.Run(() => { try { Remote.Secrets?.Delete(target); } catch { } });
        }
        HostActions.Save(db => HostEdit.KeyChanged(db, c));
        App.Ops.Status($"Połączenie {c.DisplayName} loguje się teraz kluczem {k.Name}");
        Reload(k.Path);
    }
}
