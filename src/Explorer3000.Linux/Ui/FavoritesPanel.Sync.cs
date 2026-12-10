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

/// <summary>Dół panelu ulubionych: zadania synchronizacji (uproszczony FreeFileSync) uruchamiane jednym kliknięciem.</summary>
public sealed partial class FavoritesPanel
{
    static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3CA55C"));

    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Mode}|{j.Schedule?.Describe()}|{s?.LastRunUtc.Ticks}|{s?.Ok}";
    }));

    void BuildSyncSection()
    {
        _rows.Children.Add(new Border { BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(4, 8, 4, 0) });
        var head = new DockPanel { Margin = new Thickness(8, 6, 4, 4) };
        var add = new Button { Content = "+", Padding = new Thickness(8, 0, 8, 1), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        ToolTip.SetTip(add, "Nowe zadanie albo import z FreeFileSync");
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
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);
        head.Children.Add(Look.Text("Synchronizacja", 13, bold: true, muted: true));
        _rows.Children.Add(head);

        for (int i = 0; i < _cfg.SyncJobs.Count; i++)
            _rows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i));

        if (_cfg.SyncJobs.Count == 0)
        {
            _rows.Children.Add(new TextBlock
            {
                Text = "Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje Twoje zadania z FreeFileSync.",
                FontSize = 11,
                Foreground = Look.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 2, 8, 6),
            });
        }
    }

    Border MakeSyncRow(SyncJob job, int index)
    {
        var status = SyncRunner.LoadStatus(job);
        var dock = new DockPanel();
        var glyph = new TextBlock
        {
            Text = job.Mode switch { SyncMode.TwoWay => "⇄", SyncMode.Update => "↗", _ => "→" },
            FontSize = 15,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            Foreground = Look.Accent,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);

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
        if (job.Schedule != null) Badge("⏱", Look.Muted, "Automatycznie: " + job.Schedule.Describe());
        dock.Children.Add(new TextBlock { Text = job.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var tip = new List<string> { $"{job.Name} - {SyncRunner.ModeName(job.Mode)}" };
        tip.AddRange(job.Pairs.Select(p => $"{p.Left}  {(job.Mode == SyncMode.TwoWay ? "⇄" : "→")}  {p.Right}"));
        tip.Add(job.Schedule != null ? "Automatycznie: " + job.Schedule.Describe() : "Tylko ręcznie");
        if (status != null)
            tip.Add($"Ostatnio: {status.LastRunUtc.ToLocalTime():g}{(status.Scheduled ? " (z harmonogramu)" : "")} - {status.Summary}");
        tip.Add("Kliknięcie: podgląd zmian i synchronizacja");

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, string.Join("\n", tip));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        bool pressed = false;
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
        };
        row.PointerReleased += (_, e) =>
        {
            _pointerDown = false;
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        return row;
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
        Add("Pokaż log", () => Desktop.Open(SyncRunner.LogFile(job)), File.Exists(SyncRunner.LogFile(job)));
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

    async void RunJob(SyncJob job, bool skipPreview)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var dlg = new SyncRunWindow(job, skipPreview);
        await dlg.ShowDialog(w);
        if (dlg.Result != null)
        {
            App.Ops.Status($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}");
            App.Ops.RefreshAfterExternalDrop();
        }
        Rebuild();
    }

    async void EditJob(SyncJob? job)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var dlg = new SyncJobWindow(job);
        if (!await dlg.ShowDialog<bool>(w)) return;
        var result = dlg.Result;
        int i = job == null ? -1 : _cfg.SyncJobs.IndexOf(job);
        if (i >= 0) _cfg.SyncJobs[i] = result;
        else _cfg.SyncJobs.Add(result);
        try
        {
            SyncScheduler.Apply(result);
            if (result.Schedule != null) App.Ops.Status($"„{result.Name}”: {result.Schedule.Describe()}");
        }
        catch (Exception ex)
        {
            result.Schedule = null;
            App.Ops.Warn("Nie udało się ustawić harmonogramu:\n" + ex.Message);
        }
        Rebuild();
        ConfigChanged?.Invoke();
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
        if (to < 0 || to >= _cfg.SyncJobs.Count) return;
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
        if (added.Count > 0) msg += "\n\nKliknięcie zadania pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz w „Edytuj…”.";
        await Dialogs.Info(w, "Import z FreeFileSync", msg);
    }
}
