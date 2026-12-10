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

/// <summary>Dół panelu ulubionych: zadania synchronizacji (uproszczony FreeFileSync) uruchamiane jednym kliknięciem.</summary>
public sealed partial class FavoritesPanel
{
    static readonly Brush OkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x3C, 0xA5, 0x5C)));

    /// <summary>Część podpisu panelu zależna od zadań - zmiana statusu po uruchomieniu z harmonogramu przebudowuje wiersze.</summary>
    string SyncSignature() => string.Join("\n", _cfg.SyncJobs.Select(j =>
    {
        var s = SyncRunner.LoadStatus(j);
        return $"{j.Id}|{j.Name}|{j.Mode}|{j.Schedule?.Describe()}|{s?.LastRunUtc.Ticks}|{s?.Ok}";
    }));

    void BuildSyncSection()
    {
        var head = new DockPanel { Margin = new Thickness(8, 14, 4, 4) };
        var add = new Button
        {
            Content = "+",
            Padding = new Thickness(8, 0, 8, 1),
            ToolTip = "Nowe zadanie albo import z FreeFileSync",
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        add.Click += (_, _) => ShowAddMenu(add);
        DockPanel.SetDock(add, Dock.Right);
        head.Children.Add(add);
        var title = new TextBlock { Text = "Synchronizacja", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        head.Children.Add(title);
        var line = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(4, 8, 4, 0) };
        line.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        _rows.Children.Add(line);
        _rows.Children.Add(head);

        for (int i = 0; i < _cfg.SyncJobs.Count; i++)
            _rows.Children.Add(MakeSyncRow(_cfg.SyncJobs[i], i));

        if (_cfg.SyncJobs.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = "Zadania kopii i synchronizacji folderów. „+” tworzy nowe albo importuje Twoje zadania z FreeFileSync.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Margin = new Thickness(8, 2, 8, 6),
                Opacity = 0.8,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            _rows.Children.Add(hint);
        }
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
            Text = job.Mode switch { SyncMode.TwoWay => "⇄", SyncMode.Update => "↗", _ => "→" },
            FontSize = 15,
            Width = 16,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentBrush");
        DockPanel.SetDock(glyph, Dock.Left);
        dock.Children.Add(glyph);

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
        if (job.Schedule != null) Badge("⏱", null, "Automatycznie: " + job.Schedule.Describe());

        var label = new TextBlock { Text = job.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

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
            Cursor = Cursors.Hand,
            ToolTip = string.Join("\n", tip),
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        bool pressed = false;
        row.MouseLeftButtonDown += (_, _) => pressed = true;
        row.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) pressed = false;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            RunJob(job, skipPreview: false);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowSyncMenu(row, job, index);
        };
        return row;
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
        Add("Pokaż log", () => ShowLog(job), File.Exists(SyncRunner.LogFile(job)));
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

    void RunJob(SyncJob job, bool skipPreview)
    {
        var dlg = new SyncRunDialog(job, skipPreview) { Owner = Window.GetWindow(this) };
        dlg.ShowDialog();
        if (dlg.Result != null)
        {
            App.Ops.Status($"Synchronizacja „{job.Name}”: {dlg.Result.Summary()}");
            App.Ops.RefreshPanes();
        }
        Rebuild();
    }

    void EditJob(SyncJob? job)
    {
        var dlg = new SyncJobDialog(job) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        var result = dlg.Result;
        int i = job == null ? -1 : _cfg.SyncJobs.IndexOf(job);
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
            if (job.Schedule != null) App.Ops.Status($"„{job.Name}”: {job.Schedule.Describe()} (Harmonogram zadań Windows)");
        }
        catch (Exception ex)
        {
            job.Schedule = null;
            App.Ops.Warn("Nie udało się ustawić harmonogramu:\n" + ex.Message);
        }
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
        if (to < 0 || to >= _cfg.SyncJobs.Count) return;
        var j = _cfg.SyncJobs[from];
        _cfg.SyncJobs.RemoveAt(from);
        _cfg.SyncJobs.Insert(to, j);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    static void ShowLog(SyncJob job)
    {
        try { Process.Start(new ProcessStartInfo(SyncRunner.LogFile(job)) { UseShellExecute = true }); }
        catch (Exception ex) { App.Ops.Warn("Nie udało się otworzyć logu:\n" + ex.Message); }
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
        if (added.Count > 0) msg += "\n\nKliknięcie zadania pokazuje podgląd zmian przed synchronizacją. Harmonogram ustawisz w „Edytuj…”.";
        MessageBox.Show(Window.GetWindow(this), msg, "Import z FreeFileSync", MessageBoxButton.OK, notes.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}
