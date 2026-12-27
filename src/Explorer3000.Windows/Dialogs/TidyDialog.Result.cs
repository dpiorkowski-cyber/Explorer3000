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
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Grupy, drzewo z decyzjami i wykonanie planu.</summary>
public sealed partial class TidyDialog
{
    readonly ListBox _groups = new() { Width = 270, Margin = new Thickness(20, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    readonly TextBlock _hint = Label("", secondary: true, size: 13);
    readonly TextBlock _warnings = Label("", size: 13);
    readonly DataGrid _grid = GridParts.Create(DataGridSelectionMode.Extended);
    readonly StackPanel _details = new() { Orientation = Orientation.Horizontal, Height = 26, Margin = new Thickness(0, 6, 0, 0), ClipToBounds = true };
    readonly TextBlock _totals = Bold("", 14);
    readonly TextBlock _state = Label("", secondary: true, size: 13);
    readonly Button _report = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly Wpf.Ui.Controls.Button _run = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
    readonly Button _keep = DecisionButton(), _move = DecisionButton(), _moveElsewhere = DecisionButton(), _delete = DecisionButton(), _clear = DecisionButton();
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    TidyTree? _tree;
    TidyRequest? _request;
    bool _readOnly, _busy, _filling;
    string? _target, _reportPath;

    static Button DecisionButton() => new() { Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 0) };

    // i18n: bez tłumaczenia (XAML)
    const string GroupXaml = @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <StackPanel Margin=""2,4"">
    <TextBlock Text=""{Binding Title, Mode=OneWay}"" FontWeight=""SemiBold"" TextWrapping=""Wrap"" />
    <TextBlock Text=""{Binding FilesText, Mode=OneWay}"" FontSize=""12"" />
    <TextBlock Text=""{Binding DecidedText, Mode=OneWay}"" FontSize=""12"" Opacity=""0.75"" />
  </StackPanel>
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
    <TextBlock DockPanel.Dock=""Left"" Text=""{Binding Name, Mode=OneWay}"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center"" />
    <TextBlock Text=""{Binding NoteText, Mode=OneWay}"" FontSize=""12"" Opacity=""0.7"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center"" Margin=""10,0,6,0"" />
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
            if (!_filling && _groups.SelectedItem is TidyGroupLine g) ShowGroup(g.Group);
        };

