using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>E7: przywracanie migawki restic do wybranego folderu (pełne ścieżki odtwarzane wewnątrz folderu).</summary>
public sealed class ResticRestoreWindow : DialogWindow
{
    readonly SyncJob _job;
    readonly ListBox _list = new() { Height = 260, FontFamily = new FontFamily("monospace"), FontSize = 12 };
    readonly TextBox _target = new();
    readonly TextBlock _status = Look.Text("", 13, muted: true);
    readonly Button _restore;
    CancellationTokenSource _cts = new(); // nowe dla każdego przywracania (po „Zamknij” w trakcie zostałoby przerwane)
    List<ResticSnapshot> _snaps = new();
    bool _running;

    public ResticRestoreWindow(SyncJob job) : base(L.T($"Przywróć z restic: {job.Name}"), 760)
    {
        _job = job;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Body.Children.Add(Look.Text(L.T("Migawki w repozytorium"), 14, bold: true));
        Body.Children.Add(Look.Text(job.Backup?.Target ?? "", 12, muted: true));
        Body.Children.Add(_list);
        Body.Children.Add(Look.Text(L.T("Przywróć do folderu (najlepiej pustego - pliki nie zastąpią oryginałów):"), 13));
        _target.Text = Path.Combine(KnownPaths.Profile, "restic-przywrocone");
        var browse = Look.Button("…", async () =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder przywracania"), _target.Text) is { } p) _target.Text = p;
        }, L.T("Wybierz folder"));
        browse.Margin = new Thickness(6, 0, 0, 0);
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_target);
        Body.Children.Add(row);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.MinHeight = 54; // wynik bywa w trzech liniach
        Body.Children.Add(_status);
        _restore = AddButton(L.T("Przywróć"), Restore, primary: true);
        _restore.IsEnabled = false;
        AddButton(L.T("Zamknij"), () =>
        {
            if (_running) _cts.Cancel();
            else Close();
        });
        _list.SelectionChanged += (_, _) => _restore.IsEnabled = !_running && _list.SelectedIndex >= 0;
        Opened += async (_, _) => await LoadAsync();
        Closing += (_, _) => _cts.Cancel();
    }

    async Task LoadAsync()
    {
        _status.Text = L.T("Wczytywanie listy migawek…");
        try
        {
            _snaps = await Task.Run(() => ResticBackup.Snapshots(_job, _cts.Token));
            _list.ItemsSource = _snaps.Select(s => $"{s.Time:yyyy-MM-dd HH:mm}  {s.Id[..Math.Min(8, s.Id.Length)]}  {s.Host}  {string.Join(", ", s.Paths)}").ToList();
            _status.Text = _snaps.Count == 0 ? L.T("Repozytorium nie ma jeszcze migawek.") : L.T($"Migawek: {_snaps.Count}. Wybierz jedną.");
            if (_snaps.Count > 0) _list.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    async void Restore()
    {
        if (_running || _list.SelectedIndex < 0) return;
        var snap = _snaps[_list.SelectedIndex];
        var target = (_target.Text ?? "").Trim();
        if (target.StartsWith('~')) target = KnownPaths.Profile + target[1..];
        if (!Path.IsPathFullyQualified(target))
        {
            _status.Text = L.T("Podaj pełną ścieżkę folderu.");
            return;
        }
        _running = true;
        _restore.IsEnabled = false;
        var progress = new Progress<string>(t => _status.Text = t);
        var cts = _cts = new CancellationTokenSource();
        using var busy = App.Ops.Busy(cts.Cancel); // zamknięcie programu pyta
        try
        {
            Directory.CreateDirectory(target);
            _status.Text = L.T("Sprawdzanie folderu docelowego…");
            var there = await Task.Run(() => ResticRestoreCheck.Find(_job, snap.Id, target, cts.Token));
            if (there.Count > 0 && !await Dialogs.Confirm(this, L.T("Przywracanie nadpisze pliki"),
                    L.T($"Plików z migawki, które już są w tym folderze: {there.Count}. Przywrócenie zastąpi je wersją z migawki, np.:\n\n{string.Join("\n", there.Examples.Select(x => PathUtil.Printable(x)))}\n\nNadpisać?"),
                    L.T("Nadpisz"), L.T("Anuluj")))
                _status.Text = L.T("Anulowano - nic nie zmieniono.");
            else
            {
                await Task.Run(() => ResticBackup.Restore(_job, snap.Id, target, cts.Token, progress));
                _status.Text = L.T($"Przywrócono do {target}.");
            }
        }
        catch (OperationCanceledException) { _status.Text = L.T("Przerwano przywracanie."); }
        catch (Exception ex) { _status.Text = ex.Message; }
        _running = false;
        _restore.IsEnabled = _list.SelectedIndex >= 0;
    }
}
