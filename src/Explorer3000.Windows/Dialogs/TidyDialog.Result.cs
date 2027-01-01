using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Lista stron (raport i grupy), drzewo z decyzjami i wykonanie planu.</summary>
public sealed partial class TidyDialog
{
    readonly ListBox _groups = new() { Width = 250, Margin = new Thickness(20, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    readonly TextBlock _hint = Steady.Lines(Pieces.Text("", 13, muted: true), 2);
    readonly TextBlock _warnings = Steady.Lines(Pieces.Text("", 13, color: Look.Warning), 2);
    readonly DataGrid _grid = GridParts.Create(DataGridSelectionMode.Extended);
    readonly TextBlock _copyText = Steady.Line(new TextBlock { FontSize = 14 }), _moreText = Steady.Room(new TextBlock { FontSize = 13 }, L.T($"i {999_999:N0} więcej"));
    readonly Button _copy = LinkButton(), _more = LinkButton();
    Slot _sameSlot = null!, _copySlot = null!, _moreSlot = null!;
    /// <summary>Gdzie leżą kopie zaznaczonego wiersza: ścieżka do pokazania w folderze i napis.</summary>
    IReadOnlyList<(string Path, string Text)> _copies = [];
    /// <summary>Miejsca kopii folderów: przy setkach tysięcy plików liczy się je raz.</summary>
    readonly Dictionary<TidyRow, IReadOnlyList<TidyCopyPlace>> _copyPlaces = new();
    CancellationTokenSource? _placing;
    readonly TextBlock _subject = Steady.Line(Pieces.Text("", 13, bold: true));
    Variants _view = null!;
    DockPanel _reportPage = null!, _list = null!;
    readonly TextBlock _totals = Steady.Line(Pieces.Text("", 14, bold: true)), _moveText = Steady.Line(new TextBlock { FontSize = 14 });
    readonly Notice _state = new(2) { Margin = new Thickness(0, 6, 0, 0) };
    readonly Button _again = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Wpf.Ui.Controls.Button _run = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
    readonly Button _keep = DecisionButton(), _move = DecisionButton(), _moveElsewhere = DecisionButton(), _delete = DecisionButton(), _clear = DecisionButton();
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    TidyTree? _tree;
    TidyRequest? _request;
    bool _readOnly, _busy, _filling;
    string? _target;
    /// <summary>Oglądana grupa; null = raport.</summary>
    TidyGroup? _shownGroup;

    static Button DecisionButton() => new() { Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 6) };

    static Button LinkButton() => new()
    {
        Padding = new Thickness(6, 0, 6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Foreground = Look.AccentText, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    // i18n: bez tłumaczenia (XAML)
    const string GroupXaml = @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <StackPanel Margin=""2,4"">
    <TextBlock Text=""{Binding Title, Mode=OneWay}"" FontWeight=""SemiBold"" TextTrimming=""CharacterEllipsis"" />
    <TextBlock Text=""{Binding FilesText, Mode=OneWay}"" FontSize=""12"" />
    <TextBlock Text=""{Binding DecidedText, Mode=OneWay}"" FontSize=""12"" Opacity=""0.75"" />
  </StackPanel>
</DataTemplate>";

    /// <summary>Pole wyboru: folder obejmuje wszystko, co jest pod nim. Kliknięcie obsługuje siatka, bo zmienia wszystkie podświetlone wiersze.</summary>
    // i18n: bez tłumaczenia (XAML)
    const string CheckXaml = @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <CheckBox IsChecked=""{Binding IsChecked, Mode=OneWay}"" AutomationProperties.Name=""{Binding CheckName, Mode=OneWay}""
            HorizontalAlignment=""Center"" VerticalAlignment=""Center"" MinWidth=""0"" Padding=""0"" Focusable=""False"" />
</DataTemplate>";

    /// <summary>Wcięcie, ▸/▾, ikona, nazwa i szary opis rozpoznanych śmieci.</summary>
    // i18n: bez tłumaczenia (XAML)
    const string NameXaml = @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
  <DockPanel LastChildFill=""True"" Background=""Transparent"" ToolTip=""{Binding Tip, Mode=OneWay}"">
    <Border DockPanel.Dock=""Left"" Width=""{Binding Indent, Mode=OneWay}"" />
    <TextBlock DockPanel.Dock=""Left"" Tag=""toggle"" Text=""{Binding Glyph, Mode=OneWay}"" Width=""18"" TextAlignment=""Center""
               VerticalAlignment=""Center"" Background=""Transparent"" Cursor=""Hand"" Foreground=""{DynamicResource TextFillColorSecondaryBrush}"" />
    <TextBlock x:Name=""Icon"" DockPanel.Dock=""Left"" FontFamily=""Segoe Fluent Icons, Segoe MDL2 Assets"" FontSize=""14"" Margin=""2,0,7,0""
               VerticalAlignment=""Center"" Text=""&#xE8B7;"" Foreground=""{DynamicResource E3FolderBrush}"" />
    <!-- jeden tekst: długa nazwa i opis kończą się wielokropkiem na brzegu kolumny -->
    <TextBlock TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center"" Margin=""0,0,6,0""><Run Text=""{Binding Name, Mode=OneWay}"" /><Run Text=""   "" /><Run Text=""{Binding NoteText, Mode=OneWay}"" FontSize=""12"" Foreground=""{DynamicResource TextFillColorSecondaryBrush}"" /></TextBlock>
  </DockPanel>
  <DataTemplate.Triggers>
    <DataTrigger Binding=""{Binding IsFile, Mode=OneWay}"" Value=""True"">
      <Setter TargetName=""Icon"" Property=""Text"" Value=""&#xE8A5;"" />
      <Setter TargetName=""Icon"" Property=""Foreground"" Value=""{DynamicResource E3FileBrush}"" />
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>";

    DockPanel BuildResult()
    {
        _groups.ItemTemplate = (DataTemplate)XamlReader.Parse(GroupXaml);
        ScrollViewer.SetHorizontalScrollBarVisibility(_groups, ScrollBarVisibility.Disabled);
        _groups.SelectionChanged += (_, _) =>
        {
            if (!_filling) ShowPage();
        };

        _grid.CanUserSortColumns = false;
        _grid.RowHeight = 26;
        _grid.VerticalScrollBarVisibility = ScrollBarVisibility.Visible; // pasek, który pojawia się z długą listą, zwężał kolumny
        _grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _grid.Columns.Add(new DataGridTemplateColumn { Width = 40, CanUserResize = false, CellTemplate = (DataTemplate)XamlReader.Parse(CheckXaml) });
        _grid.Columns.Add(new DataGridTemplateColumn { Header = L.T("Nazwa"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 150, CellTemplate = (DataTemplate)XamlReader.Parse(NameXaml) });
        _grid.Columns.Add(GridParts.Text(L.T("Decyzja"), nameof(TidyLine.DecisionText), 150, more: style =>
        {
            style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            // Kolor tylko dla usuwania: akcent zlewałby się z zaznaczonym wierszem.
            style.Triggers.Add(new DataTrigger { Binding = new Binding("Decision.Action"), Value = TidyAction.Delete, Setters = { Look.Setter(TextBlock.ForegroundProperty, Look.Error) } });
        }));
        _grid.Columns.Add(GridParts.Text(L.T("Rozmiar"), nameof(TidyLine.SizeText), 90, right: true));
        _grid.Columns.Add(GridParts.Text(L.T("Pliki"), nameof(TidyLine.FilesText), 65, right: true));
        _grid.Columns.Add(GridParts.Text(L.T("Zmodyfikowano"), nameof(TidyLine.ModifiedText), 130, right: true));
        _grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (GridParts.RowAt<TidyLine>(e.OriginalSource) is not { } line) return;
            if (OnCheckBox(e.OriginalSource)) ToggleChecks(line);
            else if (e.OriginalSource is TextBlock { Tag: "toggle" }) Toggle(line);
            else return;
            e.Handled = true;
        };
        _grid.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (GridParts.RowAt<TidyLine>(e.OriginalSource) is not { } line) return;
            e.Handled = true;
            if (!_grid.SelectedItems.Contains(line)) _grid.SelectedItem = line;
            ShowMenu(line);
        };
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is not TextBlock { Tag: "toggle" } && !OnCheckBox(e.OriginalSource) && GridParts.RowAt<TidyLine>(e.OriginalSource) is { } line) Activate(line);
        };
        _grid.PreviewKeyDown += Grid_PreviewKeyDown;
        _grid.SelectionChanged += (_, _) => ShowDetails();

        _keep.Click += (_, _) => Decide(new TidyDecision(TidyAction.Keep));
        _move.Click += (_, _) => Move(ask: false);
        _moveElsewhere.Content = "▾"; // układ: stały znak, nadany raz
        _moveElsewhere.ToolTip = L.T("Inny folder docelowy");
        AutomationProperties.SetName(_moveElsewhere, L.T("Inny folder docelowy"));
        _moveElsewhere.Click += (_, _) => ShowTargets();
        _delete.Click += (_, _) => Decide(new TidyDecision(TidyAction.Delete));
        ToolTipService.SetShowOnDisabled(_delete, true);
        _clear.Click += (_, _) => Decide(null);
        _keep.Content = L.T("Zostaw"); // układ: stały napis, nadany raz przy budowie strony
        _delete.Content = L.T("Do kwarantanny"); // układ: stały napis, nadany raz przy budowie strony
        _clear.Content = L.T("Bez decyzji"); // układ: stały napis, nadany raz przy budowie strony
        _keep.ToolTip = L.T("Zostaje, gdzie jest (klawisz 1)");
        _clear.ToolTip = L.T("Cofa decyzję (klawisz 0)");
        // Nazwa folderu docelowego bywa dowolnie długa, więc przycisk ma stałą szerokość.
        _move.Content = _moveText; // układ: w środku jeden wiersz z wielokropkiem w przycisku o stałej szerokości
        _move.Width = 210; // układ: stała, nadana raz przy budowie strony
        _move.Margin = new Thickness(0, 0, 1, 6); // układ: jak wyżej
        var buttons = new WrapPanel { Children = { _keep, _move, _moveElsewhere, _delete, _clear } };
        var keys = Pieces.Text(L.T("Klawisze: 1 zostaw · 2 przenieś lub kopiuj · 3 do kwarantanny · 0 bez decyzji · X pole wyboru · spacja podgląd"), 12, muted: true);
        var decisions = new StackPanel { Margin = new Thickness(0, 6, 0, 6), Children = { buttons, _subject, keys } };

        _copy.Content = _copyText;
        _copy.HorizontalAlignment = HorizontalAlignment.Stretch; // link na całe miejsce: inna ścieżka go nie zmienia
        _copy.HorizontalContentAlignment = HorizontalAlignment.Left;
        _copy.Click += (_, _) => { if (_copies.Count > 0) MainWindow.Reveal(_copies[0].Path); };
        _more.Content = _moreText;
        _more.ToolTip = L.T("Pokaż wszystkie kopie");
        _more.Click += (_, _) => ShowCopyMenu();
        var same = Pieces.Text(L.T("Kopie są w:"), 13, muted: true);
        same.VerticalAlignment = VerticalAlignment.Center;
        _sameSlot = new Slot(same);
        _copySlot = new Slot(_copy);
        _moreSlot = new Slot(_more);
        DockPanel.SetDock(_sameSlot, Dock.Left);
        DockPanel.SetDock(_moreSlot, Dock.Right);
        var details = new DockPanel { Height = 26, Margin = new Thickness(0, 6, 0, 0), Children = { _sameSlot, _moreSlot, _copySlot } };

        _list = new DockPanel();
        foreach (var c in new UIElement[] { _hint, decisions })
        {
            DockPanel.SetDock(c, Dock.Top);
            _list.Children.Add(c);
        }
        DockPanel.SetDock(details, Dock.Bottom);
        _list.Children.Add(details);
        _list.Children.Add(_grid);
        _reportPage = BuildReport();
        _view = new Variants(_reportPage, _list);
        var right = new DockPanel { Margin = new Thickness(16, 0, 20, 0) };
        DockPanel.SetDock(_warnings, Dock.Top);
        right.Children.Add(_warnings);
        right.Children.Add(_view);

        _run.Content = L.T("Wykonaj plan…"); // układ: stały napis, nadany raz przy budowie strony
        _run.Click += (_, _) => _ = RunPlanAsync();
        _again.Content = L.T("Przejrzyj ponownie"); // układ: stały napis, nadany raz przy budowie strony
        _again.Click += (_, _) => _ = ScanAsync();
        var footer = new DockPanel { Margin = new Thickness(20, 6, 20, 14) };
        var summary = new DockPanel();
        foreach (var b in new Control[] { _run, _again })
        {
            DockPanel.SetDock(b, Dock.Right);
            summary.Children.Add(b);
        }
        Steady.SameWidthDigits(_totals);
        _totals.VerticalAlignment = VerticalAlignment.Center;
        summary.Children.Add(_totals);
        DockPanel.SetDock(summary, Dock.Top);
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

    static bool OnCheckBox(object source) => source is DependencyObject d && Visuals.FindAncestor<CheckBox>(d) != null;

    /// <summary>Kliknięte na jednym z podświetlonych wierszy zmienia je wszystkie.</summary>
    void ToggleChecks(TidyLine line)
    {
        if (_tree == null) return;
        var lines = Selected() is { Count: > 1 } many && many.Contains(line) ? many : [line];
        _tree.Check(lines, line.IsChecked != true);
        ShowEnabled();
        if (!_grid.IsKeyboardFocusWithin) FocusSelected();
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
        _warnings.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed; // układ: zmienia się tylko razem z całą stroną, po nowym przeglądzie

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
        Dispatcher.BeginInvoke(FocusSelected, DispatcherPriority.Input);
    }

    /// <summary>Raport albo lista jednej grupy, według wyboru po lewej.</summary>
    void ShowPage()
    {
        _shownGroup = (_groups.SelectedItem as TidyGroupLine)?.Group;
        if (_shownGroup is { } group) ShowGroup(group);
        else _view.Show(_reportPage);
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
        _grid.ScrollIntoView(line);
        FocusSelected();
    }

    /// <summary>Fokus na zaznaczonym wierszu, nie na samej liście: inaczej strzałka przeskakuje na jej początek.</summary>
    void FocusSelected()
    {
        if (!_result.IsVisible || !IsActive || _quickLook.IsOpen) return;
        if (_shownGroup == null)
        {
            _groups.Focus();
            return;
        }
        if (_grid.SelectedItem is { } line && _grid.ItemContainerGenerator.ContainerFromItem(line) is DataGridRow row && Visuals.FindChild<DataGridCell>(row) is { } cell) cell.Focus();
        else _grid.Focus();
    }

    List<TidyLine> Selected() => _grid.SelectedItems.OfType<TidyLine>().ToList();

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
        _copy.ToolTip = _copies.Count > 0 ? L.T($"Pokaż w folderze: {PathUtil.Printable(_copies[0].Path)}") : null;
    }

