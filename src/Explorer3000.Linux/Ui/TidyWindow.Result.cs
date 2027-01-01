using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Explorer3000.Linux.Ui;

/// <summary>Lista stron (raport i grupy), drzewo z decyzjami i wykonanie planu.</summary>
public sealed partial class TidyWindow
{
    static readonly IValueConverter KindGeometry = new FuncValueConverter<bool, Geometry>(file => file ? Look.FileGeo : Look.FolderGeo);
    static readonly IValueConverter KindBrush = new FuncValueConverter<bool, IBrush>(file => file ? Look.FileBrush : Look.FolderBrush);

    readonly ListBox _groups = new() { Width = 250, Margin = new Thickness(20, 0, 0, 0), Background = Brushes.Transparent };
    readonly TextBlock _hint = Steady.Lines(Look.Text("", 13, muted: true), 2);
    readonly TextBlock _warnings = Steady.Lines(Look.Text("", 13), 2);
    readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserSortColumns = false,
        CanUserResizeColumns = true,
        CanUserReorderColumns = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.None,
        SelectionMode = DataGridSelectionMode.Extended,
        RowHeight = 26,
    };
    readonly TextBlock _copyText = Steady.Line(Look.Text("", 14)), _moreText = Steady.Room(Look.Text("", 13), L.T($"i {999_999:N0} więcej"));
    readonly Button _copy = LinkButton(), _more = LinkButton();
    Slot _sameSlot = null!, _copySlot = null!, _moreSlot = null!;
    /// <summary>Gdzie leżą kopie zaznaczonego wiersza: ścieżka do pokazania w folderze i napis.</summary>
    IReadOnlyList<(string Path, string Text)> _copies = [];
    /// <summary>Miejsca kopii folderów: przy setkach tysięcy plików liczy się je raz.</summary>
    readonly Dictionary<TidyRow, IReadOnlyList<TidyCopyPlace>> _copyPlaces = new();
    CancellationTokenSource? _placing;
    readonly TextBlock _subject = Steady.Line(Look.Text("", 13, bold: true));
    Variants _view = null!;
    Control _list = null!;
    readonly TextBlock _totals = Steady.Line(Look.Text("", 14, bold: true)), _moveText = Steady.Line(Look.Text("", 14));
    readonly Notice _state = new(2);
    readonly Button _again = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Button _run = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Button _keep = DecisionButton(), _move = DecisionButton(), _moveElsewhere = DecisionButton(), _delete = DecisionButton(), _clear = DecisionButton();
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    TidyTree? _tree;
    TidyRequest? _request;
    bool _readOnly, _busy, _filling;
    string? _target;
    /// <summary>Oglądana grupa; null = raport.</summary>
    TidyGroup? _shownGroup;

    static Button DecisionButton() => new() { Padding = new Thickness(10, 5), Margin = new Thickness(0, 0, 6, 6) };

    static Button LinkButton() => new()
    {
        Padding = new Thickness(6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Foreground = Look.AccentText, Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    Control BuildResult()
    {
        _groups.ItemTemplate = new FuncDataTemplate<ITidyPage>((_, _) =>
        {
            var title = new TextBlock { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            title.Bind(TextBlock.TextProperty, new Binding(nameof(ITidyPage.Title)) { Mode = BindingMode.OneWay });
            var files = new TextBlock { FontSize = 12 };
            files.Bind(TextBlock.TextProperty, new Binding(nameof(ITidyPage.FilesText)) { Mode = BindingMode.OneWay });
            var decided = new TextBlock { FontSize = 12, Opacity = 0.75 };
            decided.Bind(TextBlock.TextProperty, new Binding(nameof(ITidyPage.DecidedText)) { Mode = BindingMode.OneWay });
            return new StackPanel { Margin = new Thickness(2, 4), Children = { title, files, decided } };
        });
        _groups.SelectionChanged += (_, _) =>
        {
            if (!_filling) ShowPage();
        };

        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Width = new DataGridLength(34),
            CanUserResize = false,
            CellTemplate = new FuncDataTemplate<TidyLine>((_, _) => CheckCell(), supportsRecycling: true),
        });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Nazwa"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 150,
            CellTemplate = new FuncDataTemplate<TidyLine>((_, _) => NameCell(), supportsRecycling: true),
        });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Decyzja"),
            Width = new DataGridLength(150),
            CellTemplate = new FuncDataTemplate<TidyLine>((_, _) =>
            {
                var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0), FontWeight = FontWeight.SemiBold };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(TidyLine.DecisionText)) { Mode = BindingMode.OneWay });
                // Kolor tylko dla usuwania: akcent zlewałby się z zaznaczonym wierszem.
                GridCells.Colored(t, nameof(TidyLine.Decision), d => d is TidyDecision { Action: TidyAction.Delete } ? Look.Error : Look.TextColor);
                return t;
            }, supportsRecycling: true),
        });
        _grid.Columns.Add(Right(L.T("Rozmiar"), nameof(TidyLine.SizeText), 90));
        _grid.Columns.Add(Right(L.T("Pliki"), nameof(TidyLine.FilesText), 65));
        _grid.Columns.Add(Right(L.T("Zmodyfikowano"), nameof(TidyLine.ModifiedText), 130));
        _grid.AddHandler(PointerPressedEvent, Grid_PointerPressed, RoutingStrategies.Tunnel);
        _grid.AddHandler(KeyDownEvent, Grid_KeyDown, RoutingStrategies.Tunnel);
        _grid.DoubleTapped += (_, e) =>
        {
            if (e.Source is not TextBlock { Tag: "toggle" } && (e.Source as Visual)?.FindAncestorOfType<CheckBox>(includeSelf: true) == null && LineOf(e.Source) is { } line) Activate(line);
        };
        _grid.SelectionChanged += (_, _) => ShowDetails();

        _keep.Click += (_, _) => Decide(new TidyDecision(TidyAction.Keep));
        _move.Click += (_, _) => _ = MoveAsync(ask: false);
        _moveElsewhere.Content = Look.Symbol(Look.Sym.ChevronDown, 12); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_moveElsewhere, L.T("Inny folder docelowy"));
        Avalonia.Automation.AutomationProperties.SetName(_moveElsewhere, L.T("Inny folder docelowy"));
        _moveElsewhere.Click += (_, _) => ShowTargets();
        _delete.Click += (_, _) => Decide(new TidyDecision(TidyAction.Delete));
        ToolTip.SetShowOnDisabled(_delete, true);
        _clear.Click += (_, _) => Decide(null);
        _keep.Content = L.T("Zostaw"); // układ: raz, przy budowaniu okna
        _delete.Content = L.T("Do kwarantanny"); // układ: raz, przy budowaniu okna
        _clear.Content = L.T("Bez decyzji"); // układ: raz, przy budowaniu okna
        ToolTip.SetTip(_keep, L.T("Zostaje, gdzie jest (klawisz 1)"));
        ToolTip.SetTip(_clear, L.T("Cofa decyzję (klawisz 0)"));
        // Nazwa folderu docelowego bywa dowolnie długa, więc przycisk ma stałą szerokość.
        _move.Content = _moveText; // układ: raz, przy budowaniu okna
        _move.Width = 210; // układ: raz, przy budowaniu okna
        _move.Margin = new Thickness(0, 0, 1, 6); // układ: raz, przy budowaniu okna
        var buttons = new WrapPanel { Children = { _keep, _move, _moveElsewhere, _delete, _clear } };
        var keys = Look.Text(L.T("Klawisze: 1 zostaw · 2 przenieś lub kopiuj · 3 do kwarantanny · 0 bez decyzji · X pole wyboru · spacja podgląd"), 12, muted: true);
        var decisions = new StackPanel { Margin = new Thickness(0, 6), Children = { buttons, _subject, keys } };

        _copy.Content = _copyText;
        _copy.HorizontalAlignment = HorizontalAlignment.Stretch; // link na całe miejsce: inna ścieżka go nie zmienia
        _copy.HorizontalContentAlignment = HorizontalAlignment.Left;
        _copy.Click += (_, _) => { if (_copies.Count > 0) MainWindow.Reveal(_copies[0].Path); };
        _more.Content = _moreText;
        _more.Click += (_, _) => ShowCopyMenu();
        var same = Look.Text(L.T("Kopie są w:"), 13, muted: true);
        same.VerticalAlignment = VerticalAlignment.Center;
        _sameSlot = new Slot(same);
        _copySlot = new Slot(_copy);
        _moreSlot = new Slot(_more);
        DockPanel.SetDock(_sameSlot, Dock.Left);
        DockPanel.SetDock(_moreSlot, Dock.Right);
        var details = new DockPanel { Height = 26, Margin = new Thickness(0, 6, 0, 0), Children = { _sameSlot, _moreSlot, _copySlot } };

        var list = new DockPanel();
        foreach (var c in new Control[] { _hint, decisions })
        {
            DockPanel.SetDock(c, Dock.Top);
            list.Children.Add(c);
        }
        DockPanel.SetDock(details, Dock.Bottom);
        list.Children.Add(details);
        list.Children.Add(_grid);
        _list = list;
        _view = new Variants(BuildReport(), list);
        var right = new DockPanel { Margin = new Thickness(16, 0, 20, 0) };
        DockPanel.SetDock(_warnings, Dock.Top);
        right.Children.Add(_warnings);
        right.Children.Add(_view);

        _run.Content = L.T("Wykonaj plan…"); // układ: raz, przy budowaniu okna
        _run.Classes.Add("accent");
        _run.Click += (_, _) => _ = RunPlanAsync();
        _again.Content = L.T("Przejrzyj ponownie"); // układ: raz, przy budowaniu okna
        _again.Click += (_, _) => _ = ScanAsync();
        var footer = new DockPanel { Margin = new Thickness(20, 6, 20, 14) };
        var summary = new DockPanel();
        foreach (var b in new[] { _run, _again })
        {
            DockPanel.SetDock(b, Dock.Right);
            summary.Children.Add(b);
        }
        Steady.SameWidthDigits(_totals);
        _totals.VerticalAlignment = VerticalAlignment.Center;
        summary.Children.Add(_totals);
        DockPanel.SetDock(summary, Dock.Top);
        _state.Margin = new Thickness(0, 6, 0, 0); // układ: raz, przy budowaniu okna
        footer.Children.Add(summary);
        footer.Children.Add(_state);

        _save.Tick += (_, _) => _ = SaveSoonAsync();

        var page = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        page.Children.Add(footer);
        DockPanel.SetDock(_groups, Dock.Left);
        page.Children.Add(_groups);
        page.Children.Add(right);
        return page;
    }

    static DataGridTemplateColumn Right(string header, string binding, double width) => new()
    {
        Header = header,
        Width = new DataGridLength(width),
        CellTemplate = new FuncDataTemplate<TidyLine>((_, _) =>
        {
            var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) };
            t.Bind(TextBlock.TextProperty, new Binding(binding) { Mode = BindingMode.OneWay });
            return t;
        }, supportsRecycling: true),
    };

    /// <summary>Pole wyboru: folder obejmuje wszystko, co jest pod nim. Kliknięte na jednym z podświetlonych wierszy zmienia je wszystkie.</summary>
    Control CheckCell()
    {
        var box = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0), Focusable = false };
        box.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(TidyLine.IsChecked)) { Mode = BindingMode.OneWay });
        box.Bind(Avalonia.Automation.AutomationProperties.NameProperty, new Binding(nameof(TidyLine.CheckName)) { Mode = BindingMode.OneWay });
        box.Click += (_, _) =>
        {
            if (box.DataContext is TidyLine line) ToggleChecks(line);
        };
        return box;
    }

    void ToggleChecks(TidyLine line)
    {
        if (_tree == null) return;
        var lines = Selected() is { Count: > 1 } many && many.Contains(line) ? many : [line];
        _tree.Check(lines, line.IsChecked != true);
        ShowEnabled();
        if (!_grid.IsKeyboardFocusWithin) _grid.Focus();
    }

    /// <summary>Wcięcie, ▸/▾, ikona, nazwa i szary opis rozpoznanych śmieci.</summary>
    static Control NameCell()
    {
        var dock = new DockPanel { Background = Brushes.Transparent };
        dock.Bind(ToolTip.TipProperty, new Binding(nameof(TidyLine.Tip)) { Mode = BindingMode.OneWay });
        void Left(Control c)
        {
            DockPanel.SetDock(c, Dock.Left);
            dock.Children.Add(c);
        }
        var indent = new Border();
        indent.Bind(WidthProperty, new Binding(nameof(TidyLine.Indent)) { Mode = BindingMode.OneWay });
        Left(indent);
        var chevron = new TextBlock
        {
            Tag = "toggle", Width = 18, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Foreground = Look.Muted, Cursor = new Cursor(StandardCursorType.Hand),
        };
        chevron.Bind(TextBlock.TextProperty, new Binding(nameof(TidyLine.Glyph)) { Mode = BindingMode.OneWay });
        Left(chevron);
        var icon = new AvPath { Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 7, 0) };
        icon.Bind(AvPath.DataProperty, new Binding(nameof(TidyLine.IsFile)) { Converter = KindGeometry, Mode = BindingMode.OneWay });
        icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new Binding(nameof(TidyLine.IsFile)) { Converter = KindBrush, Mode = BindingMode.OneWay });
        Left(icon);
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        name.Bind(TextBlock.TextProperty, new Binding(nameof(TidyLine.Name)) { Mode = BindingMode.OneWay });
        Left(name);
        var note = new TextBlock { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 6, 0) };
        note.Bind(TextBlock.TextProperty, new Binding(nameof(TidyLine.NoteText)) { Mode = BindingMode.OneWay });
        dock.Children.Add(note);
        return dock;
    }

    // =====================================================================
    // Wynik przeglądu
    // =====================================================================

    void ShowResult(TidyReport report, TidyDecisions decisions)
    {
        var (index, readOnly) = (report.Index, report.ReadOnly);
        _request = index.Request;
        _tree = new TidyTree(index, decisions);
        _copyPlaces.Clear();
        _readOnly = readOnly;
        _target ??= decisions.Targets().FirstOrDefault();

        var warnings = new List<string>();
        if (readOnly) warnings.Add(L.T("Folder jest tylko do odczytu: pliki można z niego kopiować, ale nie da się w nim nic usunąć."));
        if (index.Denied > 0) warnings.Add(L.T($"Nie udało się przeczytać folderów: {index.Denied:N0}. Nie ma ich na liście."));
        if (index.Unreadable > 0) warnings.Add(L.T($"Nie udało się przeczytać plików: {index.Unreadable:N0}. Program traktuje je tak, jakby nie miały kopii."));
        if (index.UnusedLists.Count > 0) warnings.Add(L.T($"Te listy sum nie pasują do przeglądanych folderów: {string.Join(", ", index.UnusedLists.Select(l => PathUtil.Printable(Path.GetFileName(l))))}"));
        _warnings.Text = string.Join('\n', warnings.Select(w => "⚠ " + w));
        _warnings.IsVisible = warnings.Count > 0; // układ: zmienia się tylko razem z całą stroną, po nowym przeglądzie
        _warnings.Foreground = Look.Warning;

        ShowReport(report);
        _grid.ItemsSource = _tree.Lines;
        _filling = true;
        _groups.ItemsSource = _tree.Groups.Prepend<ITidyPage>(new TidyReportLine(report)).ToList();
        _groups.SelectedIndex = Math.Max(0, _tree.Groups.ToList().FindIndex(g => g.Group == _shownGroup) + 1);
        _filling = false;
        ShowPage();
        ShowMoveButton();
        ShowTotals();
        ShowOnly(_result);
        Dispatcher.UIThread.Post(() => { if (_shownGroup == null) _groups.Focus(); else _grid.Focus(); }, DispatcherPriority.Input);
    }

    /// <summary>Raport albo lista jednej grupy, według wyboru po lewej.</summary>
    void ShowPage()
    {
        _shownGroup = (_groups.SelectedItem as TidyGroupLine)?.Group;
        if (_shownGroup is { } group) ShowGroup(group);
        else _view.Show(_view.All.First(v => v != _list));
    }

    void ShowGroup(TidyGroup group)
    {
        if (_tree == null) return;
        _view.Show(_list);
        _tree.Show(group);
        _hint.Text = _tree.Index.Hint(group);
        Select(_tree.Lines[0]);
    }

    void Select(TidyLine line)
    {
        _grid.SelectedItem = line;
        _grid.ScrollIntoView(line, null);
    }

    List<TidyLine> Selected() => ((IList?)_grid.SelectedItems)?.OfType<TidyLine>().ToList() ?? [];

    static TidyLine? LineOf(object? source) => (source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext as TidyLine;

    /// <summary>Pod listą: gdzie leżą takie same kopie zaznaczonego pliku albo folderu.</summary>
    void ShowDetails()
    {
        ShowEnabled();
        _placing?.Cancel();
        _placing = null;
        if (_tree == null || Selected() is not [{ Row: var row }]) ShowCopies([]);
        else if (row.File is { } file) ShowCopies(_tree.Index.CopiesOf(file).Select(c => (c, PathUtil.Printable(c))).ToList());
        else if (row.Group is not (TidyGroup.Same or TidyGroup.SameHere)) ShowCopies([]);
        else if (_copyPlaces.TryGetValue(row, out var known)) ShowCopies(known.Select(p => (p.Path, p.Text)).ToList());
        else _ = FindCopyPlacesAsync(row);
    }

    async Task FindCopyPlacesAsync(TidyRow row)
    {
        var cts = _placing = new CancellationTokenSource();
        ShowCopies([]);
        var index = _tree!.Index;
        try
        {
            var places = await Task.Run(() => index.CopyPlaces(row, cts.Token), cts.Token);
            _copyPlaces[row] = places;
            if (!_closed && _placing == cts) ShowCopies(places.Select(p => (p.Path, p.Text)).ToList());
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_placing == cts) _placing = null;
            cts.Dispose();
        }
    }

    void ShowCopies(IReadOnlyList<(string Path, string Text)> copies)
    {
        _copies = copies;
        _sameSlot.Shown = _copySlot.Shown = _copies.Count > 0;
        _moreSlot.Shown = _copies.Count > 1;
        _copyText.Text = _copies.Count > 0 ? _copies[0].Text : "";
        _moreText.Text = _copies.Count > 1 ? L.T($"i {_copies.Count - 1:N0} więcej") : "";
        ToolTip.SetTip(_copy, _copies.Count > 0 ? L.T($"Pokaż w folderze: {PathUtil.Printable(_copies[0].Path)}") : null);
        ToolTip.SetTip(_more, L.T("Pokaż wszystkie kopie"));
    }

    void ShowCopyMenu()
    {
        var menu = new ContextMenu();
        foreach (var (path, text) in _copies.Take(50))
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            item.Click += (_, _) => MainWindow.Reveal(path);
            menu.Items.Add(item);
        }
        menu.Open(_more);
    }

    /// <summary>Czego dotyczy decyzja: pól wyboru albo podświetlonych wierszy. W podglądzie zawsze tego, co widać.</summary>
    IReadOnlyList<TidyLine> Subject() => _tree == null ? [] : _quickLook.IsOpen ? Selected() : _tree.Subject(Selected());

    void ShowEnabled()
    {
        bool can = _tree != null && !_busy && Subject().Count > 0;
        var why = _busy ? L.T("Poczekaj, aż skończy się wykonywanie planu.") : L.T("Najpierw zaznacz pole wyboru albo wiersz na liście.");
        _subject.Text = _tree?.SubjectText(Selected()) ?? "";
        foreach (var b in new[] { _keep, _move, _moveElsewhere, _clear }) Pieces.Enable(b, can, why);
        if (!_readOnly) ToolTip.SetTip(_delete, L.T("Do kwarantanny, z której można pliki przywrócić (klawisz 3)"));
        Pieces.Enable(_delete, can && !_readOnly, _readOnly ? L.T("Z tego folderu nie da się nic usunąć, bo jest tylko do odczytu.") : why);
        ShowModelButtons();
    }

    void ShowMoveButton()
    {
        var name = _target == null ? null : PathUtil.Printable(PathUtil.DisplayName(_target));
        _moveText.Text = (_readOnly, name) switch
        {
            (false, null) => L.T("Przenieś do…"),
            (false, _) => L.T($"Przenieś do „{name}”"),
            (true, null) => L.T("Kopiuj do…"),
            (true, _) => L.T($"Kopiuj do „{name}”"),
        };
        Avalonia.Automation.AutomationProperties.SetName(_move, _moveText.Text);
        ToolTip.SetTip(_move, _target == null ? L.T("Pyta o folder (klawisz 2)") : L.T($"{PathUtil.Printable(_target)} (klawisz 2)"));
        ShowEnabled();
    }

    void ShowTotals()
    {
        if (_tree == null) return;
        var t = _tree.Decisions.Totals();
        var parts = new List<string>();
        if (t.Move > 0) parts.Add(_readOnly ? L.T($"Do skopiowania: {t.Move:N0} ({Fmt.Size(t.MoveSize)})") : L.T($"Do przeniesienia: {t.Move:N0} ({Fmt.Size(t.MoveSize)})"));
        if (t.Delete > 0 && !_readOnly) parts.Add(L.T($"Do kwarantanny: {t.Delete:N0} ({Fmt.Size(t.DeleteSize)})"));
        _totals.Text = parts.Count > 0 ? string.Join(" · ", parts) : L.T("Plan jest pusty");
        Pieces.Enable(_run, !_busy && parts.Count > 0, _busy ? L.T("Plan jest właśnie wykonywany.") : L.T("Plan jest pusty. Wybierz przy plikach, co z nimi zrobić."));
    }

    // =====================================================================
    // Decyzje
    // =====================================================================

    void Decide(TidyDecision? decision)
    {
        if (_tree == null || _busy || Subject() is not { Count: > 0 } lines) return;
        if (decision is { Action: TidyAction.Delete } && _readOnly) return;
        _tree.Decide(lines, decision);
        if (!_quickLook.IsOpen) _tree.Uncheck(); // decyzja zapadła: następna nie ma ich objąć przez przypadek
        ShowTotals();
        ShowEnabled();
        _save.Stop();
        _save.Start();
    }

    /// <summary>Decyzja z klawiatury: jak przycisk, a potem przechodzi do następnego wiersza.</summary>
    bool DecisionKey(KeyEventArgs e)
    {
        if (_tree == null || e.KeyModifiers != KeyModifiers.None || _pages.Current != _result || _shownGroup == null) return false;
        bool advance = _quickLook.IsOpen || _tree.Checked.Count == 0; // po decyzji o polach wyboru zostajemy, gdzie byliśmy
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1:
                Decide(new TidyDecision(TidyAction.Keep));
                break;
            case Key.D2 or Key.NumPad2:
                e.Handled = true;
                _ = MoveAsync(ask: false, advance);
                return true;
            case Key.D3 or Key.NumPad3 or Key.Delete:
                Decide(new TidyDecision(TidyAction.Delete));
                break;
            case Key.D0 or Key.NumPad0:
                Decide(null);
                break;
            default:
                return false;
        }
        e.Handled = true;
        if (advance) Advance();
        return true;
    }

    void Advance()
    {
        if (_tree != null && Selected() is [{ } only] && _tree.Next(only) is { } next) Select(next);
        if (_quickLook.IsOpen) Preview();
    }

    async Task MoveAsync(bool ask, bool advance = false)
    {
        if (_tree == null || _busy || Subject().Count == 0) return;
        if ((ask || _target == null) && !await PickTargetAsync()) return;
        Decide(new TidyDecision(TidyAction.Move, _target));
        if (advance) Advance();
    }

    async Task<bool> PickTargetAsync()
    {
        var picked = await FolderPickerWindow.PickAsync(this, _readOnly ? L.T("Dokąd skopiować") : L.T("Dokąd przenieść"), _target ?? _places.FirstOrDefault() ?? HomeFolder);
        if (picked == null) return false;
        picked = PathUtil.Normalize(picked);
        if (PathUtil.IsSameOrInside(picked, _source))
        {
            _state.Warn(L.T("Wybierz folder poza porządkowanym. To, co ma zostać w tym folderze, oznacz jako „Zostaw”."),
                (L.T("Wybierz inny…"), () => _ = MoveAsync(ask: true)));
            return false;
        }
        _target = picked;
        ShowMoveButton();
        return true;
    }

    void ShowTargets()
    {
        var menu = new ContextMenu();
        foreach (var target in (_tree?.Decisions.Targets() ?? []).Union(_target == null ? [] : [_target], PathUtil.Comparer).Take(10))
        {
            var item = new MenuItem { Header = new TextBlock { Text = PathUtil.Printable(target) } };
            item.Click += (_, _) =>
            {
                _target = target;
                ShowMoveButton();
                _ = MoveAsync(ask: false);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var other = new MenuItem { Header = L.T("Inny folder…") };
        other.Click += (_, _) => _ = MoveAsync(ask: true);
        menu.Items.Add(other);
        menu.Open(_moveElsewhere);
    }

    async Task SaveSoonAsync()
    {
        _save.Stop();
        if (_tree == null) return;
        var write = _tree.Decisions.PrepareSave();
        try
        {
            await Task.Run(write);
            _state.Info(L.T("Decyzje zapisane, można dokończyć kiedy indziej"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { NotSaved(ex); }
    }

    /// <summary>Przed zamknięciem, nowym przeglądem i wykonaniem.</summary>
    void SaveNow(bool always = false)
    {
        if (!_save.IsEnabled && !always) return;
        _save.Stop();
        try
        {
            _tree?.Decisions.Save();
            if (always) _state.Clear();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { NotSaved(ex); }
    }

    void NotSaved(Exception ex)
    {
        var text = L.T($"Nie udało się zapisać decyzji: {SystemMessages.Explain(ex.Message)}");
        _state.Error(text, (L.T("Spróbuj ponownie"), () => SaveNow(always: true)));
        if (_closed) App.Ops.Warn(text);
    }

    // =====================================================================
    // Mysz, klawiatura i menu
    // =====================================================================

    void Grid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (LineOf(e.Source) is not { } line) return;
        var props = e.GetCurrentPoint(_grid).Properties;
        if (props.IsRightButtonPressed)
        {
            e.Handled = true;
            if (!Selected().Contains(line)) _grid.SelectedItem = line;
            _grid.Focus();
            ShowMenu(line);
        }
        else if (props.IsLeftButtonPressed && e.Source is TextBlock { Tag: "toggle" })
        {
            e.Handled = true;
            Toggle(line);
        }
    }

    void Toggle(TidyLine line)
    {
        _tree?.Toggle(line);
        Select(line);
        _grid.Focus();
    }

    void Activate(TidyLine line)
    {
        if (line.CanExpand) Toggle(line);
        else _ = OpenWith.OpenAsync(line.Row.FullPath);
    }

    void Grid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_tree == null || DecisionKey(e) || _grid.SelectedItem is not TidyLine line) return;
        switch (e.Key)
        {
            case Key.Right when line.CanExpand && !line.IsExpanded:
                _tree.Expand(line);
                Select(line);
                break;
            case Key.Right when line.IsExpanded:
                if (_tree.Lines.IndexOf(line) + 1 is var i && i < _tree.Lines.Count) Select(_tree.Lines[i]);
                break;
            case Key.Left when line.IsExpanded:
                _tree.Collapse(line);
                Select(line);
                break;
            case Key.Left when line.Parent != null:
                Select(line.Parent);
                break;
            case Key.Home or Key.End when e.KeyModifiers == KeyModifiers.None: // sama siatka chodzi tymi klawiszami po kolumnach
                Select(e.Key == Key.Home ? _tree.Lines[0] : _tree.Lines[^1]);
                break;
            case Key.Enter:
                Activate(line);
                break;
            case Key.Space:
                Preview();
                break;
            case Key.X when e.KeyModifiers == KeyModifiers.None:
                ToggleChecks(line);
                break;
            case Key.C when e.KeyModifiers == KeyModifiers.Control:
                _ = Clipboard?.SetTextAsync(string.Join('\n', Selected().Select(l => l.Row.FullPath)));
                break;
            case Key.Apps:
                ShowMenu(line);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void Preview() => _quickLook.Open(Step, () =>
    {
        if (_grid.SelectedItem is TidyLine line) _ = OpenWith.OpenAsync(line.Row.FullPath);
    }, () => _grid.Focus());

    FileItem? Step(int by)
    {
        if (_tree == null || _grid.SelectedItem is not TidyLine line) return null;
        if (by != 0 && _tree.Lines.IndexOf(line) + by is var i && i >= 0 && i < _tree.Lines.Count) Select(line = _tree.Lines[i]);
        return new FileItem
        {
            Name = Path.GetFileName(line.Row.FullPath),
            FullPath = line.Row.FullPath,
            IsDirectory = !line.IsFile,
            Modified = line.Row.Modified,
            Size = line.IsFile ? line.Row.Size : null,
        };
    }

    void ShowMenu(TidyLine line)
    {
        var menu = new ContextMenu();
        void Add(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture != null) item.InputGesture = KeyGesture.Parse(gesture);
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (line.IsFile)
        {
            Add(L.T("Otwórz"), () => Activate(line), gesture: "Enter");
            Add(L.T("Podgląd"), Preview, gesture: "Space");
        }
        Add(L.T("Pokaż w folderze"), () => MainWindow.Reveal(line.Row.FullPath));
        if (line.Row.File is { } file && _tree!.Index.CopiesOf(file) is [var copy, ..]) Add(L.T("Pokaż taką samą kopię"), () => MainWindow.Reveal(copy));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = new TextBlock { Text = _tree!.SubjectText(Selected()) }, IsEnabled = false });
        Add(L.T("Zostaw"), () => Decide(new TidyDecision(TidyAction.Keep)), !_busy);
        Add(_readOnly ? L.T("Kopiuj do…") : L.T("Przenieś do…"), () => _ = MoveAsync(ask: true), !_busy);
        Add(_readOnly ? L.T("Do kwarantanny (folder jest tylko do odczytu)") : L.T("Do kwarantanny"), () => Decide(new TidyDecision(TidyAction.Delete)), !_busy && !_readOnly);
        Add(L.T("Bez decyzji"), () => Decide(null), !_busy);
        menu.Open(_grid);
    }

    // =====================================================================
    // Wykonanie
    // =====================================================================

    void SetBusy(bool busy)
    {
        _busy = busy;
        var why = L.T("Poczekaj, aż skończy się wykonywanie planu.");
        foreach (var b in new[] { _change, _quarantine, _again }) Pieces.Enable(b, !busy, why);
        ShowEnabled();
        ShowTotals();
    }

    async Task RunPlanAsync()
    {
        if (_tree == null || _request == null || _busy) return;
        var (index, decisions) = (_tree.Index, _tree.Decisions);
        SaveNow(always: true); // zanim cokolwiek się ruszy
        SetBusy(true);
        bool rescan = false;
        try
        {
            _state.Info(L.T("Sprawdzam, czy nic się nie zmieniło od przeglądu…"));
            using var cts = _cts = new CancellationTokenSource();
            TidyPlan plan;
            string text;
            string? details;
            try
            {
                plan = await Task.Run(() => TidyPlan.Prepare(index, decisions, DateTime.Now, cts.Token));
                (text, details) = await Task.Run(plan.Question);
            }
            finally { _cts = null; }
            if (_closed) return;
            _state.Clear();
            if (plan.Jobs.Count == 0)
            {
                await Dialogs.Info(this, L.T("Porządki"), text.Length > 0 ? text : L.T("Nie ma nic do zrobienia."));
                rescan = plan.Changed.Count > 0;
                return;
            }
            if (!await Dialogs.Confirm(this, L.T("Wykonać plan?"), text, L.T("Wykonaj"), L.T("Anuluj"), details)) return;

            _state.Info(L.T("Wykonuję plan. Postęp pokazuje okno operacji (Ctrl+J w głównym oknie)."));
            var done = await App.Ops.TidyAsync(plan, index.Request.Source);
            rescan = done != null;
            if (done == null) return;
            Finished(done);
            // Z obrazu dysku nic nie znika: dopiero po porównaniu z celem widać, co jest już skopiowane.
            if (_readOnly)
                foreach (var target in done.Jobs.Select(j => j.Job.Target).Where(Directory.Exists))
                    if (!_places.Any(p => PathUtil.IsSameOrInside(target, p))) _places.Add(target);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { PlanFailed(ex.Message); }
        finally
        {
            if (!_closed) SetBusy(false);
        }
        if (rescan && !_closed)
        {
            FillRows();
            await ScanAsync();
        }
    }

    void PlanFailed(string why)
    {
        var text = L.T($"Nie udało się wykonać planu: {SystemMessages.Explain(why)}");
        ErrorLog.WriteShown(text);
        if (_closed) App.Ops.Warn(text);
        else _state.Error(text, (L.T("Spróbuj ponownie"), () => _ = RunPlanAsync()), (L.T("Przejrzyj ponownie"), () => _ = ScanAsync()));
    }

    void Finished(TidyDone done)
    {
        var text = done.Cancelled ? L.T("Porządki przerwane.") : done.Errors > 0 ? L.T($"Porządki wykonane, błędy: {done.Errors:N0}.") : L.T("Porządki wykonane.");
        var full = text + (done.Report != null ? L.T(" Szczegóły są w raporcie, a Ctrl+Z w głównym oknie cofa zmiany.") : "");
        var actions = done.Report == null ? Array.Empty<(string, Action)>() : [(L.T("Pokaż raport"), () => _ = OpenWith.OpenAsync(done.Report!))];
        if (done.Errors > 0 || done.Cancelled) _state.Warn(full, actions);
        else _state.Ok(full, actions);
        if (_closed) App.Ops.Notify(text, done.Report == null ? null : L.T("Pokaż raport"), () => _ = OpenWith.OpenAsync(done.Report!));
    }
}
