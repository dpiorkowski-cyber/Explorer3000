using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Własne okno wyboru folderu (zamiast systemowego), wyglądem jak główne okno: po lewej ten sam pasek
/// „Miejsca” (rozwijane sekcje, Przypięte, a gdy wolno - Hosty z wyszukiwaniem), po prawej karta z zawartością
/// folderu (foldery, a pod nimi szare pliki - widać, co jest w środku), u góry ścieżka i „Szukaj w tym folderze”.
/// Dwuklik wchodzi do folderu, „Wybierz” zwraca zaznaczony podfolder albo bieżący folder. Logika w Core
/// (<see cref="FolderPicker"/>).
/// </summary>
public sealed class FolderPickerDialog : DialogBase
{
    /// <summary>Pokazuje okno; zwraca wybrany folder (ścieżka albo adres serwera) albo null.</summary>
    public static string? Pick(Window? owner, string title, string? initial = null, bool allowRemote = false)
    {
        var dlg = new FolderPickerDialog(title, initial, allowRemote) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg._result : null;
    }

    /// <summary>Najwięcej wierszy na liście (folder z dziesiątkami tysięcy plików nie zamula okna).</summary>
    const int MaxRows = 3000;

    readonly bool _allowRemote;
    readonly TextBox _path = new() { VerticalContentAlignment = VerticalAlignment.Center };
    readonly Wpf.Ui.Controls.TextBox _filter = new()
    {
        Width = 240, Margin = new Thickness(8, 0, 0, 0), PlaceholderText = L.T("Szukaj w tym folderze…"), ClearButtonEnabled = true,
        ToolTip = L.T("Pokazuje tylko elementy, których nazwa zawiera wpisany tekst (Esc czyści)"),
    };
    readonly Button _up = new() { MinWidth = 36, ToolTip = L.T("Folder nadrzędny (Backspace)") };
    readonly Sidebar _places;
    readonly ListBox _items = new();
    readonly ListMessage _message = new();
    readonly TextBlock _status = Pieces.Line("", 12, muted: true);
    readonly TextBlock _target = Pieces.Line("", 12, muted: true);
    readonly Button _choose = new() { Content = L.T("Wybierz"), MinWidth = 110, IsDefault = true };
    readonly Button _newFolder = new() { Content = L.T("Nowy folder…"), MinWidth = 110 };
    CancellationTokenSource? _load;
    List<PickerFolder> _all = new();
    string _current = KnownPaths.ThisPc;
    string? _result;
    bool _configChanged;

