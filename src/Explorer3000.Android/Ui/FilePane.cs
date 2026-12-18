using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Android.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Panel plików na telefon. „Ten telefon”: nośniki i serwery (SFTP / FTP / FTPS / WebDAV i udziały SMB z bazy hostów). Dotknięcie: folder -
/// wejście, plik - otwarcie w innej aplikacji (z serwera najpierw pobrany do pamięci podręcznej). Długie dotknięcie:
/// zaznaczanie i pasek czynności (kopiuj / przenieś przez schowek programu, zmień nazwę, usuń, udostępnij).
/// Strzałka albo systemowe „Wstecz” - folder wyżej. Sortowanie jak na desktopie (<see cref="FileItem.Compare"/>).
/// </summary>
public sealed class FilePane : DockPanel
{
    // Znaczniki elementów „Ten telefon” (TypeName).
    const string VolumeKind = "e3k:volume", ServerKind = "e3k:server", AddServerKind = "e3k:add-server", SectionKind = "e3k:section",
        ShareKind = "e3k:share", SyncKind = "e3k:sync", BackupKind = "e3k:backup";

    static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x70, 0x63));

    /// <summary>Po operacji na plikach - odświeżenie wszystkich paneli (drugi mógł pokazywać ten sam folder).</summary>
    public static event Action? FilesChanged;

    public static void RaiseFilesChanged() => FilesChanged?.Invoke();

    readonly Button _up, _newFolder, _selectAll, _closeSelection;
    readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _path = new() { FontSize = 12, Opacity = 0.6, TextTrimming = TextTrimming.PrefixCharacterEllipsis };
    readonly StackPanel _titles;
    readonly ItemsControl _list = new();
    readonly ScrollViewer _scroll;
    readonly TextBlock _message = new() { Margin = new Thickness(24), Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    readonly Border _bottom = new() { IsVisible = false, BorderThickness = new Thickness(0, 1, 0, 0) };

    /// <summary>Bieżący folder: null - „Ten telefon”, ścieżka lokalna albo adres serwera.</summary>
    string? _current;
    List<PhoneVolume> _volumes = new();
    List<FileItem> _items = new();
    readonly HashSet<FileItem> _selected = new();
    readonly Dictionary<FileItem, Border> _rows = new();
    readonly Dictionary<string, Vector> _offsets = new(StringComparer.Ordinal);
    bool _selecting;
    CancellationTokenSource? _cts;

    /// <summary>Drugi panel (tablet / poziomo) - czynności „Kopiuj do drugiego panelu”; null przy jednym panelu.</summary>
    public Func<FilePane?>? Other { get; set; }

    /// <summary>Dotknięto panelu (przy dwóch panelach - ten jest aktywny dla „Wstecz”).</summary>
    public event Action<FilePane>? Activated;

    public string? CurrentFolder => _current;

    public FilePane()
    {
        _up = IconButton(Look.BackGeo, stroke: true);
        _up.Click += (_, _) => GoUp();
        _newFolder = IconButton(Look.PlusGeo, stroke: true);
        _newFolder.Click += async (_, _) => await NewFolderAsync();
        _selectAll = IconButton(Look.CheckGeo, stroke: true);
        _selectAll.Click += (_, _) => SelectAll();
        _closeSelection = IconButton(Look.CloseGeo, stroke: true);
        _closeSelection.Click += (_, _) => EndSelection();

        _titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _path } };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _newFolder, _selectAll, _closeSelection } };
        var header = new DockPanel { Margin = new Thickness(4, 4, 4, 4), MinHeight = 48 };
        DockPanel.SetDock(_up, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(_up);
        header.Children.Add(right);
        header.Children.Add(_titles);
        var bar = new Border
        {
            Child = header,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = Look.LineBrush,
        };
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar);

        _bottom.BorderBrush = Look.LineBrush;
        DockPanel.SetDock(_bottom, Dock.Bottom);
        Children.Add(_bottom);

        DockPanel.SetDock(_message, Dock.Top);
        Children.Add(_message);

        _list.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        _list.ItemTemplate = new FuncDataTemplate<FileItem>((item, _) => Row(item), supportsRecycling: false);
        _scroll = new ScrollViewer { Content = _list };
        Children.Add(_scroll);

        AddHandler(PointerPressedEvent, (_, _) => Activated?.Invoke(this), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        FileClipboard.Changed += UpdateBottom;
        FilesChanged += Refresh;
        App.HostsChanged += () => { if (_current == null) Refresh(); };
        PhoneShares.Changed += () => { if (_current == null) Refresh(); };
        PhoneSync.Changed += () => { if (_current == null) Refresh(); };
        Explorer3000.Android.Services.Backup.PhoneBackup.Changed += () => { if (_current == null) Refresh(); };

        Navigate(null);
    }

    static Button IconButton(Geometry g, bool stroke) => new()
    {
        Width = 48,
        Height = 48,
        Background = Brushes.Transparent,
        Content = new Avalonia.Controls.Shapes.Path
        {
            Data = g,
            Stroke = stroke ? Brushes.Gray : null,
            Fill = stroke ? null : Brushes.Gray,
            StrokeThickness = 2,
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
        },
    };

    // ------------------------------------------------------------------ nawigacja

    /// <summary>Systemowe Wstecz: koniec zaznaczania albo folder wyżej. False - w „Ten telefon” (program się zamyka).</summary>
    public bool HandleBack()
    {
        if (_selecting)
        {
            EndSelection();
            return true;
        }
        return GoUp();
    }

    public bool GoUp()
    {
        if (_current == null) return false;
        string? parent;
        if (RemotePath.IsRemote(_current))
            parent = RemotePath.ServerPath(_current) is "/" or "" ? null : RemotePath.Parent(_current);
        else
            parent = _volumes.Any(v => string.Equals(v.Root, _current, StringComparison.Ordinal)) ? null : Path.GetDirectoryName(_current);
        Navigate(parent);
        return true;
    }

    /// <summary>Odświeżenie bieżącego widoku z zachowaniem miejsca na liście.</summary>
    public void Refresh() => Navigate(_current, keepOffset: true);

    public async void Navigate(string? path, bool keepOffset = false)
    {
        if (_current != null) _offsets[_current] = _scroll.Offset;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        bool same = path == _current;
        _current = path;
        if (!same) EndSelection();
        UpdateHeader();
        UpdateBottom();
        _message.IsVisible = false;
        try
        {
            List<FileItem> items;
            if (path == null) items = await Task.Run(RootItems, cts.Token);
            else if (RemotePath.IsRemote(path)) items = await Task.Run(() => EnumerateRemoteAsync(path, cts.Token), cts.Token);
            else items = await Task.Run(() => Enumerate(path, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            _items = items;
            _rows.Clear();
            _selected.RemoveWhere(i => !items.Any(x => x.FullPath == i.FullPath));
            _list.ItemsSource = items;
            var offset = (keepOffset || !same) && path != null && _offsets.TryGetValue(path, out var o) ? o : default;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _scroll.Offset = offset, Avalonia.Threading.DispatcherPriority.Background);
            if (items.Count == 0) ShowMessage(L.T("Folder jest pusty."));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _items = new();
            _list.ItemsSource = null;
            ShowMessage(ex is UnauthorizedAccessException
                ? L.T("Brak dostępu do tego folderu.")
                : L.T($"Nie można otworzyć folderu.\n{ex.Message}"));
        }
    }

    void ShowMessage(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
    }

    void UpdateHeader()
    {
        bool root = _current == null;
        _up.IsVisible = !root && !_selecting;
        _newFolder.IsVisible = !root && !_selecting;
        _selectAll.IsVisible = _selecting;
        _closeSelection.IsVisible = _selecting;
        _titles.Margin = new Thickness(root || _selecting ? 12 : 0, 0, 0, 0);
        if (_selecting)
        {
            _title.Text = L.T($"Zaznaczone: {_selected.Count}");
            _path.IsVisible = false;
            return;
        }
        if (root)
        {
            _title.Text = L.T("Ten telefon");
            _path.IsVisible = false;
            return;
        }
        if (RemotePath.IsRemote(_current))
        {
            var c = Remote.ConnectionFor(_current!);
            var server = RemotePath.ServerPath(_current!);
            _title.Text = server is "/" or "" ? (c != null ? PhoneServers.NameOf(App.Hosts, c) : _current!) : RemotePath.Name(_current!);
        }
        else
        {
            var volume = _volumes.FirstOrDefault(v => string.Equals(v.Root, _current, StringComparison.Ordinal));
            _title.Text = volume?.Name ?? Path.GetFileName(_current);
        }
        _path.Text = _current;
        _path.IsVisible = true;
    }

    // ------------------------------------------------------------------ listy

    List<FileItem> RootItems()
    {
        var volumes = PhoneVolumes.List();
        _volumes = volumes;
        var list = volumes.Select(v => new FileItem
        {
            Name = v.Name,
            FullPath = v.Root,
            IsDirectory = true,
            IsDrive = true,
            TypeName = VolumeKind,
            DriveUsage = v.Total > 0 ? 1.0 - (double)v.Free / v.Total : 0,
            DriveSpaceText = v.Total > 0 ? L.T($"{Fmt.Size(v.Free)} wolne z {Fmt.Size(v.Total)}") : "",
        }).ToList();
        list.Add(new FileItem { Name = L.T("Serwery"), FullPath = "e3k:servers", TypeName = SectionKind });
        foreach (var h in App.Hosts.Database.Hosts)
            foreach (var (_, c) in PhoneServers.Of(h))
                list.Add(new FileItem
                {
                    Name = PhoneServers.NameOf(h, c),
                    FullPath = c.Id,
                    IsDirectory = true,
                    IsDrive = true,
                    TypeName = ServerKind,
                    DriveSpaceText = PhoneServers.Describe(c),
                });
        list.Add(new FileItem { Name = L.T("Dodaj serwer…"), FullPath = "e3k:add-server", IsDrive = true, TypeName = AddServerKind });
        if (PhoneSync.All.Count > 0)
        {
            list.Add(new FileItem { Name = L.T("Synchronizacja"), FullPath = "e3k:sync", TypeName = SectionKind });
            foreach (var j in PhoneSync.All)
                list.Add(new FileItem
                {
                    Name = j.Name,
                    FullPath = j.Id,
                    IsDrive = true,
                    TypeName = SyncKind,
                    DriveSpaceText = PhoneSync.StateText(j),
                });
        }
        list.Add(new FileItem { Name = L.T("Kopia telefonu"), FullPath = "e3k:backups", TypeName = SectionKind });
        list.Add(new FileItem
        {
            Name = L.T("Kopia telefonu na serwer"),
            FullPath = "e3k:backup",
            IsDrive = true,
            TypeName = BackupKind,
            DriveSpaceText = Explorer3000.Android.Services.Backup.PhoneBackup.StateText(Explorer3000.Android.Services.Backup.PhoneBackup.Load()),
        });
        if (PhoneShares.All.Count > 0)
        {
            list.Add(new FileItem { Name = L.T("Udostępnione foldery"), FullPath = "e3k:shares", TypeName = SectionKind });
            foreach (var s in PhoneShares.All)
                list.Add(new FileItem
                {
                    Name = s.Name,
                    FullPath = s.Id,
                    IsDrive = true,
                    TypeName = ShareKind,
                    DriveSpaceText = Explorer3000.Services.Sharing.ShareEdit.StateText(Explorer3000.Services.Sharing.ShareManager.Status(s.Id)),
                });
        }
        return list;
    }

    static List<FileItem> Enumerate(string path, CancellationToken ct)
    {
        var list = new List<FileItem>();
        // Jak na Linuksie: bez IgnoreInaccessible folder bez uprawnień daje komunikat, a nie pustą listę.
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (!FileItem.Visible(fsi.Attributes, fsi.Name, showHidden: false)) continue;
            try
            {
                bool dir = fsi is DirectoryInfo;
                list.Add(new FileItem
                {
                    Name = fsi.Name,
                    FullPath = fsi.FullName,
                    IsDirectory = dir,
                    Modified = fsi.LastWriteTime,
                    Created = fsi.CreationTime,
                    Attributes = fsi.Attributes,
                    Size = dir ? null : ((FileInfo)fsi).Length,
                });
            }
            catch { } // plik zniknął w trakcie
        }
        list.Sort((a, b) => FileItem.Compare(a, b, "Name", descending: false));
        return list;
    }

    /// <summary>Folder na serwerze. Pliki z kropką na początku są ukryte, jak lokalnie (jak w wersji na Linuksa).</summary>
    static async Task<List<FileItem>> EnumerateRemoteAsync(string uri, CancellationToken ct)
    {
        var entries = await Remote.ListAsync(uri, ct);
        var list = new List<FileItem>(entries.Count);
        foreach (var e in entries)
        {
            if (e.Name.StartsWith('.')) continue;
            list.Add(new FileItem
            {
                Name = e.Name,
                FullPath = RemotePath.Combine(uri, e.Name),
                IsDirectory = e.IsDirectory,
                Modified = e.Modified,
                Attributes = e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal,
                Size = e.IsDirectory ? null : e.Length,
            });
        }
        list.Sort((a, b) => FileItem.Compare(a, b, "Name", descending: false));
        return list;
    }

    Control Row(FileItem? item)
    {
        if (item == null) return new Panel();
        if (item.TypeName == SectionKind)
            return new TextBlock { Text = item.Name, FontSize = 13, FontWeight = FontWeight.SemiBold, Opacity = 0.6, Margin = new Thickness(16, 18, 16, 6) };

        string details = item.IsDrive ? item.DriveSpaceText
            : item.IsDirectory ? item.ModifiedText
            : $"{item.SizeText}   {item.ModifiedText}";
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = item.Name, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis });
        if (details.Length > 0) texts.Children.Add(new TextBlock { Text = details, FontSize = 12, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*"), MinHeight = 48 };
        grid.Children.Add(Look.Icon(item, item.TypeName switch
        {
            ServerKind => Look.ServerGeo,
            ShareKind => Look.ServerGeo,
            SyncKind => Look.ServerGeo,
            BackupKind => Look.ServerGeo,
            AddServerKind => Look.PlusGeo,
            _ => null,
        }, 28));
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(12, 4),
            Background = _selected.Contains(item) ? SelectedBrush : Brushes.Transparent,
        };
        row.Tapped += async (_, e) =>
        {
            e.Handled = true;
            await TapAsync(item);
        };
        row.Holding += async (_, e) =>
        {
            if (e.HoldingState != HoldingState.Started) return;
            e.Handled = true;
            await HoldAsync(item);
        };
        _rows[item] = row;
        return row;
    }

    // ------------------------------------------------------------------ dotknięcia

    async Task TapAsync(FileItem item)
    {
        if (_selecting)
        {
            if (Selectable(item)) Toggle(item);
            return;
        }
        switch (item.TypeName)
        {
            case SectionKind:
                return;
            case AddServerKind:
                if (await ServerDialogs.EditAsync(null)) Refresh();
                return;
            case ServerKind:
                await ConnectAsync(item.FullPath);
                return;
            case ShareKind:
                if (PhoneShares.Find(item.FullPath) is { } share) await ShareDialogs.DetailsAsync(share);
                return;
            case SyncKind:
                if (PhoneSync.Find(item.FullPath) is { } job) await SyncDialogs.DetailsAsync(job);
                return;
            case BackupKind:
                await BackupDialogs.DetailsAsync();
                return;
        }
        if (item.IsDirectory || item.IsDrive)
        {
            Navigate(item.FullPath);
            return;
        }
        if (!RemotePath.IsRemote(item.FullPath) && HostImport.IsBackup(item.FullPath))
        {
            if (await HostImport.ImportAsync(item.FullPath)) FilesChanged?.Invoke();
            return;
        }
        await OpenFileAsync(item);
    }

    async Task HoldAsync(FileItem item)
    {
        if (item.TypeName == ServerKind)
        {
            await ServerMenuAsync(item.FullPath);
            return;
        }
        if (!Selectable(item)) return;
        if (!_selecting)
        {
            _selecting = true;
            _selected.Clear();
        }
        if (!_selected.Contains(item)) Toggle(item);
        UpdateHeader();
        UpdateBottom();
    }

    bool Selectable(FileItem item) => _current != null && !item.IsDrive;

    void Toggle(FileItem item)
    {
        if (!_selected.Remove(item)) _selected.Add(item);
        if (_rows.TryGetValue(item, out var row)) row.Background = _selected.Contains(item) ? SelectedBrush : Brushes.Transparent;
        if (_selected.Count == 0) EndSelection();
        else
        {
            UpdateHeader();
            UpdateBottom();
        }
    }

    void SelectAll()
    {
        bool all = _items.All(_selected.Contains);
        _selected.Clear();
        if (!all) foreach (var i in _items) _selected.Add(i);
        foreach (var (item, row) in _rows) row.Background = _selected.Contains(item) ? SelectedBrush : Brushes.Transparent;
        if (_selected.Count == 0) EndSelection();
        else UpdateHeader();
        UpdateBottom();
    }

    void EndSelection()
    {
        if (!_selecting && _selected.Count == 0) return;
        _selecting = false;
        _selected.Clear();
        foreach (var row in _rows.Values) row.Background = Brushes.Transparent;
        UpdateHeader();
        UpdateBottom();
    }

    // ------------------------------------------------------------------ pasek na dole

    void UpdateBottom()
    {
        var bar = new WrapPanel { Margin = new Thickness(8, 6) };
        Button Action(string text, Func<Task> run, bool accent = false)
        {
            var b = new Button { Content = text, Margin = new Thickness(4), Padding = new Thickness(12, 8) };
            if (accent) b.Classes.Add("accent");
            b.Click += async (_, _) => await run();
            bar.Children.Add(b);
            return b;
        }

        if (_selecting && _selected.Count > 0)
        {
            var paths = _selected.Select(i => i.FullPath).ToList();
            Action(L.T("Kopiuj"), () => { FileClipboard.Set(paths, move: false); EndSelection(); return Task.CompletedTask; });
            Action(L.T("Przenieś"), () => { FileClipboard.Set(paths, move: true); EndSelection(); return Task.CompletedTask; });
            if (Other?.Invoke() is { CurrentFolder: { } there } other && there != _current)
            {
                Action(L.T("Kopiuj do drugiego panelu"), () => PasteAsync(paths, false, there));
                Action(L.T("Przenieś do drugiego panelu"), () => PasteAsync(paths, true, there));
            }
            if (_selected.Count == 1) Action(L.T("Zmień nazwę"), () => RenameAsync(_selected.First()));
            Action(L.T("Usuń"), () => DeleteAsync(paths));
            if (!RemotePath.IsRemote(_current) && _selected.All(i => !i.IsDirectory))
                Action(L.T("Udostępnij"), () => { Share(paths); return Task.CompletedTask; });
            if (!RemotePath.IsRemote(_current) && _selected.Count == 1 && _selected.First().IsDirectory)
            {
                var folder = paths[0];
                Action(L.T("Udostępnij w sieci…"), async () =>
                {
                    EndSelection();
                    var existing = PhoneShares.All.FirstOrDefault(s => string.Equals(s.Path, folder, StringComparison.Ordinal));
                    if (existing != null) await ShareDialogs.DetailsAsync(existing);
                    else await ShareDialogs.EditAsync(null, folder);
                });
                Action(L.T("Synchronizuj z serwerem…"), async () =>
                {
                    EndSelection();
                    await SyncDialogs.NewAsync(folder);
                });
            }
        }
        else if (!FileClipboard.IsEmpty && _current != null)
        {
            int n = FileClipboard.Paths.Count;
            Action(FileClipboard.IsMove ? L.T($"Przenieś tutaj ({n})") : L.T($"Wklej tutaj ({n})"),
                () => PasteAsync(FileClipboard.Paths, FileClipboard.IsMove, _current!, fromClipboard: true), accent: true);
            Action(L.T("Anuluj"), () => { FileClipboard.Clear(); return Task.CompletedTask; });
        }
        _bottom.Child = bar;
        _bottom.IsVisible = bar.Children.Count > 0;
    }

    // ------------------------------------------------------------------ czynności

    async Task ConnectAsync(string connectionId)
    {
        var c = PhoneServers.All(App.Hosts).FirstOrDefault(x => x.Id == connectionId);
        if (c == null) return;
        ShowMessage(L.T($"Łączenie z {c.Host}…"));
        try
        {
            var uri = await Task.Run(() => Remote.StartUriAsync(c));
            Navigate(uri);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _message.IsVisible = false;
            await Dialogs.MessageAsync(L.T("Nie udało się połączyć"), ex.Message);
        }
        catch (OperationCanceledException)
        {
            _message.IsVisible = false;
        }
    }

    async Task ServerMenuAsync(string connectionId)
    {
        var host = App.Hosts.Database.Hosts.FirstOrDefault(h => PhoneServers.Of(h).Any(x => x.Connection.Id == connectionId));
        if (host == null) return;
        // Zapamiętany klucz SSH / certyfikat FTPS: po przeinstalowaniu serwera połączenie jest zablokowane do czasu,
        // aż użytkownik go zapomni (następne połączenie zapyta o zaufanie jak za pierwszym razem).
        var trusted = PhoneServers.Of(host).Select(x => x.Connection)
            .Where(c => c.HostKeySha256 != null || c.CertificateSha256 != null).ToList();
        var options = new List<string> { L.T("Edytuj…"), L.T("Usuń") };
        if (trusted.Count > 0) options.Add(L.T("Zapomnij klucz serwera…"));
        int r = await Dialogs.ChooseAsync(ServerDialogs.Label(host), options);
        if (r == 0 && await ServerDialogs.EditAsync(host)) Refresh();
        if (r == 1 && await ServerDialogs.DeleteAsync(host)) Refresh();
        if (r == 2 && await Dialogs.ConfirmAsync(L.T("Zapomnij klucz serwera"),
                L.T("Zrób to tylko, gdy wiesz, że serwer dostał nowy klucz albo certyfikat (np. po przeinstalowaniu). Przy następnym połączeniu program pokaże nowy i zapyta, czy mu ufać."),
                L.T("Zapomnij")))
        {
            foreach (var c in trusted)
            {
                c.HostKeySha256 = null;
                c.HostKeyAlgorithm = null;
                c.CertificateSha256 = null;
            }
            try { App.Hosts.Save(); }
            catch (Exception ex) { await Dialogs.MessageAsync(L.T("Zapomnij klucz serwera"), ex.Message); }
        }
    }

    async Task OpenFileAsync(FileItem item)
    {
        if (MainActivity.Current is not { } activity) return;
        var local = item.FullPath;
        if (RemotePath.IsRemote(item.FullPath))
        {
            // Z serwera: najpierw do pamięci podręcznej programu (system ją czyści, gdy brakuje miejsca).
            var dir = Path.Combine(global::Android.App.Application.Context.CacheDir!.AbsolutePath, "remote", Guid.NewGuid().ToString("N")[..8]);
            local = Path.Combine(dir, item.Name);
            using var cts = new CancellationTokenSource();
            var progress = Dialogs.ShowProgress(L.T("Pobieranie"), cts);
            try
            {
                Directory.CreateDirectory(dir);
                long total = item.Size ?? 0;
                await Task.Run(async () =>
                {
                    await using var output = File.Create(local);
                    await Remote.DownloadAsync(item.FullPath, output,
                        new Progress<ulong>(b => progress.Report(total > 0 ? (double)b / total : null, item.Name)), cts.Token);
                });
            }
            catch (Exception ex)
            {
                progress.Close();
                try { File.Delete(local); } catch { }
                if (!cts.IsCancellationRequested) await Dialogs.MessageAsync(L.T("Nie udało się pobrać pliku"), ex.Message);
                return;
            }
            progress.Close();
        }
        if (FileOpener.Open(activity, local) is { } error) await Dialogs.MessageAsync(item.Name, error);
    }

    static async void Share(IReadOnlyList<string> paths)
    {
        if (MainActivity.Current is { } activity && FileOpener.Share(activity, paths) is { } error)
            await Dialogs.MessageAsync(L.T("Udostępnij"), error);
    }

    async Task NewFolderAsync()
    {
        if (_current == null) return;
        var folder = _current;
        var name = await Dialogs.PromptAsync(L.T("Nowy folder"), null, L.T("Nowy folder"), L.T("Utwórz"), ValidateName);
        if (name == null) return;
        await RunAsync(L.T("Nie udało się utworzyć folderu"), async () =>
        {
            if (RemotePath.IsRemote(folder)) await Remote.CreateDirectoryAsync(RemotePath.Combine(folder, name.Trim()));
            else
            {
                var path = Path.Combine(folder, name.Trim());
                if (Directory.Exists(path) || File.Exists(path)) throw new IOException(L.T($"„{name.Trim()}” już tu jest."));
                Directory.CreateDirectory(path);
            }
        });
    }

    async Task RenameAsync(FileItem item)
    {
        int stem = item.IsDirectory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length;
        var name = await Dialogs.PromptAsync(L.T("Zmień nazwę"), null, item.Name, L.T("Zmień"), ValidateName, stem);
        if (name == null || name.Trim() == item.Name) return;
        var newName = name.Trim();
        EndSelection();
        await RunAsync(L.T("Nie udało się zmienić nazwy"), async () =>
        {
            if (RemotePath.IsRemote(item.FullPath))
            {
                var parent = RemotePath.Parent(item.FullPath)!;
                await Remote.RenameAsync(item.FullPath, RemotePath.Combine(parent, newName));
            }
            else
            {
                var target = Path.Combine(Path.GetDirectoryName(item.FullPath)!, newName);
                bool caseOnly = string.Equals(target, item.FullPath, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly && (File.Exists(target) || Directory.Exists(target))) throw new IOException(L.T($"„{newName}” już tu jest."));
                if (item.IsDirectory) Directory.Move(item.FullPath, target);
                else File.Move(item.FullPath, target);
            }
        });
    }

    static string? ValidateName(string name) => string.IsNullOrWhiteSpace(name) ? L.T("Podaj nazwę.") : Renamer.Validate(name.Trim());

    async Task DeleteAsync(IReadOnlyList<string> paths)
    {
        string what = paths.Count == 1 ? L.T($"„{NameOf(paths[0])}”") : L.T($"zaznaczone elementy ({paths.Count})");
        bool remote = paths.Any(RemotePath.IsRemote);
        if (!await Dialogs.ConfirmAsync(L.T("Usunąć?"),
                remote ? L.T($"Usunąć {what} z serwera? Tego nie da się cofnąć.")
                       : L.T($"Usunąć {what}? Na telefonie nie ma kosza - tego nie da się cofnąć."),
                L.T("Usuń")))
            return;
        EndSelection();
        await RunAsync(L.T("Nie udało się usunąć"), async () =>
        {
            foreach (var p in paths)
            {
                if (RemotePath.IsRemote(p)) await Remote.DeleteAsync(p);
                else DeleteLocal(p);
            }
        });
    }

    static void DeleteLocal(string p)
    {
        if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
        else if (File.Exists(p)) File.Delete(p);
    }

    static string NameOf(string p) => RemotePath.IsRemote(p) ? RemotePath.Name(p) : Path.GetFileName(p.TrimEnd('/'));

    /// <summary>Czynność w tle z komunikatem błędu; potem odświeżenie paneli.</summary>
    static async Task RunAsync(string errorTitle, Func<Task> work)
    {
        try
        {
            await Task.Run(work);
        }
        catch (Exception ex)
        {
            await Dialogs.MessageAsync(errorTitle, ex.Message);
        }
        FilesChanged?.Invoke();
    }

    /// <summary>Kopiowanie / przenoszenie do <paramref name="targetDir"/>: lokalnie przez Transfer, z serwerem przez RemoteTransfer (Core).</summary>
    async Task PasteAsync(IReadOnlyList<string> sources, bool move, string targetDir, bool fromClipboard = false)
    {
        sources = sources.ToList(); // kopia - schowek może się zmienić w trakcie
        EndSelection();
        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(move ? L.T("Przenoszenie") : L.T("Kopiowanie"), cts);
        var errors = new List<string>();
        try
        {
            if (RemoteTransfer.Involves(sources, targetDir))
            {
                var plan = await Task.Run(() => RemoteTransfer.PlanAsync(sources, targetDir, move, cts.Token));
                bool overwrite = false;
                if (plan.Conflicts > 0)
                {
                    int c = await Dialogs.ChooseAsync(L.T($"Pliki, które już tam są: {plan.Conflicts}"), new[] { L.T("Zastąp"), L.T("Pomiń") });
                    if (c < 0) return;
                    overwrite = c == 0;
                }
                var r = await Task.Run(() => RemoteTransfer.ExecuteAsync(plan, overwrite,
                    new Progress<(long Bytes, long Total, string Name)>(p => progress.Report(p.Total > 0 ? (double)p.Bytes / p.Total : null, p.Name)),
                    paths => Task.Run(() => { foreach (var p in paths) DeleteLocal(p); }), cts.Token));
                errors.AddRange(r.Errors);
            }
            else
            {
                var plan = await Task.Run(() => Transfer.Plan(sources, targetDir, move, cts.Token));
                var conflicts = plan.Steps.Where(s => s.IsConflict && !s.AutoKeepBoth).ToList();
                if (conflicts.Count > 0)
                {
                    int c = await Dialogs.ChooseAsync(L.T($"Pliki, które już tam są: {conflicts.Count}"),
                        new[] { L.T("Zastąp"), L.T("Pomiń"), L.T("Zachowaj oba") });
                    if (c < 0) return;
                    var choice = c switch { 0 => ConflictChoice.Replace, 1 => ConflictChoice.Skip, _ => ConflictChoice.KeepBoth };
                    foreach (var s in conflicts) s.Choice = choice;
                }
                var r = await Task.Run(() =>
                {
                    var size = Transfer.Measure(plan, cts.Token);
                    return Transfer.Execute(plan, new Progress<SyncProgress>(p =>
                        progress.Report(p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : null, p.Current)), cts.Token, size);
                });
                errors.AddRange(r.Errors);
            }
            if (fromClipboard) FileClipboard.Clear(); // jak w menedżerach plików na telefonie: wklejone = schowek pusty
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }
        finally
        {
            progress.Close();
            FilesChanged?.Invoke();
        }
        if (errors.Count > 0)
            await Dialogs.MessageAsync(L.T("Nie wszystko się udało"), string.Join("\n", errors.Take(10)) + (errors.Count > 10 ? "\n…" : ""));
    }
}