        _grid.CanUserSortColumns = false;
        _grid.RowHeight = 26;
        _grid.Columns.Add(new DataGridTemplateColumn { Header = L.T("Nazwa"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 260, CellTemplate = (DataTemplate)XamlReader.Parse(NameXaml) });
        _grid.Columns.Add(GridParts.Text(L.T("Decyzja"), nameof(TidyLine.DecisionText), 190, more: style =>
        {
            style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            // Kolor tylko dla usuwania: akcent zlewałby się z zaznaczonym wierszem.
            style.Triggers.Add(new DataTrigger { Binding = new Binding("Decision.Action"), Value = TidyAction.Delete, Setters = { new Setter(TextBlock.ForegroundProperty, Look.Error) } });
            // Podpowiedź modelu to jeszcze nie decyzja, więc nie wygląda jak ona.
            style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(TidyLine.IsHint)), Value = true, Setters = { new Setter(TextBlock.FontStyleProperty, FontStyles.Italic), new Setter(TextBlock.FontWeightProperty, FontWeights.Normal) } });
        }));
        _grid.Columns.Add(GridParts.Text(L.T("Rozmiar"), nameof(TidyLine.SizeText), 105, right: true));
        _grid.Columns.Add(GridParts.Text(L.T("Pliki"), nameof(TidyLine.FilesText), 90, right: true));
        _grid.Columns.Add(GridParts.Text(L.T("Zmodyfikowano"), nameof(TidyLine.ModifiedText), 150, right: true));
        _grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is not TextBlock { Tag: "toggle" } || GridParts.RowAt<TidyLine>(e.OriginalSource) is not { } line) return;
            e.Handled = true;
            Toggle(line);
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
            if (e.OriginalSource is not TextBlock { Tag: "toggle" } && GridParts.RowAt<TidyLine>(e.OriginalSource) is { } line) Activate(line);
        };
        _grid.PreviewKeyDown += Grid_PreviewKeyDown;
        _grid.SelectionChanged += (_, _) => ShowDetails();

        _keep.Click += (_, _) => Decide(new TidyDecision(TidyAction.Keep));
        _move.Click += (_, _) => Move(ask: false);
        _moveElsewhere.Content = "▾";
        _moveElsewhere.ToolTip = L.T("Inny folder docelowy");
        AutomationProperties.SetName(_moveElsewhere, L.T("Inny folder docelowy"));
        _moveElsewhere.Click += (_, _) => ShowTargets();
        _delete.Click += (_, _) => Decide(new TidyDecision(TidyAction.Delete));
        ToolTipService.SetShowOnDisabled(_delete, true);
        _clear.Click += (_, _) => Decide(null);
        _keep.Content = L.T("Zostaw (1)");
        _delete.Content = L.T("Usuń (3)");
        _clear.Content = L.T("Bez decyzji (0)");
        _move.Margin = new Thickness(0, 0, 1, 0);
        var hints = BuildHints();
        DockPanel.SetDock(hints, Dock.Right);
        var decisions = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        decisions.Children.Add(hints);
        decisions.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _keep, _move, _moveElsewhere, _delete, _clear } });

        var right = new DockPanel { Margin = new Thickness(16, 0, 20, 0) };
        foreach (var c in new UIElement[] { _hint, _warnings, decisions })
        {
            DockPanel.SetDock(c, Dock.Top);
            right.Children.Add(c);
        }
        DockPanel.SetDock(_details, Dock.Bottom);
        right.Children.Add(_details);
        right.Children.Add(_grid);

        _run.Content = L.T("Wykonaj plan…");
        _run.Click += (_, _) => _ = RunPlanAsync();
        _report.Content = L.T("Pokaż raport");
        _report.Click += (_, _) => { if (_reportPath != null) MenuActions.OpenAsText(_reportPath); };
        var again = new Button { Content = L.T("Przejrzyj ponownie"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        again.Click += (_, _) => { if (!_busy) _ = ScanAsync(); };
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        foreach (var b in new Control[] { _run, again, _report })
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
        _warnings.Visibility = If(warnings.Count > 0);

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
        Dispatcher.BeginInvoke(FocusSelected, DispatcherPriority.Input);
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
        _grid.ScrollIntoView(line);
        FocusSelected();
    }

    /// <summary>Fokus na zaznaczonym wierszu, nie na samej liście: inaczej strzałka przeskakuje na jej początek.</summary>
    void FocusSelected()
    {
        if (!_result.IsVisible || !IsActive || _quickLook.IsOpen) return;
        if (_grid.SelectedItem is { } line && _grid.ItemContainerGenerator.ContainerFromItem(line) is DataGridRow row && Visuals.FindChild<DataGridCell>(row) is { } cell) cell.Focus();
        else _grid.Focus();
    }

    List<TidyLine> Selected() => _grid.SelectedItems.OfType<TidyLine>().ToList();

    /// <summary>Pod listą: gdzie leży taka sama kopia zaznaczonego pliku.</summary>
    void ShowDetails()
    {
        _details.Children.Clear();
        ShowEnabled();
        if (_tree == null || Selected() is not [{ Row.File: { } file }]) return;
        var copies = _tree.Index.CopiesOf(file);
        if (copies.Count == 0) return;
        void Add(string text)
        {
            var t = Label(text, secondary: true, size: 13);
            t.VerticalAlignment = VerticalAlignment.Center;
            _details.Children.Add(t);
        }
        Add(L.T("Ta sama treść:"));
        foreach (var copy in copies.Take(3))
        {
            var link = new Button
            {
                Content = new TextBlock { Text = PathUtil.Printable(copy) }, Padding = new Thickness(6, 0, 6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = Look.Accent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T("Pokaż w folderze"),
            };
            link.Click += (_, _) => MainWindow.Reveal(copy);
            _details.Children.Add(link);
        }
        if (copies.Count > 3) Add(L.T($"i {copies.Count - 3:N0} więcej"));
    }

    void ShowEnabled()
    {
        bool can = _tree != null && !_busy && _grid.SelectedItem != null;
        _keep.IsEnabled = _move.IsEnabled = _moveElsewhere.IsEnabled = _clear.IsEnabled = can;
        _delete.IsEnabled = can && !_readOnly;
        ShowHintButtons();
        _delete.ToolTip = _readOnly ? L.T("Z tego folderu nie da się nic usunąć, bo jest tylko do odczytu.") : L.T("Do kwarantanny, z której można pliki przywrócić");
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
        _move.ToolTip = _target == null ? null : PathUtil.Printable(_target);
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
        if (_tree == null || Keyboard.Modifiers != ModifierKeys.None) return false;
        switch (e.Key)
        {
            case Key.D1 or Key.NumPad1:
                Decide(new TidyDecision(TidyAction.Keep));
                break;
            case Key.D2 or Key.NumPad2:
                e.Handled = true;
                Move(ask: false, advance: true);
                return true;
            case Key.D3 or Key.NumPad3 or Key.Delete:
                Decide(new TidyDecision(TidyAction.Delete));
                break;
            case Key.D0 or Key.NumPad0:
                Decide(null);
                break;
            case Key.D4 or Key.NumPad4 when _tree.HasHints:
                e.Handled = true;
                Accept(advance: true);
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

    void Move(bool ask, bool advance = false)
    {
        if (_tree == null || _busy || _grid.SelectedItem == null) return;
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
            Info(L.T("Wybierz folder poza porządkowanym. To, co ma zostać w tym folderze, oznacz jako „Zostaw”."));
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
        Add(L.T("Zostaw"), () => Decide(new TidyDecision(TidyAction.Keep)), !_busy);
        Add(_readOnly ? L.T("Kopiuj do…") : L.T("Przenieś do…"), () => Move(ask: true), !_busy);
        Add(L.T("Usuń"), () => Decide(new TidyDecision(TidyAction.Delete)), !_busy && !_readOnly);
        Add(L.T("Bez decyzji"), () => Decide(null), !_busy);
        menu.IsOpen = true;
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
                Info(text.Length > 0 ? text : L.T("Nie ma nic do zrobienia."));
                rescan = plan.Changed.Count > 0;
                return;
            }
            if (new CautionDialog(L.T("Wykonać plan?"), text, L.T("Wykonaj"), details) { Owner = this }.ShowDialog() != true) return;

            _state.Text = L.T("Wykonuję plan. Postęp pokazuje okno operacji (Ctrl+J w głównym oknie).");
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_closed) App.Ops.Warn(ex.Message);
            else Info(ex.Message);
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
        _report.Visibility = If(done.Report != null);
        _state.Text = text + (done.Report != null ? L.T(" Szczegóły są w raporcie, a Ctrl+Z w głównym oknie cofa zmiany.") : "");
        if (_closed) App.Ops.Notify(text, done.Report == null ? null : L.T("Pokaż raport"), () => MenuActions.OpenAsText(done.Report!));
    }
}
