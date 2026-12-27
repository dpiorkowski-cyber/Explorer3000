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

/// <summary>Grupy, drzewo z decyzjami i wykonanie planu.</summary>
public sealed partial class TidyWindow
{
    static readonly IValueConverter KindGeometry = new FuncValueConverter<bool, Geometry>(file => file ? Look.FileGeo : Look.FolderGeo);
    static readonly IValueConverter KindBrush = new FuncValueConverter<bool, IBrush>(file => file ? Look.FileBrush : Look.FolderBrush);
    // Kolor tylko dla usuwania: akcent zlewałby się z zaznaczonym wierszem.
    static readonly IValueConverter DecisionBrush = new FuncValueConverter<TidyDecision?, object?>(d => d is { Action: TidyAction.Delete } ? Look.Error : Look.TextColor);
    static readonly IValueConverter HintStyle = new FuncValueConverter<TidyHint?, FontStyle>(h => h == null ? FontStyle.Normal : FontStyle.Italic);
    static readonly IValueConverter HintWeight = new FuncValueConverter<TidyHint?, FontWeight>(h => h == null ? FontWeight.SemiBold : FontWeight.Normal);

    readonly ListBox _groups = new() { Width = 270, Margin = new Thickness(20, 0, 0, 0), Background = Brushes.Transparent };
    readonly TextBlock _hint = Look.Text("", 13, muted: true);
    readonly TextBlock _warnings = Look.Text("", 13);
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
    readonly StackPanel _details = new() { Orientation = Orientation.Horizontal, Height = 26, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _totals = Look.Text("", 14, bold: true);
    readonly TextBlock _state = Look.Text("", 13, muted: true);
    readonly Button _report = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsVisible = false };
    readonly Button _run = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Button _keep = DecisionButton(), _move = DecisionButton(), _moveElsewhere = DecisionButton(), _delete = DecisionButton(), _clear = DecisionButton();
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    TidyTree? _tree;
    TidyRequest? _request;
    bool _readOnly, _busy, _filling;
    string? _target, _reportPath;

    static Button DecisionButton() => new() { Padding = new Thickness(10, 5), Margin = new Thickness(0, 0, 6, 0) };

