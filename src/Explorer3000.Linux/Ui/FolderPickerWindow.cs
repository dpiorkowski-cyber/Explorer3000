using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Własne okno wyboru folderu (zamiast okna systemowego / portalu): po lewej Ten komputer i punkty montowania,
/// znane foldery, przypięte i - gdy wolno - serwery z Hostów; po prawej podfoldery, u góry ścieżka.
/// Dwuklik wchodzi do folderu, „Wybierz” zwraca zaznaczony podfolder albo bieżący folder.
/// Logika wspólna z Windows w Core (<see cref="FolderPicker"/>).
/// </summary>
public sealed class FolderPickerWindow : Window
{
    /// <summary>Pokazuje okno; zwraca wybrany folder (ścieżka albo adres serwera) albo null.</summary>
    public static Task<string?> PickAsync(Window owner, string title, string? initial = null, bool allowRemote = false) =>
        new FolderPickerWindow(title, initial, allowRemote).ShowDialog<string?>(owner);

    readonly bool _allowRemote;
    readonly TextBox _path = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly Button _up;
    readonly ListBox _places = new() { Background = Brushes.Transparent };
    readonly ListBox _folders = new() { Background = Brushes.Transparent };
    readonly TextBlock _status = Look.Text("", 12, muted: true);
    readonly Button _choose = new() { Content = L.T("Wybierz"), MinWidth = 110, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly Button _newFolder = new() { Content = L.T("Nowy folder…"), MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    CancellationTokenSource? _load;
    string _current = KnownPaths.ThisPc;
    bool _fillingPlaces;

    FolderPickerWindow(string title, string? initial, bool allowRemote)
    {
        _allowRemote = allowRemote;
        Title = title;
        Width = 860;
        Height = 560;
        MinWidth = 560;
        MinHeight = 380;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = App.Config?.AlwaysOnTop == true;

        _up = Look.Button("↑", GoUp, L.T("Folder nadrzędny"));
        _up.MinWidth = 36;
        var top = new DockPanel { Margin = new Thickness(20, 14, 20, 8) };
        DockPanel.SetDock(_up, Dock.Left);
        _up.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(_up);
        top.Children.Add(_path);
        ToolTip.SetTip(_path, allowRemote ? L.T("Ścieżka folderu albo adres serwera (sftp://…); Enter przechodzi") : L.T("Ścieżka folderu; Enter przechodzi"));

        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("230,12,*"), Margin = new Thickness(20, 0) };
        static Border Frame(Control child) => new()
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Look.Stroke,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Child = child,
        };
        var foldersFrame = Frame(_folders);
        Grid.SetColumn(foldersFrame, 2);
        lists.Children.Add(Frame(_places));
        lists.Children.Add(foldersFrame);
        ScrollViewer.SetHorizontalScrollBarVisibility(_places, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_folders, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(20, 8, 20, 0);

        _choose.Classes.Add("accent");
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close(null);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(_choose);
        right.Children.Add(cancel);
        var buttons = new DockPanel { Margin = new Thickness(20, 12, 20, 18) };
        DockPanel.SetDock(_newFolder, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(_newFolder);
        buttons.Children.Add(right);
        buttons.Children.Add(new Control());

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(_status);
        root.Children.Add(lists);
        Content = root;

        _places.SelectionChanged += (_, _) =>
        {
            if (!_fillingPlaces && _places.SelectedItem is ListBoxItem { Tag: PickerPlace p }) _ = OpenPlace(p);
        };
        _folders.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { Tag: PickerFolder f })
                _ = Navigate(f.Path);
        };
        _folders.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _folders.SelectedItem is ListBoxItem { Tag: PickerFolder f })
            {
                e.Handled = true;
                _ = Navigate(f.Path);
            }
            else if (e.Key == Key.Back)
            {
                e.Handled = true;
                GoUp();
            }
        };
        _folders.SelectionChanged += (_, _) => UpdateChoice();
        _path.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (FolderPicker.Normalize(_path.Text) is { } typed) _ = Navigate(typed);
        };
        _choose.Click += (_, _) => Choose();
        _newFolder.Click += async (_, _) => await NewFolder();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
        };

        var start = FolderPicker.Normalize(initial);
        Opened += async (_, _) =>
        {
            await FillPlaces();
            await Navigate(start != null && (RemotePath.IsRemote(start) ? allowRemote : Directory.Exists(start)) ? start : KnownPaths.ThisPc);
        };
        Closed += (_, _) => _load?.Cancel();
    }

    static ListBoxItem Item(string text, string? tooltip, object tag, Control? icon)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (icon != null) row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var item = new ListBoxItem { Content = row, Tag = tag, Padding = new Thickness(8, 5) };
        if (tooltip != null) ToolTip.SetTip(item, tooltip);
        return item;
    }

    static Control FolderIcon() => Look.Icon(Look.FolderGeo, Look.FolderBrush);

    static List<PickerPlace> Drives(List<MountInfo> mounts) =>
        mounts.Select(m => new PickerPlace(PickerPlaceKind.Drive, m.Name, m.Root)).ToList();

    async Task FillPlaces()
    {
        List<MountInfo> mounts;
        try { mounts = await Task.Run(Mounts.List); }
        catch { mounts = new(); }
        _fillingPlaces = true;
        _places.Items.Clear();
        _places.Items.Add(Item(L.T("Ten komputer"), null, new PickerPlace(PickerPlaceKind.Drive, L.T("Ten komputer"), KnownPaths.ThisPc), Look.Symbol(Look.Sym.Desktop)));
        PickerPlaceKind? last = null;
        foreach (var p in FolderPicker.Places(App.Config, Drives(mounts), _allowRemote))
        {
            if (last != null && last != p.Kind)
                _places.Items.Add(new ListBoxItem { IsEnabled = false, Focusable = false, Padding = new Thickness(6, 4), MinHeight = 0, Content = new Separator { Margin = new Thickness(0) } });
            last = p.Kind;
            Control icon = p.Kind switch
            {
                PickerPlaceKind.Server => Look.Symbol(Look.Sym.Server),
                PickerPlaceKind.Pinned when RemotePath.IsRemote(p.Path) => Look.Symbol(Look.Sym.Server),
                PickerPlaceKind.Drive => Look.Symbol(Look.Sym.HardDrive),
                PickerPlaceKind.Pinned => Look.Symbol(Look.Sym.Pin),
                _ when p.Path == KnownPaths.Profile => Look.Symbol(Look.Sym.Home),
                _ => FolderIcon(),
            };
            _places.Items.Add(Item(p.Name, p.Kind == PickerPlaceKind.Server ? RemotePath.Format(p.Connection!, "/") : p.Path, p, icon));
        }
        _fillingPlaces = false;
    }

    async Task OpenPlace(PickerPlace p)
    {
        if (p.Kind != PickerPlaceKind.Server || p.Connection is not { } c)
        {
            await Navigate(p.Path);
            return;
        }
        _status.Text = L.T($"Łączę z {c.DisplayName}…");
        try { await Navigate(await FolderPicker.ServerStartAsync(c)); }
        catch (Exception ex) when (ex is not OperationCanceledException || ex is RemoteCancelledException)
        {
            _status.Text = ex is RemoteCancelledException ? L.T("Połączenie anulowane.") : L.T($"Nie udało się połączyć: {ex.Message}");
        }
    }

    async Task Navigate(string path)
    {
        _load?.Cancel();
        var cts = new CancellationTokenSource();
        _load = cts;
        _current = path;
        _path.Text = KnownPaths.IsThisPc(path) ? L.T("Ten komputer") : path;
        _up.IsEnabled = !KnownPaths.IsThisPc(path);
        _folders.Items.Clear();
        _status.Text = L.T("Wczytuję…");
        UpdateChoice();
        try
        {
            if (KnownPaths.IsThisPc(path))
            {
                var mounts = await Task.Run(Mounts.List, cts.Token);
                if (cts.IsCancellationRequested) return;
                foreach (var m in mounts)
                    _folders.Items.Add(Item(m.Name, m.Root, new PickerFolder(m.Name, m.Root), Look.Symbol(Look.Sym.HardDrive)));
            }
            else
            {
                var list = await FolderPicker.ListAsync(path, App.Config.ShowHidden, cts.Token);
                if (cts.IsCancellationRequested) return;
                foreach (var f in list) _folders.Items.Add(Item(f.Name, null, f, FolderIcon()));
            }
            _status.Text = _folders.Items.Count == 0 ? L.T("Brak podfolderów.") : "";
            UpdateChoice();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _status.Text = ex switch
            {
                RemoteCancelledException => L.T("Połączenie anulowane."),
                UnauthorizedAccessException => L.T("Brak uprawnień do tego folderu."),
                DirectoryNotFoundException => L.T("Taki folder nie istnieje."),
                _ => ex.Message,
            };
            UpdateChoice();
        }
    }

    void GoUp()
    {
        if (KnownPaths.IsThisPc(_current)) return;
        var parent = FolderPicker.Parent(_current);
        // Korzeń systemu plików → Ten komputer; korzeń serwera zostaje (wyżej nic nie ma).
        if (parent == null && !RemotePath.IsRemote(_current)) parent = KnownPaths.ThisPc;
        if (parent != null) _ = Navigate(parent);
    }

    /// <summary>Zaznaczony podfolder, a bez zaznaczenia - bieżący folder.</summary>
    string? Target => _folders.SelectedItem is ListBoxItem { Tag: PickerFolder f } ? f.Path : _current;

    void UpdateChoice()
    {
        var t = Target;
        _choose.IsEnabled = FolderPicker.CanChoose(t);
        _newFolder.IsEnabled = !KnownPaths.IsThisPc(_current);
        ToolTip.SetTip(_choose, _choose.IsEnabled ? t : null);
    }

    void Choose()
    {
        var t = Target;
        if (FolderPicker.CanChoose(t)) Close(t);
    }

    async Task NewFolder()
    {
        if (KnownPaths.IsThisPc(_current)) return;
        var name = await Dialogs.Input(this, L.T("Nowy folder"), L.T("Nazwa folderu:"), L.T("Nowy folder"));
        if (name == null) return;
        try
        {
            var created = await FolderPicker.CreateAsync(_current, name);
            await Navigate(_current);
            foreach (var item in _folders.Items.OfType<ListBoxItem>())
                if (item.Tag is PickerFolder f && f.Path == created)
                {
                    _folders.SelectedItem = item;
                    _folders.ScrollIntoView(item);
                }
        }
        catch (Exception ex)
        {
            _status.Text = L.T($"Nie udało się utworzyć folderu: {ex.Message}");
        }
    }
}
