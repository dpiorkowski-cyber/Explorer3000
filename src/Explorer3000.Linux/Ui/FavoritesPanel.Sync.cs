using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Dolne okienko panelu: zadania synchronizacji (uproszczony FreeFileSync). Kliknięcie w zadanie otwiera edycję,
/// ▶ po prawej uruchamia (z podglądem zmian). Kolejność zmienia się przeciąganiem, jak w ulubionych.
/// </summary>
public sealed partial class FavoritesPanel
{
    static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3CA55C"));
    static readonly DataFormat<string> SyncReorderFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-sync-index");

    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Mode}|{j.DescribeSchedules()}|{s?.LastRunUtc.Ticks}|{s?.Ok}";
    }));

    Control BuildSyncHeader()
    {
        var head = new DockPanel { Margin = new Thickness(8, 6, 4, 4) };
        Button Small(string text, string tip)
        {
            var b = new Button { Content = text, Padding = new Thickness(8, 0, 8, 1), Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(b, tip);
            DockPanel.SetDock(b, Dock.Right);
            head.Children.Add(b);
            return b;
        }
        var add = Small("+", "Nowe zadanie albo import z FreeFileSync");
        add.Click += (_, _) =>
        {
            var cm = new ContextMenu();
            var create = new MenuItem { Header = "Nowe zadanie…" };
            create.Click += (_, _) => EditJob(null);
            var import = new MenuItem { Header = "Importuj z FreeFileSync…" };
            import.Click += (_, _) => ImportFfs();
            cm.Items.Add(create);
            cm.Items.Add(import);
            cm.Open(add);
        };
        Small("⚙", "Ustawienia synchronizacji (domyślne katalogi kopii)").Click += (_, _) => EditSyncSettings();
        Small("≡", "Historia synchronizacji: wszystkie uruchomienia z raportami").Click += (_, _) => SyncHistoryWindow.ShowSingle();

        // Kliknięcie w nazwę sekcji zwija ją do samego nagłówka na dole panelu.
        var toggle = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(toggle, "Zwiń / rozwiń");
        toggle.Children.Add(_syncChevron);
        toggle.Children.Add(Look.Text("Synchronizacja", 13, bold: true, muted: true));
        toggle.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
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
        _syncRows.Children.Add(new TextBlock
        {
            Text = _cfg.SyncJobs.Count == 0
                ? "Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje zadania z FreeFileSync, a prawy klik na folderze → Dodaj do synchronizacji."
                : "Kliknięcie: edycja, ▶: synchronizacja",
            FontSize = 11,
            Foreground = Look.Muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(8, 4, 8, 6),
        });
    }

    Border MakeSyncRow(SyncJob job, int index)
    {
        var status = SyncRunner.LoadStatus(job);
        var dock = new DockPanel();
        var glyph = new TextBlock
        {
            Text = SyncRunner.ModeGlyph(job.Mode),
            FontSize = 15,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            Foreground = Look.Accent,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);

        // ▶ - uruchomienie (jak skrypty w ulubionych). Osobny przycisk, bo kliknięcie w wiersz otwiera edycję.
        var run = new Button
        {
            Content = "▶",
            FontSize = 14,
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = Look.Accent,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(run, "Synchronizuj (podgląd zmian przed startem)");
        run.Click += (_, e) =>
        {
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        DockPanel.SetDock(run, Dock.Right);
        dock.Children.Add(run);

        void Badge(string text, IBrush brush, string tip)
        {
            var t = new TextBlock { Text = text, FontSize = 11, Foreground = brush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(t, tip);
            DockPanel.SetDock(t, Dock.Right);
            dock.Children.Add(t);
        }
        if (status != null)
        {
            if (status.Ok) Badge("✓", OkBrush, "Ostatnio bez błędów");
            else Badge("!", Look.Alert, "Ostatnie uruchomienie: " + status.Summary);
        }
        if (job.IsScheduled) Badge("⏱", Look.Muted, "Automatycznie: " + job.DescribeSchedules());
        dock.Children.Add(new TextBlock { Text = job.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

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
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, string.Join("\n", tip));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;

        bool pressed = false;
        Point start = default;
        PointerPressedEventArgs? pressEvent = null;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowSyncMenu(row, job, index);
                return;
            }
            pressed = props.IsLeftButtonPressed;
            _pointerDown = pressed;
            start = e.GetPosition(row);
            pressEvent = e;
        };
        row.PointerMoved += async (_, e) =>
        {
            if (!pressed || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || _cfg.SyncJobs.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            pressed = false; // to przeciąganie, nie kliknięcie
            _pointerDown = false;
            if (pressEvent == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SyncReorderFormat, index.ToString()));
            try { await DragDrop.DoDragDropAsync(pressEvent, data, DragDropEffects.Move); }
            catch { }
            finally { pressEvent = null; }
        };
        row.PointerReleased += (_, e) =>
        {
            _pointerDown = false;
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            EditJob(job);
        };
        AttachSyncReorder(row, index);
        return row;
    }

    /// <summary>Upuszczenie przeciąganego zadania: kreska nad wierszem (w górę) albo pod nim (w dół), jak w ulubionych.</summary>
    void AttachSyncReorder(Border row, int targetIndex)
    {
        DragDrop.SetAllowDrop(row, true);
        var basePadding = row.Padding;
        static int? From(DragEventArgs e) => e.DataTransfer.TryGetValue(SyncReorderFormat) is { } s && int.TryParse(s, out var i) ? i : null;
        void Hide()
        {
            row.BorderThickness = new Thickness(0);
            row.Padding = basePadding;
        }
        void Over(object? sender, DragEventArgs e)
        {
            if (From(e) is not int from)
            {
                e.DragEffects = DragDropEffects.None;
                return;
            }
            e.Handled = true;
            if (from == targetIndex)
            {
                e.DragEffects = DragDropEffects.None;
                Hide();
                return;
            }
            e.DragEffects = DragDropEffects.Move;
            bool up = from > targetIndex;
            row.BorderBrush = Look.Accent;
            row.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            row.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }
        row.AddHandler(DragDrop.DragEnterEvent, Over);
        row.AddHandler(DragDrop.DragOverEvent, Over);
        row.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Hide());
        row.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            Hide();
            if (From(e) is not int from) return;
            e.Handled = true;
            if (from != targetIndex)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => MoveJob(from, targetIndex));
        });
    }

    void ShowSyncMenu(Control anchor, SyncJob job, int index)
    {
        var cm = new ContextMenu();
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
        Add("Pokaż log", () =>
        {
            var text = SyncRunner.ReadLog(job);
            if (text != null)
                new ReportWindow($"Log: {job.Name}", text, SyncRunner.LogFile(job)).Show();
        }, SyncRunner.HasLog(job));
        if (job.Pairs.Count > 0)
        {
            Add("Pokaż lewy folder", () => ShowInFolderRequested?.Invoke(job.Pairs[0].Left.TrimEnd('/') + "/"), Directory.Exists(job.Pairs[0].Left));
            Add("Pokaż prawy folder", () => ShowInFolderRequested?.Invoke(job.Pairs[0].Right.TrimEnd('/') + "/"), Directory.Exists(job.Pairs[0].Right));
        }
        Add("Przesuń wyżej", () => MoveJob(index, index - 1), index > 0);
        Add("Przesuń niżej", () => MoveJob(index, index + 1), index < _cfg.SyncJobs.Count - 1);
        cm.Items.Add(new Separator());
        Add("Usuń zadanie", () => DeleteJob(job));
        cm.Open(anchor);
    }

    /// <summary>Otwarte okna synchronizacji (po id zadania) - drugie ▶ przy tym samym zadaniu tylko je pokazuje.</summary>
    readonly Dictionary<string, SyncRunWindow> _running = new();

    /// <summary>Okno synchronizacji nie blokuje programu: w trakcie analizy i kopiowania można dalej pracować.</summary>
    void RunJob(SyncJob job, bool skipPreview)
    {
        if (_running.TryGetValue(job.Id, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var dlg = new SyncRunWindow(job, skipPreview);
        _running[job.Id] = dlg;
        dlg.Closed += (_, _) =>
        {
            _running.Remove(job.Id);
            if (dlg.Result != null)
            {
                App.Ops.Status($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}");
                App.Ops.RefreshAfterExternalDrop();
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

    async void EditJob(SyncJob? job, bool isNew = false)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        isNew |= job == null;
        var dlg = new SyncJobWindow(job, isNew, _cfg.SyncTargets);
        if (!await dlg.ShowDialog<bool>(w)) return;
        var result = dlg.Result;
        int i = isNew || job == null ? -1 : _cfg.SyncJobs.IndexOf(job);
        if (i >= 0) _cfg.SyncJobs[i] = result;
        else _cfg.SyncJobs.Add(result);
        try
        {
            SyncScheduler.Apply(result);
            if (result.IsScheduled) App.Ops.Status($"„{result.Name}”: {result.DescribeSchedules()}");
        }
        catch (Exception ex)
        {
            result.Schedules.Clear();
            App.Ops.Warn("Nie udało się ustawić harmonogramu:\n" + ex.Message);
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void EditSyncSettings()
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var dlg = new SyncSettingsWindow(_cfg.SyncTargets);
        if (!await dlg.ShowDialog<bool>(w)) return;
        _cfg.SyncTargets = dlg.Targets;
        ConfigChanged?.Invoke();
        App.Ops.Status(dlg.Targets.Count > 0 ? "Domyślne katalogi kopii: " + string.Join(", ", dlg.Targets) : "Bez domyślnych katalogów kopii");
    }

    async void DeleteJob(SyncJob job)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        if (!await Dialogs.Confirm(w, "Synchronizacja", $"Usunąć zadanie „{job.Name}”?\n\nFoldery i pliki zostają nietknięte. Znika tylko zadanie (i jego wpis w harmonogramie).", "Usuń", "Anuluj"))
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

    async void ImportFfs()
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var files = await w.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importuj zadania z FreeFileSync",
            AllowMultiple = true,
            FileTypeFilter = new[] { new FilePickerFileType("Konfiguracja FreeFileSync") { Patterns = new[] { "*.ffs_gui", "*.ffs_batch" } } },
        });
        var added = new List<string>();
        var notes = new List<string>();
        foreach (var path in files.Select(f => f.TryGetLocalPath()).Where(p => p != null).Cast<string>())
        {
            try
            {
                var imp = FfsImport.Load(path);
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
                notes.AddRange(imp.Warnings.Select(x => $"{imp.Job.Name}: {x}"));
            }
            catch (Exception ex)
            {
                notes.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        if (files.Count == 0) return;
        if (added.Count > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
        var msg = added.Count > 0 ? "Zaimportowano:\n" + string.Join("\n", added.Select(a => "• " + a)) : "Nic nie zaimportowano.";
        if (notes.Count > 0) msg += "\n\nUwagi:\n" + string.Join("\n", notes.Select(n => "• " + n));
        if (added.Count > 0) msg += "\n\n▶ przy zadaniu pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz po kliknięciu w zadanie.";
        await Dialogs.Info(w, "Import z FreeFileSync", msg);
    }
}