    void ShowCopyMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _more };
        foreach (var (path, text) in _copies.Take(50))
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            item.Click += (_, _) => MainWindow.Reveal(path);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>Czego dotyczy decyzja: pól wyboru albo podświetlonych wierszy. W podglądzie zawsze tego, co widać.</summary>
    IReadOnlyList<TidyLine> Subject() => _tree == null ? [] : _quickLook.IsOpen ? Selected() : _tree.Subject(Selected());

    void ShowEnabled()
    {
        bool can = _tree != null && !_busy && Subject().Count > 0;
        var why = _busy ? L.T("Poczekaj, aż skończy się wykonywanie planu.") : L.T("Najpierw zaznacz pole wyboru albo wiersz na liście.");
        _subject.Text = _tree?.SubjectText(Selected()) ?? "";
        foreach (var b in new[] { _keep, _move, _moveElsewhere, _clear }) Pieces.Enable(b, can, why);
        if (!_readOnly) _delete.ToolTip = L.T("Do kwarantanny, z której można pliki przywrócić (klawisz 3)");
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
        AutomationProperties.SetName(_move, _moveText.Text);
        Pieces.Enable(_move, true, ""); // zwykły dymek wraca, zanim dostanie nową treść
        _move.ToolTip = _target == null ? L.T("Pyta o folder (klawisz 2)") : L.T($"{PathUtil.Printable(_target)} (klawisz 2)");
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
        if (_tree == null || Keyboard.Modifiers != ModifierKeys.None || _pages.Current != _result || _shownGroup == null) return false;
        bool advance = _quickLook.IsOpen || _tree.Checked.Count == 0; // po decyzji o polach wyboru zostajemy, gdzie byliśmy
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1:
                Decide(new TidyDecision(TidyAction.Keep));
                break;
            case Key.D2 or Key.NumPad2:
                e.Handled = true;
                Move(ask: false, advance);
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

    void Move(bool ask, bool advance = false)
    {
        if (_tree == null || _busy || Subject().Count == 0) return;
        if ((ask || _target == null) && !PickTarget()) return;
        Decide(new TidyDecision(TidyAction.Move, _target));
        if (advance) Advance();
    }

    bool PickTarget()
    {
        var picked = FolderPickerDialog.Pick(this, _readOnly ? L.T("Dokąd skopiować") : L.T("Dokąd przenieść"), _target ?? _places.FirstOrDefault() ?? HomeFolder);
        if (picked == null) return false;
        picked = PathUtil.Normalize(picked);
        if (PathUtil.IsSameOrInside(picked, _source))
        {
            _state.Warn(L.T("Wybierz folder poza porządkowanym. To, co ma zostać w tym folderze, oznacz jako „Zostaw”."),
                (L.T("Wybierz inny…"), () => Move(ask: true)));
            return false;
        }
        _target = picked;
        ShowMoveButton();
        return true;
    }

    void ShowTargets()
    {
        var menu = new ContextMenu { PlacementTarget = _moveElsewhere };
        foreach (var target in (_tree?.Decisions.Targets() ?? []).Union(_target == null ? [] : [_target], PathUtil.Comparer).Take(10))
        {
            var item = new MenuItem { Header = new TextBlock { Text = PathUtil.Printable(target) } };
            item.Click += (_, _) =>
            {
                _target = target;
                ShowMoveButton();
                Move(ask: false);
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var other = new MenuItem { Header = L.T("Inny folder…") };
        other.Click += (_, _) => Move(ask: true);
        menu.Items.Add(other);
        menu.IsOpen = true;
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

    void Toggle(TidyLine line)
    {
        _tree?.Toggle(line);
        Select(line);
    }

    void Activate(TidyLine line)
    {
        if (line.CanExpand) Toggle(line);
        else OpenFile(line.Row.FullPath);
    }

    static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // anulowane „Otwórz za pomocą”
        catch (Exception ex) { App.Ops.Warn(L.T($"Nie można otworzyć pliku:\n{ex.Message}")); }
    }

    void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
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
            case Key.Home or Key.End when Keyboard.Modifiers == ModifierKeys.None: // sama siatka chodzi tymi klawiszami po kolumnach
                Select(e.Key == Key.Home ? _tree.Lines[0] : _tree.Lines[^1]);
                break;
            case Key.Enter:
                Activate(line);
                break;
            case Key.Space:
                Preview();
                break;
            case Key.X when Keyboard.Modifiers == ModifierKeys.None:
                ToggleChecks(line);
                break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                App.Ops.SetClipboardText(string.Join("\r\n", Selected().Select(l => l.Row.FullPath)));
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
        if (_grid.SelectedItem is TidyLine { IsFile: true } line) OpenFile(line.Row.FullPath);
    }, FocusSelected);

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
        var menu = new ContextMenu { PlacementTarget = _grid };
        void Add(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (line.IsFile) Add(L.T("Otwórz"), () => Activate(line), gesture: "Enter");
        Add(L.T("Podgląd"), Preview, gesture: L.T("Spacja"));
        Add(L.T("Pokaż w folderze"), () => MainWindow.Reveal(line.Row.FullPath));
        if (line.Row.File is { } file && _tree!.Index.CopiesOf(file) is [var copy, ..]) Add(L.T("Pokaż taką samą kopię"), () => MainWindow.Reveal(copy));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = new TextBlock { Text = _tree!.SubjectText(Selected()) }, IsEnabled = false });
        Add(L.T("Zostaw"), () => Decide(new TidyDecision(TidyAction.Keep)), !_busy);
        Add(_readOnly ? L.T("Kopiuj do…") : L.T("Przenieś do…"), () => Move(ask: true), !_busy);
        Add(_readOnly ? L.T("Do kwarantanny (folder jest tylko do odczytu)") : L.T("Do kwarantanny"), () => Decide(new TidyDecision(TidyAction.Delete)), !_busy && !_readOnly);
        Add(L.T("Bez decyzji"), () => Decide(null), !_busy);
        menu.IsOpen = true;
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
                Info(text.Length > 0 ? text : L.T("Nie ma nic do zrobienia."));
                rescan = plan.Changed.Count > 0;
                return;
            }
            if (new CautionDialog(L.T("Wykonać plan?"), text, L.T("Wykonaj"), details) { Owner = this }.ShowDialog() != true) return;

            _state.Info(L.T("Wykonuję plan. Postęp pokazuje okno operacji (Ctrl+J w głównym oknie)."));
            var done = await App.Ops.TidyAsync(plan, index.Request.Source);
            rescan = done != null;
            if (done == null) return;
            Finished(done);
            // Z folderu tylko do odczytu nic nie znika: dopiero po porównaniu z celem widać, co jest już skopiowane.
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
        var actions = done.Report == null ? Array.Empty<(string, Action)>() : [(L.T("Pokaż raport"), () => MenuActions.OpenAsText(done.Report!))];
        if (done.Errors > 0 || done.Cancelled) _state.Warn(full, actions);
        else _state.Ok(full, actions);
        if (_closed) App.Ops.Notify(text, done.Report == null ? null : L.T("Pokaż raport"), () => MenuActions.OpenAsText(done.Report!));
    }
}
