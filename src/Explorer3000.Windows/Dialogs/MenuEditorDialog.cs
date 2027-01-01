using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Edytor menu kontekstowego: kolejność, włączanie, pozycje z Windows, własne akcje, import/eksport.</summary>
public sealed class MenuEditorDialog : DialogBase
{
    const string DragFormat = "Explorer3000.MenuEntryIndex";

    MenuConfig _menu;
    readonly ListBox _list = new() { SelectionMode = SelectionMode.Single, AllowDrop = true };
    readonly TextBlock _preview = new() { FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, LineHeight = 20, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button _editCustom = new() { Content = L.T("Edytuj akcję…") };
    readonly Button _remove = new() { Content = L.T("Usuń z listy") };
    readonly Button _toAnalyst = new() { Content = L.T("Do / z podmenu analityka") };
    Point _dragStart;
    int _dragIndex = -1;

    public MenuConfig Result => _menu;

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public MenuEditorDialog(MenuConfig menu) : base(L.T("Edytor menu kontekstowego"), 1040)
    {
        _menu = menu;
        Height = 760;
        MinHeight = 560;
        MinWidth = 860;

        // --- lista
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled); // długa nazwa kończy się wielokropkiem
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.MouseDoubleClick += (_, _) =>
        {
            if (Selected is { Kind: MenuEntryKind.Custom }) EditCustom();
        };
        _list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragStart = e.GetPosition(_list);
            _dragIndex = _list.SelectedIndex;
            var item = Services.Visuals.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item != null) _dragIndex = _list.ItemContainerGenerator.IndexFromContainer(item);
        };
        _list.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragIndex < 0) return;
            if (Services.Visuals.FindAncestor<CheckBox>(e.OriginalSource as DependencyObject) != null) return;
            var p = e.GetPosition(_list);
            if (Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var from = _dragIndex;
            _dragIndex = -1;
            DragDrop.DoDragDrop(_list, new DataObject(DragFormat, from), DragDropEffects.Move);
        };
        _list.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        _list.Drop += (_, e) =>
        {
            if (e.Data.GetData(DragFormat) is not int from) return;
            var target = Services.Visuals.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            int to = target != null ? _list.ItemContainerGenerator.IndexFromContainer(target) : _menu.Entries.Count - 1;
            Move(from, to);
        };

        var listBorder = new Border { Child = _list, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        listBorder.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        // --- przyciski
        Button B(string text, Action action)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 6) };
            b.Click += (_, _) => action();
            return b;
        }

        var side = new StackPanel { Width = 230, Margin = new Thickness(12, 0, 0, 0) };
        side.Children.Add(B(L.T("▲  W górę"), () => MoveSelected(-1)));
        side.Children.Add(B(L.T("▼  W dół"), () => MoveSelected(+1)));
        side.Children.Add(B(L.T("Wstaw separator"), InsertSeparator));
        _toAnalyst.HorizontalAlignment = HorizontalAlignment.Stretch;
        _toAnalyst.Margin = new Thickness(0, 0, 0, 6);
        _toAnalyst.Click += (_, _) => ToggleAnalyst();
        side.Children.Add(_toAnalyst);
        _remove.HorizontalAlignment = HorizontalAlignment.Stretch;
        _remove.Margin = new Thickness(0, 0, 0, 16);
        _remove.Click += (_, _) => RemoveSelected();
        side.Children.Add(_remove);

        side.Children.Add(Label(L.T("Z menu Windows"), secondary: true, size: 12));
        side.Children.Add(B(L.T("Wczytaj z pliku…"), () => LoadFromWindows(background: false, folder: false)));
        side.Children.Add(B(L.T("Wczytaj z folderu…"), () => LoadFromWindows(background: false, folder: true)));
        side.Children.Add(B(L.T("Wczytaj z pustego miejsca…"), () => LoadFromWindows(background: true, folder: true)));

        side.Children.Add(new FrameworkElement { Height = 10 });
        side.Children.Add(Label(L.T("Własne akcje"), secondary: true, size: 12));
        side.Children.Add(B(L.T("Dodaj własną akcję…"), AddCustom));
        _editCustom.HorizontalAlignment = HorizontalAlignment.Stretch;
        _editCustom.Margin = new Thickness(0, 0, 0, 16);
        _editCustom.Click += (_, _) => EditCustom();
        side.Children.Add(_editCustom);

        side.Children.Add(Label(L.T("Konfiguracja"), secondary: true, size: 12));
        side.Children.Add(B(L.T("Eksportuj menu…"), Export));
        side.Children.Add(B(L.T("Importuj menu…"), Import));
        side.Children.Add(B(L.T("Przywróć domyślne"), ResetDefaults));

        // --- podgląd
        var previewBox = new Border
        {
            Child = new ScrollViewer { Content = _preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            Padding = new Thickness(12, 8, 12, 8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Width = 260,
            Margin = new Thickness(12, 0, 0, 0),
        };
        previewBox.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _preview.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var previewPanel = new DockPanel();
        var previewTitle = Label(L.T("Podgląd (kolejność pozycji)"), secondary: true, size: 12);
        previewTitle.Margin = new Thickness(12, 0, 0, 6);
        DockPanel.SetDock(previewTitle, Dock.Top);
        previewPanel.Children.Add(previewTitle);
        previewPanel.Children.Add(previewBox);

        // W niskim oknie przyciski przewijają się, zamiast chować pod dolną krawędzią.
        var sideScroll = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var center = new DockPanel();
        DockPanel.SetDock(previewPanel, Dock.Right);
        DockPanel.SetDock(sideScroll, Dock.Right);
        center.Children.Add(previewPanel);
        center.Children.Add(sideScroll);
        center.Children.Add(listBorder);

        var hint = Label(L.T("Zaznacz, co ma się pokazywać. Kolejność zmieniasz przeciąganiem albo strzałkami. Pozycje „Windows: …” pojawiają się tylko wtedy, gdy są w natywnym menu danego pliku; resztę zawsze znajdziesz w „Wszystkie opcje Windows ▸”."), secondary: true, size: 12);
        hint.Margin = new Thickness(0, 0, 0, 10);

        var ok = new Wpf.Ui.Controls.Button { Content = L.T("Zapisz"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, MinWidth = 110, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Anuluj"), IsCancel = true, MinWidth = 90 };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        footer.Children.Add(ok);
        footer.Children.Add(cancel);

        var body = new DockPanel { Margin = new Thickness(20, 4, 20, 20) };
        DockPanel.SetDock(hint, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(hint);
        body.Children.Add(footer);
        body.Children.Add(center);
        SetBody(body);

        Rebuild(0);
    }

    MenuEntry? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _menu.Entries.Count ? _menu.Entries[_list.SelectedIndex] : null;

    void Rebuild(int select)
    {
        _list.Items.Clear();
        foreach (var e in _menu.Entries)
        {
            var row = new DockPanel { LastChildFill = true };
            if (e.Kind != MenuEntryKind.Separator)
            {
                var cb = new CheckBox { IsChecked = e.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), MinWidth = 0 };
                var entry = e;
                cb.Click += (_, _) =>
                {
                    entry.Enabled = cb.IsChecked == true;
                    UpdatePreview();
                };
                row.Children.Add(cb);
            }
            var text = new TextBlock
            {
                Text = (e.InAnalystSubmenu ? "      ↳ " : "") + MenuCatalog.Describe(e, _menu),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty,
                e.Kind == MenuEntryKind.Separator ? "TextFillColorTertiaryBrush" : "TextFillColorPrimaryBrush");
            if (e.Kind == MenuEntryKind.Extra && MenuCatalog.Extras.TryGetValue(e.Id, out var x))
                text.ToolTip = x.Description;
            if (e.Kind == MenuEntryKind.Custom)
            {
                var c = _menu.CustomActions.FirstOrDefault(a => a.Id == e.Id);
                if (c != null) text.ToolTip = $"{c.Program} {c.Arguments}";
            }
            row.Children.Add(text);
            _list.Items.Add(new ListBoxItem { Content = row, Padding = new Thickness(8, 3, 8, 3) });
        }
        _list.SelectedIndex = Math.Clamp(select, -1, _list.Items.Count - 1);
        UpdateButtons();
        UpdatePreview();
    }

    void UpdateButtons()
    {
        var e = Selected;
        Pieces.Enable(_editCustom, e is { Kind: MenuEntryKind.Custom }, L.T("Zaznacz na liście własną akcję, żeby ją zmienić"));
        Pieces.Enable(_remove, e is { Kind: MenuEntryKind.Windows or MenuEntryKind.Custom or MenuEntryKind.Separator },
            L.T("Z listy można usunąć pozycję z menu Windows, własną akcję albo separator. Inne pozycje wyłączysz odznaczając je."));
        Pieces.Enable(_toAnalyst, e is { Kind: MenuEntryKind.Extra or MenuEntryKind.Custom },
            L.T("Do podmenu analityka można przenieść dodatkową pozycję programu albo własną akcję"));
    }

    void UpdatePreview()
    {
        var lines = new List<string>();
        var analyst = _menu.Entries.Where(e => e.Enabled && e.InAnalystSubmenu).ToList();
        bool lastSep = true;
        foreach (var e in _menu.Entries.Where(e => e.Enabled && !e.InAnalystSubmenu))
        {
            if (e.Kind == MenuEntryKind.Separator)
            {
                if (!lastSep) lines.Add("────────────");
                lastSep = true;
                continue;
            }
            lastSep = false;
            switch (e.Kind)
            {
                case MenuEntryKind.AnalystGroup:
                    if (analyst.Count == 0) continue;
                    lines.Add(L.T("Akcje analityka  ▸"));
                    foreach (var a in analyst) lines.Add("      " + PreviewLabel(a));
                    break;
                case MenuEntryKind.WindowsAll:
                    lines.Add(L.T("Wszystkie opcje Windows  ▸"));
                    break;
                default:
                    lines.Add(PreviewLabel(e));
                    break;
            }
        }
        lines.Add("────────────");
        lines.Add(L.T("Dostosuj to menu…"));
        // układ: podgląd przewija się w polu o stałej wielkości
        _preview.Text = string.Join("\n", lines);

        // Podgląd jak w prawdziwym menu: własna akcja samą nazwą, pozycja Windows ze znaczkiem.
        string PreviewLabel(MenuEntry e) => e.Kind switch
        {
            MenuEntryKind.Custom => _menu.CustomActions.FirstOrDefault(c => c.Id == e.Id)?.Name ?? e.Id,
            MenuEntryKind.Windows => "⊞ " + e.Id,
            _ => MenuCatalog.Describe(e, _menu),
        };
    }

    void Move(int from, int to)
    {
        if (from < 0 || from >= _menu.Entries.Count) return;
        to = Math.Clamp(to, 0, _menu.Entries.Count - 1);
        if (from == to) return;
        var e = _menu.Entries[from];
        _menu.Entries.RemoveAt(from);
        _menu.Entries.Insert(to, e);
        Rebuild(to);
    }

    void MoveSelected(int delta)
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        Move(i, i + delta);
    }

    void InsertSeparator()
    {
        int at = Math.Max(0, _list.SelectedIndex + 1);
        _menu.Entries.Insert(at, new MenuEntry { Kind = MenuEntryKind.Separator });
        Rebuild(at);
    }

    void ToggleAnalyst()
    {
        if (Selected is not { Kind: MenuEntryKind.Extra or MenuEntryKind.Custom } e) return;
        e.InAnalystSubmenu = !e.InAnalystSubmenu;
        Rebuild(_list.SelectedIndex);
    }

    void RemoveSelected()
    {
        if (Selected is not { } e) return;
        if (e.Kind == MenuEntryKind.Custom)
        {
            var name = _menu.CustomActions.FirstOrDefault(a => a.Id == e.Id)?.Name ?? "";
            if (!Pieces.Confirm(this, L.T("Edytor menu"), L.T($"Usunąć własną akcję „{name}”?"), L.T("Usuń")))
                return;
            _menu.CustomActions.RemoveAll(a => a.Id == e.Id);
        }
        else if (e.Kind is not (MenuEntryKind.Windows or MenuEntryKind.Separator))
        {
            return;
        }
        int i = _list.SelectedIndex;
        _menu.Entries.RemoveAt(i);
        Rebuild(Math.Min(i, _menu.Entries.Count - 1));
    }

    void AddCustom()
    {
        var dlg = new CustomActionDialog(new CustomAction()) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _menu.CustomActions.Add(dlg.Result);
        _menu.InsertCustomEntry(dlg.Result.Id);
        Rebuild(_menu.Entries.FindIndex(e => e.Kind == MenuEntryKind.Custom && e.Id == dlg.Result.Id));
    }

    void EditCustom()
    {
        if (Selected is not { Kind: MenuEntryKind.Custom } e) return;
        int idx = _menu.CustomActions.FindIndex(a => a.Id == e.Id);
        if (idx < 0) return;
        var dlg = new CustomActionDialog(_menu.CustomActions[idx]) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _menu.CustomActions[idx] = dlg.Result;
        Rebuild(_list.SelectedIndex);
    }

    void LoadFromWindows(bool background, bool folder)
    {
        string? path;
        if (folder)
        {
            path = FolderPickerDialog.Pick(this, background ? L.T("Wybierz folder (menu pustego miejsca)") : L.T("Wybierz przykładowy folder"));
        }
        else
        {
            var dlg = new OpenFileDialog { Title = L.T("Wybierz przykładowy plik (np. .exe, .zip, .txt)") };
            path = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (path == null) return;

        var labels = ShellContextMenu.ReadNativeLabels(this, new List<string> { path }, background);
        if (labels.Count == 0)
        {
            MessageBox.Show(this, L.T("Nie udało się odczytać menu Windows dla tego elementu.") + " " + L.T("Wybierz inny plik albo folder i spróbuj ponownie."), L.T("Edytor menu"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool IsOn(string label) => _menu.Entries.Any(e => e.Kind == MenuEntryKind.Windows &&
            string.Equals(ShellNative.NormalizeLabel(e.Id), label, StringComparison.CurrentCultureIgnoreCase));

        var picker = new WindowsItemsPicker(labels, IsOn, Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path) { Owner = this };
        if (picker.ShowDialog() != true) return;

        foreach (var (label, on) in picker.Choices)
        {
            bool was = IsOn(label);
            if (on && !was)
            {
                int at = _menu.Entries.FindLastIndex(e => e.Kind == MenuEntryKind.Windows);
                if (at < 0) at = _menu.Entries.FindIndex(e => e.Kind == MenuEntryKind.Extra) - 1;
                _menu.Entries.Insert(Math.Clamp(at + 1, 0, _menu.Entries.Count), new MenuEntry { Kind = MenuEntryKind.Windows, Id = label });
            }
            else if (!on && was)
            {
                _menu.Entries.RemoveAll(e => e.Kind == MenuEntryKind.Windows &&
                    string.Equals(ShellNative.NormalizeLabel(e.Id), label, StringComparison.CurrentCultureIgnoreCase));
            }
        }
        Rebuild(_list.SelectedIndex);
    }

    sealed class MenuExport
    {
        public string Format { get; set; } = "Explorer3000.Menu";
        public int Version { get; set; } = 1;
        public List<MenuEntry> Entries { get; set; } = new();
        public List<CustomAction> CustomActions { get; set; } = new();
    }

    void Export()
    {
        var dlg = new SaveFileDialog { Filter = L.T("Menu Explorer3000 (*.json)|*.json"), FileName = "explorer3000-menu.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var data = new MenuExport { Entries = _menu.Entries, CustomActions = _menu.CustomActions };
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(data, JsonOpts));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T($"Nie udało się zapisać pliku:\n{ex.Message}") + "\n\n" + L.T("Wybierz inny folder i zapisz jeszcze raz."), L.T("Eksport"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Import()
    {
        var dlg = new OpenFileDialog { Filter = L.T("Menu Explorer3000 (*.json)|*.json|Wszystkie pliki|*.*") };
        if (dlg.ShowDialog(this) != true) return;

        MenuExport? data;
        try
        {
            data = JsonSerializer.Deserialize<MenuExport>(File.ReadAllText(dlg.FileName), JsonOpts);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T($"To nie jest poprawny plik menu:\n{ex.Message}") + "\n\n" + L.T("Wybierz plik zapisany przez „Eksportuj menu…”."), L.T("Import"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (data == null || data.Format != "Explorer3000.Menu" || data.Entries.Count == 0)
        {
            MessageBox.Show(this, L.T("To nie jest plik menu Explorer3000.") + " " + L.T("Wybierz plik zapisany przez „Eksportuj menu…”."), L.T("Import"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Cudzy plik menu to w praktyce cudzy skrypt: pokaż wszystko, co będzie uruchamiane (przewijana lista).
        if (data.CustomActions.Count > 0)
        {
            if (new CommandListDialog(L.T("Import menu"),
                    L.T($"Import zastąpi obecne menu. Plik zawiera {data.CustomActions.Count} akcji uruchamiających programy:"),
                    MenuConfig.ImportPreview(data.CustomActions), L.T("Importuj tylko pliki z zaufanego źródła."), L.T("Importuj"))
                { Owner = this }.ShowDialog() != true) return;
        }
        else if (!Pieces.Confirm(this, L.T("Import menu"), L.T("Import zastąpi obecne menu.") + L.T("\n\nZaimportować?"), L.T("Importuj"), L.T("Anuluj"))) return;

        var imported = new MenuConfig
        {
            Entries = data.Entries,
            CustomActions = data.CustomActions,
            WindowsUsage = _menu.WindowsUsage,
            WindowsNever = _menu.WindowsNever,
        };
        imported.Normalize();
        _menu = imported;
        Rebuild(0);
    }

    void ResetDefaults()
    {
        if (!Pieces.Confirm(this, L.T("Edytor menu"), L.T("Przywrócić domyślne menu? Własne akcje zostaną zachowane."), L.T("Przywróć")))
            return;
        var def = MenuConfig.CreateDefault();
        def.CustomActions = _menu.CustomActions;
        def.WindowsUsage = _menu.WindowsUsage;
        def.WindowsNever = _menu.WindowsNever;
        def.Normalize();
        _menu = def;
        Rebuild(0);
    }
}

/// <summary>Zgoda na import menu z akcjami: cała lista poleceń do przewinięcia, domyślnie „Anuluj”.</summary>
public sealed class CommandListDialog : DialogBase
{
    /// <summary>Zgoda na coś, co wnosi programy do uruchamiania: pełna lista, domyślnie „Anuluj”.</summary>
    public CommandListDialog(string title, string intro, string commands, string? note, string accept) : base(title, 720)
    {
        SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(20, 8, 20, 16) };
        TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        body.Children.Add(Line(intro));
        // Pole tylko do odczytu: tekst da się zaznaczyć i skopiować, długie argumenty się zawijają.
        body.Children.Add(new TextBox
        {
            Text = commands, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Height = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 10),
        });
        if (note != null) body.Children.Add(Line(note));
        var ok = new Button { Content = accept, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Anuluj"), IsCancel = true, IsDefault = true, MinWidth = 90 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        SetBody(body);
    }
}

/// <summary>Lista pozycji z natywnego menu do zaznaczenia.</summary>
public sealed class WindowsItemsPicker : DialogBase
{
    readonly List<(string Label, CheckBox Box)> _boxes = new();

    public List<(string Label, bool On)> Choices => _boxes.Select(b => (b.Label, b.Box.IsChecked == true)).ToList();

    public WindowsItemsPicker(List<string> labels, Func<string, bool> isOn, string sample) : base(L.T("Pozycje z menu Windows"), 520)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = 760;

        var list = new StackPanel();
        foreach (var label in labels)
        {
            var cb = new CheckBox { Content = label, IsChecked = isOn(label), Margin = new Thickness(0, 2, 0, 2) };
            _boxes.Add((label, cb));
            list.Children.Add(cb);
        }

        var intro = Label(L.T($"Pozycje natywnego menu dla „{sample}”. Zaznaczone pojawią się w głównym menu, pozostałe zostaną w „Wszystkie opcje Windows ▸”."), secondary: true, size: 13);
        intro.Margin = new Thickness(0, 0, 0, 10);

        var ok = new Wpf.Ui.Controls.Button { Content = L.T("Zastosuj"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Anuluj"), IsCancel = true, MinWidth = 90 };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(ok);
        footer.Children.Add(cancel);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(intro);
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(footer);
        SetBody(body);
    }
}