    Control BuildResult()
    {
        _groups.ItemTemplate = new FuncDataTemplate<TidyGroupLine>((_, _) =>
        {
            var title = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            title.Bind(TextBlock.TextProperty, new Binding(nameof(TidyGroupLine.Title)) { Mode = BindingMode.OneWay });
            var files = new TextBlock { FontSize = 12 };
            files.Bind(TextBlock.TextProperty, new Binding(nameof(TidyGroupLine.FilesText)) { Mode = BindingMode.OneWay });
            var decided = new TextBlock { FontSize = 12, Opacity = 0.75 };
            decided.Bind(TextBlock.TextProperty, new Binding(nameof(TidyGroupLine.DecidedText)) { Mode = BindingMode.OneWay });
            return new StackPanel { Margin = new Thickness(2, 4), Children = { title, files, decided } };
        });
        _groups.SelectionChanged += (_, _) =>
        {
            if (!_filling && _groups.SelectedItem is TidyGroupLine g) ShowGroup(g.Group);
        };

        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Nazwa"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 260,
            CellTemplate = new FuncDataTemplate<TidyLine>((_, _) => NameCell(), supportsRecycling: true),
        });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Decyzja"),
            Width = new DataGridLength(190),
            CellTemplate = new FuncDataTemplate<TidyLine>((_, _) =>
            {
                var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(TidyLine.DecisionText)) { Mode = BindingMode.OneWay });
                t.Bind(TextBlock.ForegroundProperty, new Binding(nameof(TidyLine.Decision)) { Mode = BindingMode.OneWay, Converter = DecisionBrush });
                // Podpowiedź modelu to jeszcze nie decyzja, więc nie wygląda jak ona.
                t.Bind(TextBlock.FontStyleProperty, new Binding(nameof(TidyLine.ShownHint)) { Mode = BindingMode.OneWay, Converter = HintStyle });
                t.Bind(TextBlock.FontWeightProperty, new Binding(nameof(TidyLine.ShownHint)) { Mode = BindingMode.OneWay, Converter = HintWeight });
                return t;
            }, supportsRecycling: true),
        });
        _grid.Columns.Add(Right(L.T("Rozmiar"), nameof(TidyLine.SizeText), 105));
        _grid.Columns.Add(Right(L.T("Pliki"), nameof(TidyLine.FilesText), 90));
        _grid.Columns.Add(Right(L.T("Zmodyfikowano"), nameof(TidyLine.ModifiedText), 150));
        _grid.AddHandler(PointerPressedEvent, Grid_PointerPressed, RoutingStrategies.Tunnel);
        _grid.AddHandler(KeyDownEvent, Grid_KeyDown, RoutingStrategies.Tunnel);
        _grid.DoubleTapped += (_, e) =>
        {
            if (e.Source is not TextBlock { Tag: "toggle" } && LineOf(e.Source) is { } line) Activate(line);
        };
        _grid.SelectionChanged += (_, _) => ShowDetails();

        _keep.Click += (_, _) => Decide(new TidyDecision(TidyAction.Keep));
        _move.Click += (_, _) => _ = MoveAsync(ask: false);
        _moveElsewhere.Content = Look.Symbol(Look.Sym.ChevronDown, 12);
        ToolTip.SetTip(_moveElsewhere, L.T("Inny folder docelowy"));
        Avalonia.Automation.AutomationProperties.SetName(_moveElsewhere, L.T("Inny folder docelowy"));
        _moveElsewhere.Click += (_, _) => ShowTargets();
        _delete.Click += (_, _) => Decide(new TidyDecision(TidyAction.Delete));
        ToolTip.SetShowOnDisabled(_delete, true);
        _clear.Click += (_, _) => Decide(null);
        _keep.Content = L.T("Zostaw (1)");
        _delete.Content = L.T("Usuń (3)");
        _clear.Content = L.T("Bez decyzji (0)");
        _move.Margin = new Thickness(0, 0, 1, 0);
        var keys = Look.Text(L.T("Spacja: podgląd"), 12, muted: true);
        keys.Margin = new Thickness(8, 0, 0, 0);
        var hints = BuildHints();
        DockPanel.SetDock(hints, Dock.Right);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _keep, _move, _moveElsewhere, _delete, _clear, keys } };
        var decisions = new DockPanel { Margin = new Thickness(0, 8), Children = { hints, buttons } };

        _details.ClipToBounds = true;
        var right = new DockPanel { Margin = new Thickness(16, 0, 20, 0) };
        foreach (var c in new Control[] { _hint, _warnings, decisions })
        {
            DockPanel.SetDock(c, Dock.Top);
            right.Children.Add(c);
        }
        DockPanel.SetDock(_details, Dock.Bottom);
        right.Children.Add(_details);
        right.Children.Add(_grid);

        _run.Content = L.T("Wykonaj plan…");
        _run.Classes.Add("accent");
        _run.Click += (_, _) => _ = RunPlanAsync();
        _report.Content = L.T("Pokaż raport");
        _report.Click += (_, _) => { if (_reportPath != null) _ = OpenWith.OpenAsync(_reportPath); };
        var again = new Button { Content = L.T("Przejrzyj ponownie"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        again.Click += (_, _) => { if (!_busy) _ = ScanAsync(); };
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        foreach (var b in new[] { _run, again, _report })
        {
            DockPanel.SetDock(b, Dock.Right);
            footer.Children.Add(b);
        }
        _state.TextWrapping = TextWrapping.NoWrap;
        _state.TextTrimming = TextTrimming.CharacterEllipsis;
        footer.Children.Add(new StackPanel { Children = { _totals, _state } });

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
        var note = new TextBlock { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) };
        note.Bind(TextBlock.TextProperty, new Binding(nameof(TidyLine.NoteText)) { Mode = BindingMode.OneWay });
        dock.Children.Add(note);
        return dock;
    }

    // =====================================================================
    // Wynik przeglądu
    // =====================================================================

    void ShowResult(TidyIndex index, TidyDecisions decisions, bool readOnly)
    {
        var last = _tree?.Current;
        _request = index.Request;
        _tree = new TidyTree(index, decisions);
        _readOnly = readOnly;
        _target ??= decisions.Targets().FirstOrDefault();

        var warnings = new List<string>();
        if (readOnly) warnings.Add(L.T("Folder jest tylko do odczytu: pliki można z niego kopiować, ale nie da się w nim nic usunąć."));
        if (index.Denied > 0) warnings.Add(L.T($"Nie udało się przeczytać folderów: {index.Denied:N0}. Nie ma ich na liście."));
        if (index.Unreadable > 0) warnings.Add(L.T($"Nie udało się przeczytać plików: {index.Unreadable:N0}. Program traktuje je tak, jakby nie miały kopii."));
        if (index.UnusedLists.Count > 0) warnings.Add(L.T($"Te listy sum nie pasują do przeglądanych folderów: {string.Join(", ", index.UnusedLists.Select(l => PathUtil.Printable(Path.GetFileName(l))))}"));
        _warnings.Text = string.Join('\n', warnings);
        _warnings.IsVisible = warnings.Count > 0;

        _filling = true;
        _groups.ItemsSource = _tree.Groups;
        _groups.SelectedItem = _tree.Groups.FirstOrDefault(g => g.Group == last) ?? _tree.Groups.FirstOrDefault();
        _filling = false;
        _grid.ItemsSource = _tree.Lines;
        if (_groups.SelectedItem is TidyGroupLine group) ShowGroup(group.Group);
        else _hint.Text = L.T("W tym folderze nie ma już żadnych plików.");
        ShowMoveButton();
        ShowTotals();
        ShowOnly(_result);
        Dispatcher.UIThread.Post(() => _grid.Focus(), DispatcherPriority.Input);
    }

    void ShowGroup(TidyGroup group)
    {
        if (_tree == null) return;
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

    /// <summary>Pod listą: gdzie leży taka sama kopia zaznaczonego pliku.</summary>
    void ShowDetails()
    {
        _details.Children.Clear();
        ShowEnabled();
        if (_tree == null || Selected() is not [{ Row.File: { } file }]) return;
        var copies = _tree.Index.CopiesOf(file);
        if (copies.Count == 0) return;
        _details.Children.Add(Look.Text(L.T("Ta sama treść:"), 13, muted: true));
        foreach (var copy in copies.Take(3))
        {
            var link = new Button
            {
                Content = PathUtil.Printable(copy), Padding = new Thickness(6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = Look.Accent, Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(link, L.T("Pokaż w folderze"));
            link.Click += (_, _) => MainWindow.Reveal(copy);
            _details.Children.Add(link);
        }
        if (copies.Count > 3) _details.Children.Add(Look.Text(L.T($"i {copies.Count - 3:N0} więcej"), 13, muted: true));
    }

    void ShowEnabled()
    {
        bool can = _tree != null && !_busy && _grid.SelectedItem != null;
        _keep.IsEnabled = _move.IsEnabled = _moveElsewhere.IsEnabled = _clear.IsEnabled = can;
        _delete.IsEnabled = can && !_readOnly;
        ShowHintButtons();
        ToolTip.SetTip(_delete, _readOnly ? L.T("Z tego folderu nie da się nic usunąć, bo jest tylko do odczytu.") : L.T("Do kwarantanny, z której można pliki przywrócić"));
    }

    void ShowMoveButton()
    {
        var name = _target == null ? null : PathUtil.Printable(PathUtil.DisplayName(_target));
        _move.Content = (_readOnly, name) switch
        {
            (false, null) => L.T("Przenieś do… (2)"),
            (false, _) => L.T($"Przenieś do „{name}” (2)"),
            (true, null) => L.T("Kopiuj do… (2)"),
            (true, _) => L.T($"Kopiuj do „{name}” (2)"),
        };
        ToolTip.SetTip(_move, _target == null ? null : PathUtil.Printable(_target));
    }

    void ShowTotals()
    {
        if (_tree == null) return;
        var t = _tree.Decisions.Totals();
        var parts = new List<string>();
        if (t.Move > 0) parts.Add(_readOnly ? L.T($"Do skopiowania: {t.Move:N0} ({Fmt.Size(t.MoveSize)})") : L.T($"Do przeniesienia: {t.Move:N0} ({Fmt.Size(t.MoveSize)})"));
        if (t.Delete > 0 && !_readOnly) parts.Add(L.T($"Do usunięcia: {t.Delete:N0} ({Fmt.Size(t.DeleteSize)})"));
        _totals.Text = parts.Count > 0 ? string.Join(" · ", parts) : L.T("Plan jest pusty");
        _run.IsEnabled = !_busy && parts.Count > 0;
    }

    // =====================================================================
    // Decyzje
    // =====================================================================

    void Decide(TidyDecision? decision, IReadOnlyList<TidyLine>? about = null)
    {
        if (_tree == null || _busy || (about ?? Selected()) is not { Count: > 0 } lines) return;
        if (decision is { Action: TidyAction.Delete } && _readOnly) return;
        _tree.Decide(lines, decision);
        ShowTotals();
        ShowHintButtons();
        _save.Stop();
        _save.Start();
    }

    /// <summary>Decyzja z klawiatury: jak przycisk, a potem przechodzi do następnego wiersza.</summary>
    bool DecisionKey(KeyEventArgs e)
    {
        if (_tree == null || e.KeyModifiers != KeyModifiers.None || !_result.IsVisible) return false;
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1:
                Decide(new TidyDecision(TidyAction.Keep));
                break;
            case Key.D2 or Key.NumPad2:
                e.Handled = true;
                _ = MoveAsync(ask: false, advance: true);
                return true;
            case Key.D3 or Key.NumPad3 or Key.Delete:
                Decide(new TidyDecision(TidyAction.Delete));
                break;
            case Key.D0 or Key.NumPad0:
                Decide(null);
                break;
            case Key.D4 or Key.NumPad4 when _tree.HasHints:
                e.Handled = true;
                _ = AcceptAsync(advance: true);
                return true;
            default:
                return false;
        }
        e.Handled = true;
        Advance();
        return true;
    }

    void Advance()
    {
        if (_tree != null && Selected() is [{ } only] && _tree.Next(only) is { } next) Select(next);
        if (_quickLook.IsOpen) Preview();
    }

    async Task MoveAsync(bool ask, bool advance = false)
    {
        if (_tree == null || _busy || _grid.SelectedItem == null) return;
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
            await Dialogs.Info(this, L.T("Porządki"), L.T("Wybierz folder poza porządkowanym. To, co ma zostać w tym folderze, oznacz jako „Zostaw”."));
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
            _state.Text = L.T("Decyzje zapisane, można dokończyć kiedy indziej");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { NotSaved(ex); }
    }

    /// <summary>Przed zamknięciem, nowym przeglądem i wykonaniem.</summary>
    void SaveNow(bool always = false)
    {
        if (!_save.IsEnabled && !always) return;
        _save.Stop();
        try { _tree?.Decisions.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { NotSaved(ex); }
    }

    void NotSaved(Exception ex)
    {
        _state.Text = L.T($"Nie udało się zapisać decyzji: {ex.Message}");
        if (_closed) App.Ops.Warn(_state.Text);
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
        Add(L.T("Zostaw"), () => Decide(new TidyDecision(TidyAction.Keep)), !_busy);
        Add(_readOnly ? L.T("Kopiuj do…") : L.T("Przenieś do…"), () => _ = MoveAsync(ask: true), !_busy);
        Add(L.T("Usuń"), () => Decide(new TidyDecision(TidyAction.Delete)), !_busy && !_readOnly);
        Add(L.T("Bez decyzji"), () => Decide(null), !_busy);
        menu.Open(_grid);
    }

    // =====================================================================
    // Wykonanie
    // =====================================================================

    void SetBusy(bool busy)
    {
        _busy = busy;
        _change.IsEnabled = _quarantine.IsEnabled = !busy;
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
            _state.Text = L.T("Sprawdzam, czy nic się nie zmieniło od przeglądu…");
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
            _state.Text = "";
            if (plan.Jobs.Count == 0)
            {
                await Dialogs.Info(this, L.T("Porządki"), text.Length > 0 ? text : L.T("Nie ma nic do zrobienia."));
                rescan = plan.Changed.Count > 0;
                return;
            }
            if (!await Dialogs.Confirm(this, L.T("Wykonać plan?"), text, L.T("Wykonaj"), L.T("Anuluj"), details)) return;

            _state.Text = L.T("Wykonuję plan. Postęp pokazuje okno operacji (Ctrl+J w głównym oknie).");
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_closed) App.Ops.Warn(ex.Message);
            else await Dialogs.Info(this, L.T("Porządki"), ex.Message);
        }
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

    void Finished(TidyDone done)
    {
        var text = done.Cancelled ? L.T("Porządki przerwane.") : done.Errors > 0 ? L.T($"Porządki wykonane, błędy: {done.Errors:N0}.") : L.T("Porządki wykonane.");
        _reportPath = done.Report;
        _report.IsVisible = done.Report != null;
        _state.Text = text + (done.Report != null ? L.T(" Szczegóły są w raporcie, a Ctrl+Z w głównym oknie cofa zmiany.") : "");
        if (_closed) App.Ops.Notify(text, done.Report == null ? null : L.T("Pokaż raport"), () => _ = OpenWith.OpenAsync(done.Report!));
    }
}