    FolderPickerDialog(string title, string? initial, bool allowRemote) : base(title, 980)
    {
        _allowRemote = allowRemote;
        Height = 640;
        MinHeight = 420;
        MinWidth = 720;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Strzałka znakiem z systemowej czcionki ikon: SymbolIcon w tym oknie zostawał czarny (nie brał koloru motywu
        // ani ustawionego wprost), a TextBlock dziedziczy kolor tekstu przycisku jak reszta okna.
        var upIcon = new TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14 }; // i18n: bez tłumaczenia
        upIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _up.Content = upIcon;
        _up.IsEnabledChanged += (_, _) => upIcon.SetResourceReference(TextBlock.ForegroundProperty, _up.IsEnabled ? "TextFillColorPrimaryBrush" : "TextFillColorDisabledBrush");
        var top = new DockPanel { Margin = new Thickness(14, 6, 14, 8) };
        DockPanel.SetDock(_up, Dock.Left);
        DockPanel.SetDock(_filter, Dock.Right);
        _up.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(_up);
        top.Children.Add(_filter);
        top.Children.Add(_path);
        _path.ToolTip = allowRemote ? L.T("Ścieżka folderu albo adres serwera (sftp://…); Enter przechodzi") : L.T("Ścieżka folderu; Enter przechodzi");

        // Pasek „Miejsca” z głównego okna (te same sekcje, zwijanie i kolejność), bez menu kontekstowych.
        _places = new Sidebar(App.Config, picker: true, hosts: allowRemote);
        _places.NavigateRequested += OpenPlace;
        _places.OpenInNewWorkspaceRequested += OpenPlace;
        _places.ConfigChanged += () => _configChanged = true;

        var lists = new Grid { Margin = new Thickness(10, 0, 14, 0) };
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270), MinWidth = 180 });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
        var splitter = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, Cursor = Cursors.SizeWE };
        Grid.SetColumn(splitter, 1);
        // Karta jak panel plików w głównym oknie (Sidebar ma własną kartę z marginesem 3 px - tu ten sam odstęp).
        _items.Background = Brushes.Transparent;
        _items.BorderThickness = new Thickness(0);
        var itemsCard = Card(new Grid { Children = { _items, _message } });
        itemsCard.Margin = new Thickness(0, 3, 0, 3);
        Grid.SetColumn(itemsCard, 2);
        lists.Children.Add(_places);
        lists.Children.Add(splitter);
        lists.Children.Add(itemsCard);
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_items, true);

        _status.Margin = new Thickness(16, 8, 14, 0);

        _choose.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _choose.Foreground = Look.OnAccent;
        _choose.HorizontalContentAlignment = _newFolder.HorizontalContentAlignment = HorizontalAlignment.Center;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new DockPanel { Margin = new Thickness(14, 12, 14, 16), LastChildFill = false };
        DockPanel.SetDock(_newFolder, Dock.Left);
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(_choose, Dock.Right);
        buttons.Children.Add(_newFolder);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_choose);
        _target.VerticalAlignment = VerticalAlignment.Center;
        _target.Margin = new Thickness(16, 0, 16, 0);
        buttons.LastChildFill = true;
        buttons.Children.Add(_target); // co zwróci „Wybierz”: bez zaznaczenia to otwarty folder

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(_status);
        root.Children.Add(lists);
        SetBody(root);

        _items.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && Visuals.FindAncestor<ListBoxItem>(d) is { Tag: PickerFolder { IsFile: false } f })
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
            if (e.Key != Key.Escape || _filter.Text.Length == 0) return;
            e.Handled = true;
            _filter.Text = "";
        };
        _path.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (FolderPicker.Normalize(_path.Text) is { } typed) OpenPlace(typed);
        };
        _up.Click += (_, _) => GoUp();
        _choose.Click += (_, _) => Choose();
        _newFolder.Click += (_, _) => _ = NewFolder();

        var start = FolderPicker.Normalize(initial);
        Loaded += (_, _) => _ = Navigate(start != null && (RemotePath.IsRemote(start) ? allowRemote : Directory.Exists(start)) ? start : KnownPaths.ThisPc);
        Closed += (_, _) =>
        {
            _load?.Cancel();
            if (_configChanged) ConfigService.Save(App.Config); // zwinięte / rozwinięte sekcje jak w pasku głównego okna
        };
    }

    static readonly ImageSource? FolderIcon = ShellInfo.Get("folder", true).Icon;

    static ListBoxItem Item(PickerFolder f, string? tooltip, ImageSource? icon)
    {
        var row = new DockPanel();
        if (icon != null)
            row.Children.Add(new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
        if (f.IsFile)
        {
            var size = new TextBlock { Text = Fmt.Size(f.Size), FontSize = 12, Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            size.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            DockPanel.SetDock(size, Dock.Right);
            row.Children.Add(size);
        }
        row.Children.Add(new TextBlock { Text = f.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return new ListBoxItem
        {
            Content = row, Tag = f, ToolTip = tooltip, Height = 28, Padding = new Thickness(8, 0, 8, 0),
            // Pliki są widoczne, ale wybiera się folder: szare i bez zaznaczenia.
            Opacity = f.IsFile ? 0.55 : 1, Focusable = !f.IsFile, IsHitTestVisible = true,
        };
    }

    /// <summary>Klik w pasku „Miejsca” (dysk, folder, przypięty, połączony serwer) albo ścieżka wpisana w pole.</summary>
    void OpenPlace(string path)
    {
        if (RemotePath.IsRemote(path) && !_allowRemote)
        {
            // układ: jedna linia o stałej wysokości
            _status.Text = L.T("Tu można wybrać tylko folder na dysku tego komputera, nie na serwerze. Wybierz dysk albo folder z listy po lewej.");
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
        bool done = false; // krótkie wczytywanie obywa się bez napisu, który by tylko mignął
        _path.Text = KnownPaths.IsThisPc(path) ? L.T("Ten komputer") : path;
        _up.IsEnabled = !KnownPaths.IsThisPc(path);
        _filter.Text = "";
        _all = new();
        _items.Items.Clear(); // układ: lista ma stałe miejsce
        _status.Text = ""; // układ: jedna linia o stałej wysokości
        _message.Hide();
        var late = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        late.Tick += (_, _) =>
        {
            late.Stop();
            if (!cts.IsCancellationRequested && !done) _message.Show(L.T("Wczytuję folder…"));
        };
        late.Start();
        UpdateChoice();
        try
        {
            if (KnownPaths.IsThisPc(path))
                _all = DriveList.Get().Where(d => !d.Locked).Select(d => new PickerFolder(d.DisplayName, d.Root)).ToList();
            else
            {
                var list = await FolderPicker.ListAsync(path, App.Config.ShowHidden, includeFiles: true, cts.Token);
                if (cts.IsCancellationRequested) return;
                _all = list;
            }
            done = true;
            Render();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            done = true;
            var actions = new List<Button> { Button(L.T("Spróbuj ponownie"), () => _ = Navigate(path)) };
            if (_up.IsEnabled) actions.Add(Button(L.T("Przejdź wyżej"), GoUp));
            var (title, why) = ex switch
            {
                RemoteCancelledException => (L.T("Połączenie anulowane"), ""),
                UnauthorizedAccessException => (L.T("Brak uprawnień do tego folderu"), L.T("Należy do innego użytkownika albo jest chroniony.")),
                DirectoryNotFoundException => (L.T("Takiego folderu nie ma"), L.T("Mógł zostać usunięty albo dysk jest odłączony.")),
                _ => (L.T("Nie da się otworzyć tego folderu"), SystemMessages.Explain(ex)),
            };
            _message.Show(title, why, actions.ToArray());
            UpdateChoice();
        }
    }

    /// <summary>Lista z filtrem „Szukaj w tym folderze”.</summary>
    void Render()
    {
        _items.Items.Clear(); // układ: lista ma stałe miejsce
        bool thisPc = KnownPaths.IsThisPc(_current);
        var shown = _all.Where(f => FolderPicker.Matches(f, _filter.Text)).ToList();
        foreach (var f in shown.Take(MaxRows))
        {
            var icon = thisPc ? ShellPathIcons.Get(f.Path) : f.IsFile ? ShellInfo.Get(f.Name, false).Icon : FolderIcon;
            _items.Items.Add(Item(f, thisPc ? f.Path : f.IsFile ? $"{f.Name}\n{Fmt.Size(f.Size)}" : null, icon));
        }
        int folders = shown.Count(f => !f.IsFile), files = shown.Count - folders;
        if (shown.Count > 0) _message.Hide();
        else if (_all.Count == 0) _message.Show(L.T("Folder jest pusty"), L.T("Możesz go wybrać albo utworzyć w nim nowy folder."));
        else _message.Show(L.T("Nic nie pasuje do wyszukiwania"), "", Button(L.T("Pokaż wszystko"), () => _filter.Text = ""));
        // układ: jedna linia o stałej wysokości
        _status.Text = shown.Count == 0 ? ""
            : shown.Count > MaxRows ? L.T($"Pokazano {MaxRows} z {shown.Count} elementów - zawęź wyszukiwaniem.")
            : thisPc ? ""
            : $"{folders} {L.Pl(folders, "folder", "foldery", "folderów")}, {files} {L.Pl(files, "plik", "pliki", "plików")}";
        UpdateChoice();
    }

    void GoUp()
    {
        if (KnownPaths.IsThisPc(_current)) return;
        var parent = FolderPicker.Parent(_current);
        // Korzeń dysku → Ten komputer; korzeń serwera zostaje (wyżej nic nie ma).
        if (parent == null && !RemotePath.IsRemote(_current)) parent = KnownPaths.ThisPc;
        if (parent != null) _ = Navigate(parent);
    }

    /// <summary>Zaznaczony podfolder, a bez zaznaczenia (albo przy zaznaczonym pliku) - bieżący folder.</summary>
    string? Target => _items.SelectedItem is ListBoxItem { Tag: PickerFolder { IsFile: false } f } ? f.Path : _current;

    void UpdateChoice()
    {
        var t = Target;
        var why = L.T("Najpierw wejdź na dysk albo do folderu");
        Pieces.Enable(_choose, FolderPicker.CanChoose(t), why);
        Pieces.Enable(_newFolder, !KnownPaths.IsThisPc(_current), why);
        // Powód szarych przycisków widać bez najeżdżania.
        _target.Text = _choose.IsEnabled ? L.F("Wybierasz: {0}", t!) : why; // układ: jedna linia o stałej wysokości
    }

    void Choose()
    {
        var t = Target;
        if (!FolderPicker.CanChoose(t)) return;
        _result = t;
        DialogResult = true;
    }

    bool Taken(string name) => _all.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>„Nowy folder”, a gdy taki już jest, „Nowy folder (2)” i dalej.</summary>
    string FreeName(string name)
    {
        var free = name;
        for (int n = 2; Taken(free); n++) free = $"{name} ({n})";
        return free;
    }

    async Task NewFolder()
    {
        if (KnownPaths.IsThisPc(_current)) return;
        var dlg = new InputDialog(L.T("Nowy folder"), L.T("Nazwa folderu:"), FreeName(L.T("Nowy folder")), ok: L.T("Utwórz"), check: text => NameRules.File(text, Taken)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var created = await FolderPicker.CreateAsync(_current, dlg.Value.Trim());
            await Navigate(_current);
            foreach (var item in _items.Items.OfType<ListBoxItem>())
                if (item.Tag is PickerFolder f && f.Path == created)
                {
                    _items.SelectedItem = item;
                    item.BringIntoView();
                }
        }
        catch (Exception ex)
        {
            if (ChoiceDialog.Retry(this, L.T("Nowy folder"), L.T($"Nie udało się utworzyć folderu:\n{ex.Message}") + "\n\n" + L.T("Sprawdź, czy możesz tu zapisywać, i spróbuj ponownie.")))
                await NewFolder();
        }
    }
}
