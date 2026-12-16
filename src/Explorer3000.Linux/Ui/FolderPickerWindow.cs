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
/// Własne okno wyboru folderu (zamiast okna systemowego / portalu), wyglądem jak główne okno: po lewej ten sam
/// pasek „Miejsca” (rozwijane sekcje, Przypięte, a gdy wolno - Hosty z wyszukiwaniem), po prawej karta z zawartością
/// folderu (foldery, a pod nimi szare pliki), u góry ścieżka i „Szukaj w tym folderze”. Dwuklik wchodzi do folderu,
/// „Wybierz” zwraca zaznaczony podfolder albo bieżący folder. Logika wspólna z Windows w Core (<see cref="FolderPicker"/>).
/// </summary>
public sealed class FolderPickerWindow : Window
{
    /// <summary>Pokazuje okno; zwraca wybrany folder (ścieżka albo adres serwera) albo null.</summary>
    public static Task<string?> PickAsync(Window owner, string title, string? initial = null, bool allowRemote = false) =>
        new FolderPickerWindow(title, initial, allowRemote).ShowDialog<string?>(owner);

    /// <summary>Najwięcej wierszy na liście (folder z dziesiątkami tysięcy plików nie zamula okna).</summary>
    const int MaxRows = 3000;

    readonly bool _allowRemote;
    readonly TextBox _path = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _filter = new() { Width = 240, Margin = new Thickness(8, 0, 0, 0), PlaceholderText = L.T("Szukaj w tym folderze…"), VerticalAlignment = VerticalAlignment.Center };
    readonly Button _up;
    readonly Sidebar _places;
    readonly ListBox _items = new();
    readonly TextBlock _status = Look.Text("", 12, muted: true);
    readonly Button _choose = new() { Content = L.T("Wybierz"), MinWidth = 110, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly Button _newFolder = new() { Content = L.T("Nowy folder…"), MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    CancellationTokenSource? _load;
    List<PickerFolder> _all = new();
    string _current = KnownPaths.ThisPc;
    bool _configChanged;

    FolderPickerWindow(string title, string? initial, bool allowRemote)
    {
        _allowRemote = allowRemote;
        Title = title;
        Width = 980;
        Height = 640;
        MinWidth = 720;
        MinHeight = 420;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = App.Config?.AlwaysOnTop == true;

        _up = Look.Button("", GoUp, L.T("Folder nadrzędny (Backspace)"));
        _up.Content = Look.Symbol(Look.Sym.ArrowUp);
        _up.MinWidth = 36;
        var top = new DockPanel { Margin = new Thickness(14, 14, 14, 8) };
        DockPanel.SetDock(_up, Dock.Left);
        DockPanel.SetDock(_filter, Dock.Right);
        _up.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(_up);
        top.Children.Add(_filter);
        top.Children.Add(_path);
        ToolTip.SetTip(_path, allowRemote ? L.T("Ścieżka folderu albo adres serwera (sftp://…); Enter przechodzi") : L.T("Ścieżka folderu; Enter przechodzi"));
        ToolTip.SetTip(_filter, L.T("Pokazuje tylko elementy, których nazwa zawiera wpisany tekst (Esc czyści)"));

        // Pasek „Miejsca” z głównego okna (te same sekcje, zwijanie i kolejność), bez menu kontekstowych.
        _places = new Sidebar(App.Config!, picker: true, hosts: allowRemote);
        _places.NavigateRequested += OpenPlace;
        _places.OpenInNewWorkspaceRequested += OpenPlace;
        _places.ConfigChanged += () => _configChanged = true;

        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("270,6,*"), Margin = new Thickness(10, 0, 14, 0) };
        lists.ColumnDefinitions[0].MinWidth = 180;
        lists.ColumnDefinitions[2].MinWidth = 260;
        var splitter = new GridSplitter { Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        // Karta jak panel plików w głównym oknie (Sidebar ma własną kartę z marginesem 3 px - tu ten sam odstęp).
        var itemsCard = Look.Framed(_items);
        itemsCard.Margin = new Thickness(0, 3);
        Grid.SetColumn(itemsCard, 2);
        lists.Children.Add(_places);
        lists.Children.Add(splitter);
        lists.Children.Add(itemsCard);
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(16, 8, 14, 0);

        _choose.Classes.Add("accent");
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close(null);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(_choose);
        right.Children.Add(cancel);
        var buttons = new DockPanel { Margin = new Thickness(14, 12, 14, 16) };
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

        _items.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { Tag: PickerFolder { IsFile: false } f })
                _ = Navigate(f.Path);
        };
        _items.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _items.SelectedItem is ListBoxItem { Tag: PickerFolder { IsFile: false } f })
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
        _items.SelectionChanged += (_, _) => UpdateChoice();
        _filter.TextChanged += (_, _) => Render();
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || string.IsNullOrEmpty(_filter.Text)) return;
            e.Handled = true;
            _filter.Text = "";
        };
        _path.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (FolderPicker.Normalize(_path.Text) is { } typed) OpenPlace(typed);
        };
        _choose.Click += (_, _) => Choose();
        _newFolder.Click += async (_, _) => await NewFolder();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(null);
        };

        var start = FolderPicker.Normalize(initial);
        Opened += async (_, _) =>
            await Navigate(start != null && (RemotePath.IsRemote(start) ? allowRemote : Directory.Exists(start)) ? start : KnownPaths.ThisPc);
        Closed += (_, _) =>
        {
            _load?.Cancel();
            if (_configChanged && App.Config != null) ConfigService.Save(App.Config); // zwinięte / rozwinięte sekcje jak w pasku głównego okna
        };
    }

    static ListBoxItem Item(PickerFolder f, string? tooltip, Control icon)
    {
        var row = new DockPanel();
        icon.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(icon);
        if (f.IsFile)
        {
            var size = Look.Text(Fmt.Size(f.Size), 12, muted: true);
            size.Margin = new Thickness(12, 0, 4, 0);
            size.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(size, Dock.Right);
            row.Children.Add(size);
        }
        row.Children.Add(new TextBlock { Text = f.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        // Pliki są widoczne, ale wybiera się folder: szare.
        var item = new ListBoxItem { Content = row, Tag = f, Padding = new Thickness(8, 4), Opacity = f.IsFile ? 0.55 : 1 };
        if (tooltip != null) ToolTip.SetTip(item, tooltip);
        return item;
    }

    /// <summary>Klik w pasku „Miejsca” (dysk, folder, przypięty, połączony serwer) albo ścieżka wpisana w pole.</summary>
    void OpenPlace(string path)
    {
        if (RemotePath.IsRemote(path) && !_allowRemote)
        {
            _status.Text = L.T("Tutaj można wybrać tylko folder na dysku.");
            return;
        }
        _ = Navigate(path);
    }

    async Task Navigate(string path)
    {
        _load?.Cancel();
        var cts = new CancellationTokenSource();
        _load = cts;
        _current = path;
        _path.Text = KnownPaths.IsThisPc(path) ? L.T("Ten komputer") : path;
        _up.IsEnabled = !KnownPaths.IsThisPc(path);
        _filter.Text = "";
        _all = new();
        _items.Items.Clear();
        _status.Text = L.T("Wczytuję…");
        UpdateChoice();
        try
        {
            if (KnownPaths.IsThisPc(path))
            {
                var mounts = await Task.Run(Mounts.List, cts.Token);
                if (cts.IsCancellationRequested) return;
                _all = mounts.Select(m => new PickerFolder(m.Name, m.Root)).ToList();
            }
            else
            {
                var list = await FolderPicker.ListAsync(path, App.Config.ShowHidden, includeFiles: true, cts.Token);
                if (cts.IsCancellationRequested) return;
                _all = list;
            }
            Render();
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

    /// <summary>Lista z filtrem „Szukaj w tym folderze”.</summary>
    void Render()
    {
        _items.Items.Clear();
        bool thisPc = KnownPaths.IsThisPc(_current);
        var shown = _all.Where(f => FolderPicker.Matches(f, _filter.Text)).ToList();
        foreach (var f in shown.Take(MaxRows))
        {
            Control icon = thisPc ? Look.Symbol(Look.Sym.HardDrive)
                : f.IsFile ? Look.Icon(Look.FileGeo, Look.BrushFor(null))
                : Look.Icon(Look.FolderGeo, Look.FolderBrush);
            _items.Items.Add(Item(f, thisPc ? f.Path : f.IsFile ? $"{f.Name}\n{Fmt.Size(f.Size)}" : null, icon));
        }
        int folders = shown.Count(f => !f.IsFile), files = shown.Count - folders;
        _status.Text = _all.Count == 0 ? L.T("Pusty folder.")
            : shown.Count == 0 ? L.T("Nic nie pasuje do wyszukiwania.")
            : shown.Count > MaxRows ? L.T($"Pokazano {MaxRows} z {shown.Count} elementów - zawęź wyszukiwaniem.")
            : thisPc ? ""
            : $"{folders} {L.Pl(folders, "folder", "foldery", "folderów")}, {files} {L.Pl(files, "plik", "pliki", "plików")}";
        UpdateChoice();
    }

    void GoUp()
    {
        if (KnownPaths.IsThisPc(_current)) return;
        var parent = FolderPicker.Parent(_current);
        // Korzeń systemu plików → Ten komputer; korzeń serwera zostaje (wyżej nic nie ma).
        if (parent == null && !RemotePath.IsRemote(_current)) parent = KnownPaths.ThisPc;
        if (parent != null) _ = Navigate(parent);
    }

    /// <summary>Zaznaczony podfolder, a bez zaznaczenia (albo przy zaznaczonym pliku) - bieżący folder.</summary>
    string? Target => _items.SelectedItem is ListBoxItem { Tag: PickerFolder { IsFile: false } f } ? f.Path : _current;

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
            foreach (var item in _items.Items.OfType<ListBoxItem>())
                if (item.Tag is PickerFolder f && f.Path == created)
                {
                    _items.SelectedItem = item;
                    _items.ScrollIntoView(item);
                }
        }
        catch (Exception ex)
        {
            _status.Text = L.T($"Nie udało się utworzyć folderu: {ex.Message}");
        }
    }
}
