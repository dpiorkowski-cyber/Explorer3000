using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Controls;

/// <summary>
/// Dolne okienko panelu: zadania synchronizacji (uproszczony FreeFileSync). Kliknięcie w zadanie otwiera edycję,
/// ▶ po prawej uruchamia (z podglądem zmian). Kolejność zmienia się przeciąganiem, jak w ulubionych.
/// </summary>
public sealed partial class FavoritesPanel
{
    static readonly Brush OkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x3C, 0xA5, 0x5C)));
    /// <summary>▶ grupy (wszystkie zadania) - fioletowe, odróżnia się od ▶ pojedynczego zadania.</summary>
    static readonly Brush GroupRunBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9B, 0x6B, 0xE0)));
    const string SyncReorderFormat = "Explorer3000.SyncIndex";
    const string SyncGroupFormat = "Explorer3000.SyncGroup";

    /// <summary>Część podpisu panelu zależna od zadań - zmiana statusu po uruchomieniu z harmonogramu przebudowuje wiersze.</summary>
    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Group}|{j.Mode}|{j.DescribeSchedules()}|{s?.LastRunUtc.Ticks}|{s?.Ok}";
    })) + "\n#groups\n" + string.Join("|", _cfg.SyncGroups) + "\n" + string.Join("|", _cfg.SyncGroupsCollapsed);

    FrameworkElement BuildSyncHeader()
    {
        var head = new DockPanel { Margin = new Thickness(8, 6, 4, 4), Background = Brushes.Transparent };

        Button Small(string text, string tip, Action click)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(7, 0, 7, 1),
                ToolTip = tip,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            b.Click += (_, _) => click();
            DockPanel.SetDock(b, Dock.Right);
            head.Children.Add(b);
            return b;
        }
        Button? add = null;
        add = Small("+", "Nowe zadanie albo import z FreeFileSync", () => ShowAddMenu(add!));
        Small("⚙", "Ustawienia synchronizacji (domyślne katalogi kopii)", EditSyncSettings);
        var history = Small("", "Historia synchronizacji: wszystkie uruchomienia z raportami", SyncHistoryDialog.ShowSingle);
        history.Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.History24, FontSize = 15 };
        var plan = Small("", "Panel synchronizacji: zadania z harmonogramem, ostatnie i najbliższe uruchomienie", ShowPlan);
        plan.Content = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.CalendarClock24, FontSize = 15 };

        // Kliknięcie w nazwę sekcji zwija ją do samego nagłówka na dole panelu.
        var toggle = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Zwiń / rozwiń" };
        _syncChevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        toggle.Children.Add(_syncChevron);
        toggle.Children.Add(SectionTitle("Synchronizacja"));
        toggle.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _cfg.SyncCollapsed = !_cfg.SyncCollapsed;
            ApplySyncLayout();
            ConfigChanged?.Invoke();
        };
        head.Children.Add(toggle);
        return head;
    }

    /// <summary>Panel synchronizacji: lista zadań z harmonogramem (przycisk z kalendarzem w nagłówku sekcji).</summary>
    void ShowPlan() => SyncPlanDialog.ShowSingle(() => _cfg.SyncJobs, RunBatch, j => EditJob(j), ShowAddMenu);

    /// <summary>Okno nad którym otwierać pytania i edycję: aktywne (np. panel synchronizacji), inaczej główne.</summary>
    Window? DialogOwner => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Window.GetWindow(this);

    /// <summary>Grupy (zwijane nagłówki) na górze w kolejności z konfiguracji, pod nimi zadania bez grupy.</summary>
    void RebuildSync()
    {
        _syncRows.Children.Clear();
        foreach (var group in _cfg.SyncGroups)
        {
            bool open = !_cfg.SyncGroupsCollapsed.Contains(group);
            _syncRows.Children.Add(MakeGroupRow(group, open));
            if (!open) continue;
            for (int i = 0; i < _cfg.SyncJobs.Count; i++)
                if (_cfg.SyncJobs[i].Group == group) _syncRows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i, indent: 14));
        }
        for (int i = 0; i < _cfg.SyncJobs.Count; i++)
            if (_cfg.SyncJobs[i].Group == null) _syncRows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i, indent: 0));
        SyncPlanDialog.RefreshOpen();

        var hint = new TextBlock
        {
            Text = _cfg.SyncJobs.Count == 0
                ? "Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje zadania z FreeFileSync, a prawy klik na folderze → Dodaj do synchronizacji."
                : "Kliknięcie: edycja, ▶: synchronizacja",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 4, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _syncRows.Children.Add(hint);
    }

    void ShowAddMenu(FrameworkElement anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var create = new MenuItem { Header = "Nowe zadanie…" };
        create.Click += (_, _) => EditJob(null);
        var import = new MenuItem { Header = "Importuj z FreeFileSync…" };
        import.Click += (_, _) => ImportFfs();
        var group = new MenuItem { Header = "Nowa grupa…" };
        group.Click += (_, _) => NewGroup(null);
        cm.Items.Add(create);
        cm.Items.Add(import);
        cm.Items.Add(new Separator());
        cm.Items.Add(group);
        cm.IsOpen = true;
    }

    // ---------------- grupy

    /// <summary>Nagłówek grupy: kliknięcie zwija i rozwija, upuszczenie zadania przenosi je do grupy.</summary>
    Border MakeGroupRow(string group, bool open)
    {
        var jobs = _cfg.SyncJobs.Where(j => j.Group == group).ToList();
        var dock = new DockPanel { LastChildFill = true };
        var chevron = new TextBlock { Text = open ? "▾" : "▸", FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Folder20, FontSize = 14, Margin = new Thickness(2, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(ForegroundProperty, "E3AccentBrush");
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        int scheduled = jobs.Count(j => j.IsScheduled);
        var count = new TextBlock
        {
            Text = scheduled > 0 ? $"{jobs.Count} · ⏱{scheduled}" : jobs.Count.ToString(),
            FontSize = 11,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

        // ▶ fioletowe - wszystkie zadania grupy po kolei (zielone ▶ przy zadaniu uruchamia jedno).
        var runAll = new Button
        {
            Content = "▶",
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11,
            Foreground = GroupRunBrush,
            ToolTip = $"Synchronizuj wszystkie zadania z grupy ({jobs.Count}) po kolei",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            IsEnabled = jobs.Count > 0,
        };
        runAll.Click += (_, e) =>
        {
            e.Handled = true;
            RunBatch(jobs, $"grupę „{group}”");
        };
        DockPanel.SetDock(runAll, Dock.Right);
        dock.Children.Add(runAll);
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        var label = new TextBlock { Text = group, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 5, 4, 3),
            Margin = new Thickness(0, 2, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = $"{group}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")}"
                + (scheduled > 0 ? $", {scheduled} z harmonogramem" : "") + "\nKliknięcie: zwiń / rozwiń. Przeciągnij tu zadanie, aby dodać je do grupy.",
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        // Kliknięcie zwija i rozwija, przeciągnięcie zmienia kolejność grup.
        bool pressed = false;
        Point start = default;
        row.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true;
            start = e.GetPosition(row);
        };
        row.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || _cfg.SyncGroups.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            pressed = false;
            DragDrop.DoDragDrop(row, new DataObject(SyncGroupFormat, group), DragDropEffects.Move);
        };
        row.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) pressed = false;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            if (!_cfg.SyncGroupsCollapsed.Remove(group)) _cfg.SyncGroupsCollapsed.Add(group);
            Rebuild();
            ConfigChanged?.Invoke();
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowGroupMenu(row, group);
        };

        // Upuszczenie zadania na nagłówek: zadanie trafia na koniec grupy.
        // Upuszczenie innej grupy: kreska nad albo pod nagłówkiem, jak przy zadaniach.
        row.AllowDrop = true;
        var basePadding = row.Padding;
        void Hide()
        {
            row.Background = Brushes.Transparent;
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
        }
        void Over(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetData(SyncGroupFormat) is string other)
            {
                int from = _cfg.SyncGroups.IndexOf(other), to = _cfg.SyncGroups.IndexOf(group);
                if (from < 0 || from == to)
                {
                    e.Effects = DragDropEffects.None;
                    Hide();
                    return;
                }
                e.Effects = DragDropEffects.Move;
                bool up = from > to;
                row.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
                row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
                row.Padding = up
                    ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                    : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
                return;
            }
            bool ok = e.Data.GetDataPresent(SyncReorderFormat) && e.Data.GetData(SyncReorderFormat) is int i && i < _cfg.SyncJobs.Count && _cfg.SyncJobs[i].Group != group;
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            if (ok) row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        }
        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) => Hide();
        row.Drop += (_, e) =>
        {
            e.Handled = true;
            Hide();
            if (e.Data.GetData(SyncGroupFormat) is string other)
            {
                int from = _cfg.SyncGroups.IndexOf(other), to = _cfg.SyncGroups.IndexOf(group);
                Dispatcher.InvokeAsync(() => MoveGroup(from, to));
                return;
            }
            if (e.Data.GetData(SyncReorderFormat) is int f && f < _cfg.SyncJobs.Count)
                Dispatcher.InvokeAsync(() => SetGroup(_cfg.SyncJobs[f], group));
        };
        return row;
    }

    void ShowGroupMenu(FrameworkElement anchor, string group)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        int index = _cfg.SyncGroups.IndexOf(group);
        var jobs = _cfg.SyncJobs.Where(j => j.Group == group).ToList();
        Add($"Synchronizuj wszystkie zadania z grupy ({jobs.Count})", () => RunBatch(jobs, $"grupę „{group}”"), jobs.Count > 0);
        cm.Items.Add(new Separator());
        Add("Nowe zadanie w tej grupie…", () => EditJob(null, group: group));
        cm.Items.Add(new Separator());
        Add("Zmień nazwę grupy…", () => RenameGroup(group));
        Add("Przesuń grupę wyżej", () => MoveGroup(index, index - 1), index > 0);
        Add("Przesuń grupę niżej", () => MoveGroup(index, index + 1), index < _cfg.SyncGroups.Count - 1);
        cm.Items.Add(new Separator());
        Add("Usuń grupę (zadania zostają)", () => DeleteGroup(group));
        cm.IsOpen = true;
    }

    /// <summary>Pyta o nazwę grupy; null, gdy anulowano albo nazwa jest pusta lub zajęta.</summary>
    string? AskGroupName(string title, string initial, string? except = null)
    {
        var dlg = new InputDialog(title, "Nazwa grupy, np. „Moje katalogi”, „Na NAS”:", initial) { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return null;
        var name = dlg.Value.Trim();
        if (name.Length == 0) return null;
        if (_cfg.SyncGroups.Any(g => g != except && g.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            App.Ops.Warn($"Grupa „{name}” już istnieje.");
            return null;
        }
        return name;
    }

    /// <summary>Nowa grupa; z menu zadania od razu przenosi do niej to zadanie.</summary>
    void NewGroup(SyncJob? job)
    {
        if (AskGroupName("Nowa grupa", "") is not { } name) return;
        _cfg.SyncGroups.Add(name);
        if (job != null) job.Group = name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void RenameGroup(string group)
    {
        if (AskGroupName("Zmień nazwę grupy", group, except: group) is not { } name || name == group) return;
        _cfg.SyncGroups[_cfg.SyncGroups.IndexOf(group)] = name;
        foreach (var j in _cfg.SyncJobs.Where(j => j.Group == group)) j.Group = name;
        if (_cfg.SyncGroupsCollapsed.Remove(group)) _cfg.SyncGroupsCollapsed.Add(name);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void DeleteGroup(string group)
    {
        foreach (var j in _cfg.SyncJobs.Where(j => j.Group == group)) j.Group = null;
        _cfg.SyncGroups.Remove(group);
        _cfg.SyncGroupsCollapsed.Remove(group);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void MoveGroup(int from, int to)
    {
        if (from < 0 || to < 0 || from >= _cfg.SyncGroups.Count || to >= _cfg.SyncGroups.Count || from == to) return;
        var g = _cfg.SyncGroups[from];
        _cfg.SyncGroups.RemoveAt(from);
        _cfg.SyncGroups.Insert(to, g);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Przenosi zadanie do grupy (na jej koniec) albo poza grupy (null); rozwija grupę docelową.</summary>
    void SetGroup(SyncJob job, string? group)
    {
        if (job.Group == group) return;
        job.Group = group;
        _cfg.SyncJobs.Remove(job);
        _cfg.SyncJobs.Add(job);
        if (group != null) _cfg.SyncGroupsCollapsed.Remove(group);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Indeks sąsiedniego zadania w tej samej grupie (kolejność na liście), -1 gdy brak.</summary>
    int Neighbour(int index, int step)
    {
        var group = _cfg.SyncJobs[index].Group;
        for (int i = index + step; i >= 0 && i < _cfg.SyncJobs.Count; i += step)
            if (_cfg.SyncJobs[i].Group == group) return i;
        return -1;
    }

    Border MakeSyncRow(SyncJob job, int index, double indent)
    {
        var status = SyncRunner.LoadStatus(job);
        var dock = new DockPanel { LastChildFill = true };

        var glyph = new TextBlock
        {
            Text = SyncRunner.ModeGlyph(job.Mode),
            FontSize = 15,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentBrush");
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);

        // ▶ - uruchomienie (jak skrypty w ulubionych). Osobny przycisk, bo kliknięcie w wiersz otwiera edycję.
        var run = new Button
        {
            Content = "▶",
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 11,
            ToolTip = "Synchronizuj (podgląd zmian przed startem)",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        run.SetResourceReference(ForegroundProperty, "E3AccentBrush");
        run.Click += (_, e) =>
        {
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        DockPanel.SetDock(run, Dock.Right);
        dock.Children.Add(run);

        void Badge(string text, Brush? brush, string tip)
        {
            var t = new TextBlock { Text = text, FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            if (brush != null) t.Foreground = brush;
            else t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            DockPanel.SetDock(t, Dock.Right);
            dock.Children.Add(t);
        }
        if (status != null)
        {
            if (status.Ok) Badge("✓", OkBrush, "Ostatnio bez błędów");
            else Badge("!", BackupBrush, "Ostatnie uruchomienie: " + status.Summary);
        }
        // Zadanie z harmonogramem: zegar w kolorze akcentu i delikatne kropkowane podkreślenie nazwy.
        if (job.IsScheduled)
        {
            var clock = new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = Wpf.Ui.Controls.SymbolRegular.Clock20,
                FontSize = 13,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Automatycznie: " + job.DescribeSchedules() + (job.NextRun(DateTime.Now) is { } next ? "\nNastępnie: " + SyncPlanRow.Relative(next) : ""),
            };
            clock.SetResourceReference(ForegroundProperty, "E3AccentBrush");
            DockPanel.SetDock(clock, Dock.Right);
            dock.Children.Add(clock);
        }

        var label = new TextBlock { Text = job.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        if (job.IsScheduled && Application.Current.TryFindResource("E3AccentBrush") is Brush accent)
        {
            var pen = new Pen(accent, 1) { DashStyle = DashStyles.Dot };
            pen.Freeze();
            label.TextDecorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.FontRecommended, TextDecorationUnit.Pixel) };
        }
        dock.Children.Add(label);

        var tip = new List<string> { $"{job.Name} - {SyncRunner.ModeName(job.Mode)}" + (job.Group != null ? $" (grupa „{job.Group}”)" : "") };
        tip.AddRange(job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(job.Mode)}  {p.Right}"));
        tip.Add(job.IsScheduled ? "Automatycznie: " + job.DescribeSchedules() : "Tylko ręcznie");
        if (status != null)
            tip.Add($"Ostatnio: {status.LastRunUtc.ToLocalTime():g}{(status.Scheduled ? " (z harmonogramu)" : "")} - {status.Summary}");
        tip.Add("Kliknięcie: edycja, ▶: synchronizacja");

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 4, 4, 4),
            Margin = new Thickness(indent, 0, 0, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = string.Join("\n", tip),
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        bool pressed = false;
        Point start = default;
        row.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true;
            start = e.GetPosition(row);
        };
        row.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || (_cfg.SyncJobs.Count < 2 && _cfg.SyncGroups.Count == 0)) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            pressed = false; // to przeciąganie, nie kliknięcie
            DragDrop.DoDragDrop(row, new DataObject(SyncReorderFormat, index), DragDropEffects.Move);
        };
        row.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) pressed = false;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            EditJob(job);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowSyncMenu(row, job, index);
        };
        AttachSyncReorder(row, index);
        return row;
    }

    /// <summary>Upuszczenie przeciąganego zadania: kreska nad wierszem (w górę) albo pod nim (w dół), jak w ulubionych.</summary>
    void AttachSyncReorder(Border row, int targetIndex)
    {
        row.AllowDrop = true;
        var basePadding = row.Padding;
        int? From(DragEventArgs e) => e.Data.GetDataPresent(SyncReorderFormat) && e.Data.GetData(SyncReorderFormat) is int i ? i : null;
        void Hide()
        {
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
        }
        void Over(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (From(e) is not int from || from == targetIndex)
            {
                e.Effects = DragDropEffects.None;
                Hide();
                return;
            }
            e.Effects = DragDropEffects.Move;
            bool up = from > targetIndex;
            row.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
            row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            row.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }
        row.DragEnter += Over;
        row.DragOver += Over;
        row.DragLeave += (_, _) => Hide();
        row.Drop += (_, e) =>
        {
            e.Handled = true;
            Hide();
            if (From(e) is int from && from != targetIndex)
                Dispatcher.InvokeAsync(() =>
                {
                    // Upuszczone przy zadaniu z innej grupy - przechodzi do tej grupy.
                    if (from < _cfg.SyncJobs.Count && targetIndex < _cfg.SyncJobs.Count)
                        _cfg.SyncJobs[from].Group = _cfg.SyncJobs[targetIndex].Group;
                    MoveJob(from, targetIndex);
                });
        };
    }

    void ShowSyncMenu(FrameworkElement anchor, SyncJob job, int index)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        Add("Synchronizuj (z podglądem)…", () => RunJob(job, skipPreview: false));
        Add("Synchronizuj od razu", () => RunJob(job, skipPreview: true));
        cm.Items.Add(new Separator());
        Add("Edytuj…", () => EditJob(job));
        Add("Pokaż log", () => ShowLog(job), SyncRunner.HasLog(job));
        if (job.Pairs.Count > 0)
        {
            Add("Pokaż lewy folder", () => ShowInFolderRequested?.Invoke(job.Pairs[0].Left.TrimEnd('\\') + "\\"), Directory.Exists(job.Pairs[0].Left));
            Add("Pokaż prawy folder", () => ShowInFolderRequested?.Invoke(job.Pairs[0].Right.TrimEnd('\\') + "\\"), Directory.Exists(job.Pairs[0].Right));
        }
        int up = Neighbour(index, -1), down = Neighbour(index, 1);
        Add("Przesuń wyżej", () => MoveJob(index, up), up >= 0);
        Add("Przesuń niżej", () => MoveJob(index, down), down >= 0);

        var move = new MenuItem { Header = "Przenieś do grupy" };
        void Target(string header, Action action, bool isCurrent)
        {
            var mi = new MenuItem { Header = header, IsChecked = isCurrent, IsEnabled = !isCurrent };
            mi.Click += (_, _) => action();
            move.Items.Add(mi);
        }
        Target("(bez grupy)", () => SetGroup(job, null), job.Group == null);
        foreach (var g in _cfg.SyncGroups) Target(g, () => SetGroup(job, g), job.Group == g);
        move.Items.Add(new Separator());
        Target("Nowa grupa…", () => NewGroup(job), false);
        cm.Items.Add(move);
        cm.Items.Add(new Separator());
        Add("Usuń zadanie", () => DeleteJob(job));
        cm.IsOpen = true;
    }

    /// <summary>Otwarte okna synchronizacji (po id zadania) - drugie ▶ przy tym samym zadaniu tylko je pokazuje.</summary>
    readonly Dictionary<string, SyncRunDialog> _running = new();

    /// <summary>Okno synchronizacji nie blokuje programu: w trakcie analizy i kopiowania można dalej pracować.</summary>
    void RunJob(SyncJob job, bool skipPreview) => StartJob(job, skipPreview, inBatch: false);

    /// <summary>Uruchamia zadanie (albo pokazuje już otwarte okno tego zadania) i zwraca jego okno.</summary>
    SyncRunDialog StartJob(SyncJob job, bool skipPreview, bool inBatch)
    {
        if (_running.TryGetValue(job.Id, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return open;
        }
        var dlg = new SyncRunDialog(job, skipPreview) { AutoCloseOnSuccess = inBatch };
        _running[job.Id] = dlg;
        dlg.Closed += (_, _) =>
        {
            _running.Remove(job.Id);
            if (dlg.Result != null)
            {
                App.Ops.Status($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}");
                App.Ops.RefreshPanes();
            }
            Rebuild();
        };
        dlg.Show();
        return dlg;
    }

    bool _batchRunning;

    /// <summary>
    /// Uruchamia kilka zadań po kolei, bez podglądu (jak harmonogram). Okna zakończone bez błędów zamykają się
    /// same, a okna z błędem albo wstrzymane zabezpieczeniem zostają otwarte.
    /// </summary>
    void RunBatch(IReadOnlyList<SyncJob> jobs, string what)
    {
        if (jobs.Count == 0) return;
        if (_batchRunning)
        {
            App.Ops.Warn("Kolejka zadań już trwa. Poczekaj, aż się skończy.");
            return;
        }
        if (jobs.Count == 1)
        {
            RunJob(jobs[0], skipPreview: false);
            return;
        }
        bool deletes = jobs.Any(j => j.Mode is SyncMode.Mirror or SyncMode.TwoWay);
        if (MessageBox.Show(DialogOwner,
                $"Uruchomić {what}: {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")} po kolei, bez podglądu zmian?\n\n"
                + string.Join("\n", jobs.Select(j => $"• {j.Name} ({SyncRunner.ModeName(j.Mode)})"))
                + (deletes ? "\n\nTryby lustrzany i obustronny usuwają pliki (do Kosza). Zabezpieczenia działają jak w harmonogramie: para jest wstrzymywana, gdy źródło nie istnieje albo jedna strona jest nagle pusta." : ""),
                "Synchronizacja", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _batchRunning = true;
        int i = 0;
        void Next()
        {
            if (i >= jobs.Count)
            {
                _batchRunning = false;
                App.Ops.Status($"Synchronizacja: zakończono {jobs.Count} {SyncPreview.Pl(jobs.Count, "zadanie", "zadania", "zadań")} ({what})");
                return;
            }
            var job = jobs[i++];
            if (_running.ContainsKey(job.Id))
            {
                Next(); // to zadanie ma już otwarte okno - nie czekamy na nie
                return;
            }
            App.Ops.Status($"Synchronizacja {i} z {jobs.Count}: {job.Name}");
            var dlg = StartJob(job, skipPreview: true, inBatch: true);
            // Następne zadanie dopiero po zamknięciu okna (udane zamyka się samo), żeby okna się nie nakładały.
            // Okno z błędem albo wstrzymane zostaje otwarte - wtedy kolejka idzie dalej od razu.
            bool done = false;
            void Go()
            {
                if (done) return;
                done = true;
                Dispatcher.BeginInvoke(Next);
            }
            dlg.Finished += closesItself =>
            {
                if (!closesItself) Go();
            };
            dlg.Closed += (_, _) => Go();
        }
        Next();
    }

    /// <summary>Z menu folderu: kreator z tym folderem po lewej i podfolderem domyślnego katalogu kopii po prawej.</summary>
    public void AddSyncFor(string folder)
    {
        if (_cfg.SyncCollapsed)
        {
            _cfg.SyncCollapsed = false;
            ApplySyncLayout();
        }
        EditJob(SyncRunner.NewJobFor(folder, _cfg.SyncTargets), isNew: true);
    }

    void EditJob(SyncJob? job, bool isNew = false, string? group = null)
    {
        isNew |= job == null;
        if (job == null && group != null) job = new SyncJob { Excludes = SyncJob.DefaultExcludes(), Group = group };
        var dlg = new SyncJobDialog(job, isNew, _cfg.SyncTargets) { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return;
        var result = dlg.Result;
        int i = isNew || job == null ? -1 : _cfg.SyncJobs.IndexOf(job);
        if (i >= 0) _cfg.SyncJobs[i] = result;
        else _cfg.SyncJobs.Add(result);
        ApplySchedule(result);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void ApplySchedule(SyncJob job)
    {
        try
        {
            SyncScheduler.Apply(job);
            if (job.IsScheduled) App.Ops.Status($"„{job.Name}”: {job.DescribeSchedules()} (Harmonogram zadań Windows)");
        }
        catch (Exception ex)
        {
            try { SyncScheduler.Remove(job); } catch { }
            job.Schedules.Clear();
            App.Ops.Warn("Nie udało się ustawić harmonogramu (zadanie zapisane bez terminów):\n" + ex.Message);
        }
    }

    void EditSyncSettings()
    {
        var dlg = new SyncSettingsDialog(_cfg.SyncTargets) { Owner = DialogOwner };
        if (dlg.ShowDialog() != true) return;
        _cfg.SyncTargets = dlg.Targets;
        ConfigChanged?.Invoke();
        App.Ops.Status(dlg.Targets.Count > 0 ? "Domyślne katalogi kopii: " + string.Join(", ", dlg.Targets) : "Bez domyślnych katalogów kopii");
    }

    void DeleteJob(SyncJob job)
    {
        if (MessageBox.Show(DialogOwner, $"Usunąć zadanie „{job.Name}”?\n\nFoldery i pliki zostają nietknięte. Znika tylko zadanie (i jego wpis w Harmonogramie zadań).",
                "Synchronizacja", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try { SyncScheduler.Remove(job); } catch { }
        SyncRunner.Forget(job);
        _cfg.SyncJobs.Remove(job);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void MoveJob(int from, int to)
    {
        if (from < 0 || from >= _cfg.SyncJobs.Count || to < 0 || to >= _cfg.SyncJobs.Count || from == to) return;
        var j = _cfg.SyncJobs[from];
        _cfg.SyncJobs.RemoveAt(from);
        _cfg.SyncJobs.Insert(to, j);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void ShowLog(SyncJob job)
    {
        var text = SyncRunner.ReadLog(job);
        if (text == null)
        {
            App.Ops.Warn("To zadanie nie ma jeszcze logu.");
            return;
        }
        new ReportDialog($"Log: {job.Name}", text, SyncRunner.LogFile(job)).Show();
    }

    void ImportFfs()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importuj zadania z FreeFileSync",
            Filter = "Konfiguracja FreeFileSync (*.ffs_gui;*.ffs_batch)|*.ffs_gui;*.ffs_batch",
            Multiselect = true,
        };
        if (dlg.ShowDialog(DialogOwner) != true) return;

        var added = new List<string>();
        var notes = new List<string>();
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var imp = FfsImport.Load(file);
                bool dup = _cfg.SyncJobs.Any(j => j.Name.Equals(imp.Job.Name, StringComparison.OrdinalIgnoreCase) &&
                    j.Pairs.Count == imp.Job.Pairs.Count &&
                    j.Pairs.Zip(imp.Job.Pairs).All(p => PathUtil.SamePath(p.First.Left, p.Second.Left) && PathUtil.SamePath(p.First.Right, p.Second.Right)));
                if (dup)
                {
                    notes.Add($"{imp.Job.Name}: już jest na liście - pominięto.");
                    continue;
                }
                _cfg.SyncJobs.Add(imp.Job);
                added.Add($"{imp.Job.Name} ({SyncRunner.ModeName(imp.Job.Mode)})");
                notes.AddRange(imp.Warnings.Select(w => $"{imp.Job.Name}: {w}"));
            }
            catch (Exception ex)
            {
                notes.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }
        if (added.Count > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var msg = added.Count > 0 ? "Zaimportowano:\n" + string.Join("\n", added.Select(a => "• " + a)) : "Nic nie zaimportowano.";
        if (notes.Count > 0) msg += "\n\nUwagi:\n" + string.Join("\n", notes.Select(n => "• " + n));
        if (added.Count > 0) msg += "\n\n▶ przy zadaniu pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz po kliknięciu w zadanie.";
        MessageBox.Show(DialogOwner, msg, "Import z FreeFileSync", MessageBoxButton.OK, notes.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}
