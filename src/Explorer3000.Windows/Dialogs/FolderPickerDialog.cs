using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Własne okno wyboru folderu (zamiast systemowego): po lewej Ten komputer / dyski, znane foldery, przypięte
/// i - gdy wolno - serwery z Hostów; po prawej podfoldery, u góry ścieżka. Dwuklik wchodzi do folderu,
/// „Wybierz” zwraca zaznaczony podfolder albo bieżący folder. Logika w Core (<see cref="FolderPicker"/>).
/// </summary>
public sealed class FolderPickerDialog : DialogBase
{
    /// <summary>Pokazuje okno; zwraca wybrany folder (ścieżka albo adres serwera) albo null.</summary>
    public static string? Pick(Window? owner, string title, string? initial = null, bool allowRemote = false)
    {
        var dlg = new FolderPickerDialog(title, initial, allowRemote) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg._result : null;
    }

    readonly bool _allowRemote;
    readonly TextBox _path = new() { VerticalContentAlignment = VerticalAlignment.Center };
    readonly Button _up = new() { Content = "↑", MinWidth = 36, ToolTip = L.T("Folder nadrzędny") };
    readonly ListBox _places = new() { BorderThickness = new Thickness(0) };
    readonly ListBox _folders = new() { BorderThickness = new Thickness(0) };
    readonly TextBlock _status = Label("", secondary: true, size: 12);
    readonly Button _choose = new() { Content = L.T("Wybierz"), MinWidth = 110, IsDefault = true };
    readonly Button _newFolder = new() { Content = L.T("Nowy folder…"), MinWidth = 110 };
    CancellationTokenSource? _load;
    string _current = KnownPaths.ThisPc;
    string? _result;
    bool _fillingPlaces;

    FolderPickerDialog(string title, string? initial, bool allowRemote) : base(title, 860)
    {
        _allowRemote = allowRemote;
        Height = 560;
        MinHeight = 380;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var top = new DockPanel { Margin = new Thickness(20, 6, 20, 8) };
        DockPanel.SetDock(_up, Dock.Left);
        _up.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(_up);
        top.Children.Add(_path);
        _path.ToolTip = allowRemote ? L.T("Ścieżka folderu albo adres serwera (sftp://…); Enter przechodzi") : L.T("Ścieżka folderu; Enter przechodzi");

        var lists = new Grid { Margin = new Thickness(20, 0, 20, 0) };
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Border Frame(UIElement child)
        {
            var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = child };
            b.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            return b;
        }
        var placesFrame = Frame(_places);
        var foldersFrame = Frame(_folders);
        Grid.SetColumn(foldersFrame, 2);
        lists.Children.Add(placesFrame);
        lists.Children.Add(foldersFrame);
        ScrollViewer.SetHorizontalScrollBarVisibility(_places, ScrollBarVisibility.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(_folders, ScrollBarVisibility.Disabled);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(20, 8, 20, 0);

        _choose.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _choose.Foreground = Brushes.White;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new DockPanel { Margin = new Thickness(20, 12, 20, 18), LastChildFill = false };
        DockPanel.SetDock(_newFolder, Dock.Left);
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(_choose, Dock.Right);
        buttons.Children.Add(_newFolder);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_choose);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(_status);
        root.Children.Add(lists);
        SetBody(root);

        FillPlaces();
        _places.SelectionChanged += (_, _) =>
        {
            if (!_fillingPlaces && _places.SelectedItem is ListBoxItem { Tag: PickerPlace p }) _ = OpenPlace(p);
        };
        _folders.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && Visuals.FindAncestor<ListBoxItem>(d) is { Tag: PickerFolder f })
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
        _up.Click += (_, _) => GoUp();
        _choose.Click += (_, _) => Choose();
        _newFolder.Click += (_, _) => _ = NewFolder();

        var start = FolderPicker.Normalize(initial);
        Loaded += (_, _) => _ = Navigate(start != null && (RemotePath.IsRemote(start) ? allowRemote : Directory.Exists(start)) ? start : KnownPaths.ThisPc);
        Closed += (_, _) => _load?.Cancel();
    }

    static readonly ImageSource? FolderIcon = ShellInfo.Get("folder", true).Icon;

    static ListBoxItem Item(string text, string? tooltip, object tag, UIElement? icon)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon != null)
        {
            if (icon is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(icon);
        }
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return new ListBoxItem { Content = row, Tag = tag, ToolTip = tooltip, Padding = new Thickness(8, 5, 8, 5) };
    }

    static UIElement? Image(ImageSource? src) => src == null ? null : new System.Windows.Controls.Image { Source = src, Width = 16, Height = 16 };

    static UIElement Symbol(Wpf.Ui.Controls.SymbolRegular s) => new Wpf.Ui.Controls.SymbolIcon { Symbol = s, FontSize = 16 };

    void FillPlaces()
    {
        _fillingPlaces = true;
        _places.Items.Clear();
        var drives = DriveList.Get().Where(d => !d.Locked).Select(d => new PickerPlace(PickerPlaceKind.Drive, d.DisplayName, d.Root));
        PickerPlaceKind? last = null;
        _places.Items.Add(Item(L.T("Ten komputer"), null, new PickerPlace(PickerPlaceKind.Drive, L.T("Ten komputer"), KnownPaths.ThisPc), Symbol(Wpf.Ui.Controls.SymbolRegular.Desktop24)));
        foreach (var p in FolderPicker.Places(App.Config, drives, _allowRemote))
        {
            if (last != null && last != p.Kind) _places.Items.Add(new Separator { Margin = new Thickness(6, 4, 6, 4) });
            last = p.Kind;
            UIElement? icon = p.Kind switch
            {
                PickerPlaceKind.Server => Symbol(Wpf.Ui.Controls.SymbolRegular.Server24),
                PickerPlaceKind.Pinned when RemotePath.IsRemote(p.Path) => Symbol(Wpf.Ui.Controls.SymbolRegular.Server24),
                _ => Image(ShellPathIcons.Get(p.Path)) ?? Image(FolderIcon),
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
                foreach (var d in DriveList.Get().Where(d => !d.Locked))
                    _folders.Items.Add(Item(d.DisplayName, d.Root, new PickerFolder(d.DisplayName, d.Root), Image(ShellPathIcons.Get(d.Root))));
            }
            else
            {
                var list = await FolderPicker.ListAsync(path, App.Config.ShowHidden, cts.Token);
                if (cts.IsCancellationRequested) return;
                foreach (var f in list) _folders.Items.Add(Item(f.Name, null, f, Image(FolderIcon)));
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
        // Korzeń dysku → Ten komputer; korzeń serwera zostaje (wyżej nic nie ma).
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
        _choose.ToolTip = _choose.IsEnabled ? t : null;
    }

    void Choose()
    {
        var t = Target;
        if (!FolderPicker.CanChoose(t)) return;
        _result = t;
        DialogResult = true;
    }

    async Task NewFolder()
    {
        if (KnownPaths.IsThisPc(_current)) return;
        var dlg = new InputDialog(L.T("Nowy folder"), L.T("Nazwa folderu:"), L.T("Nowy folder")) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var created = await FolderPicker.CreateAsync(_current, dlg.Value);
            await Navigate(_current);
            foreach (var item in _folders.Items.OfType<ListBoxItem>())
                if (item.Tag is PickerFolder f && f.Path == created)
                {
                    _folders.SelectedItem = item;
                    item.BringIntoView();
                }
        }
        catch (Exception ex)
        {
            _status.Text = L.T($"Nie udało się utworzyć folderu: {ex.Message}");
        }
    }
}
