using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>E7: przywracanie migawki restic do wybranego folderu (pełne ścieżki odtwarzane wewnątrz folderu).</summary>
public sealed class ResticRestoreDialog : DialogBase
{
    readonly SyncJob _job;
    readonly ListBox _list = new() { Height = 260, FontFamily = new FontFamily("Consolas"), FontSize = 12 };
    readonly TextBox _target = new();
    readonly TextBlock _status;
    readonly Button _restore = new() { Content = L.T("Przywróć"), MinWidth = 100, IsDefault = true, IsEnabled = false };
    CancellationTokenSource _cts = new(); // nowe dla każdego przywracania (po „Zamknij” w trakcie zostałoby przerwane)
    List<ResticSnapshot> _snaps = new();
    bool _running;

    public ResticRestoreDialog(SyncJob job) : base(L.T($"Przywróć z restic: {job.Name}"), 760)
    {
        _job = job;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.Height;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var head = Label(L.T("Migawki w repozytorium"), size: 14);
        head.FontWeight = FontWeights.SemiBold;
        body.Children.Add(head);
        body.Children.Add(Label(job.Backup?.Target ?? "", secondary: true, size: 12));
        body.Children.Add(Card(_list));
        var tl = Label(L.T("Przywróć do folderu (najlepiej pustego - pliki nie zastąpią oryginałów):"), size: 13);
        tl.Margin = new Thickness(0, 10, 0, 4);
        body.Children.Add(tl);
        _target.Text = Path.Combine(KnownPaths.Profile, "restic-przywrocone");
        var browse = new Button { Content = "…", Margin = new Thickness(4, 0, 0, 0), ToolTip = L.T("Wybierz folder") };
        browse.Click += (_, _) =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder przywracania"), _target.Text, allowRemote: false) is { } f) _target.Text = f;
        };
        var row = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_target);
        body.Children.Add(row);
        _status = Label("", secondary: true, size: 13);
        _status.Margin = new Thickness(0, 8, 0, 0);
        _status.MinHeight = 54; // wynik bywa w trzech liniach
        body.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        _restore.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _restore.Foreground = Look.OnAccent;
        _restore.Click += (_, _) => Restore();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) =>
        {
            if (_running) _cts.Cancel();
            else Close();
        };
        buttons.Children.Add(_restore);
        buttons.Children.Add(close);
        body.Children.Add(buttons);
        SetBody(body);
        _list.SelectionChanged += (_, _) => _restore.IsEnabled = !_running && _list.SelectedIndex >= 0;
        Loaded += async (_, _) => await LoadAsync();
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
        var target = _target.Text.Trim().Trim('"');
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
            if (there.Count > 0 && MessageBox.Show(this,
                    L.T($"Plików z migawki, które już są w tym folderze: {there.Count}. Przywrócenie zastąpi je wersją z migawki, np.:\n\n{string.Join("\n", there.Examples.Select(x => PathUtil.Printable(x)))}\n\nNadpisać?"),
                    L.T("Przywracanie nadpisze pliki"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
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
