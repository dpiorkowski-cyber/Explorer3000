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
    const string SyncReorderFormat = "Explorer3000.SyncIndex";

    /// <summary>Część podpisu panelu zależna od zadań - zmiana statusu po uruchomieniu z harmonogramu przebudowuje wiersze.</summary>
    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Mode}|{j.DescribeSchedules()}|{s?.LastRunUtc.Ticks}|{s?.Ok}";
    }));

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

    void RebuildSync()
    {
        _syncRows.Children.Clear();
        for (int i = 0; i < _cfg.SyncJobs.Count; i++)
            _syncRows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i));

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
        cm.Items.Add(create);
        cm.Items.Add(import);
        cm.IsOpen = true;
    }

    Border MakeSyncRow(SyncJob job, int index)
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
        if (job.IsScheduled) Badge("⏱", null, "Automatycznie: " + job.DescribeSchedules());

        var label = new TextBlock { Text = job.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var tip = new List<string> { $"{job.Name} - {SyncRunner.ModeName(job.Mode)}" };
        tip.AddRange(job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(job.Mode)}  {p.Right}"));
        tip.Add(job.IsScheduled ? "Automatycznie: " + job.DescribeSchedules() : "Tylko ręcznie");
        if (status != null)
            tip.Add($"Ostatnio: {status.LastRunUtc.ToLocalTime():g}{(status.Scheduled ? " (z harmonogramu)" : "")} - {status.Summary}");
        tip.Add("Kliknięcie: edycja, ▶: synchronizacja");

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 4, 4, 4),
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
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || _cfg.SyncJobs.Count < 2) return;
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
                Dispatcher.InvokeAsync(() => MoveJob(from, targetIndex));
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
        Add("Przesuń wyżej", () => MoveJob(index, index - 1), index > 0);
        Add("Przesuń niżej", () => MoveJob(index, index + 1), index < _cfg.SyncJobs.Count - 1);
        cm.Items.Add(new Separator());
        Add("Usuń zadanie", () => DeleteJob(job));
        cm.IsOpen = true;
    }

    /// <summary>Otwarte okna synchronizacji (po id zadania) - drugie ▶ przy tym samym zadaniu tylko je pokazuje.</summary>
    readonly Dictionary<string, SyncRunDialog> _running = new();

    /// <summary>Okno synchronizacji nie blokuje programu: w trakcie analizy i kopiowania można dalej pracować.</summary>
    void RunJob(SyncJob job, bool skipPreview)
    {
        if (_running.TryGetValue(job.Id, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var dlg = new SyncRunDialog(job, skipPreview);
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

    void EditJob(SyncJob? job, bool isNew = false)
    {
        isNew |= job == null;
        var dlg = new SyncJobDialog(job, isNew, _cfg.SyncTargets) { Owner = Window.GetWindow(this) };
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
            job.Schedules.Clear();
            App.Ops.Warn("Nie udało się ustawić harmonogramu:\n" + ex.Message);
        }
    }

    void EditSyncSettings()
    {
        var dlg = new SyncSettingsDialog(_cfg.SyncTargets) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        _cfg.SyncTargets = dlg.Targets;
        ConfigChanged?.Invoke();
        App.Ops.Status(dlg.Targets.Count > 0 ? "Domyślne katalogi kopii: " + string.Join(", ", dlg.Targets) : "Bez domyślnych katalogów kopii");
    }

    void DeleteJob(SyncJob job)
    {
        if (MessageBox.Show(Window.GetWindow(this), $"Usunąć zadanie „{job.Name}”?\n\nFoldery i pliki zostają nietknięte. Znika tylko zadanie (i jego wpis w Harmonogramie zadań).",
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
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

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
        MessageBox.Show(Window.GetWindow(this), msg, "Import z FreeFileSync", MessageBoxButton.OK, notes.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}
