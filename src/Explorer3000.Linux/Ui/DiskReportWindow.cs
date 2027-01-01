using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Raport do czatu AI…” z analizy zajętości: podgląd dokładnie tego tekstu, który trafi do
/// schowka albo pliku, i opcje (długość, głębokość drzewa, anonimizacja nazw, duplikaty). Dane pochodzą z gotowej
/// analizy - zmiana opcji niczego nie skanuje ponownie, tylko duplikaty czytają pliki.
/// </summary>
public sealed class DiskReportWindow : Window
{
    readonly DiskReportSession _session;
    readonly DiskReportSettings _cfg = App.Config.DiskReport;
    readonly ComboBox _limit = Steady.Choice(new() { MinWidth = 140 });
    readonly ComboBox _depth = Steady.Choice(new() { MinWidth = 120 });
    readonly CheckBox _anonymize = new() { Content = L.T("Anonimizuj nazwy") };
    readonly CheckBox _duplicates = new() { Content = L.T("Szukaj duplikatów (od 1 MB)") };
    readonly WorkState _work = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBox _preview;
    readonly TextBlock _length = Steady.Line(Look.Text("", 12, muted: true));
    readonly Button _copy, _save;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    string? _text;
    bool _closed;

    public DiskReportWindow(DiskUsageScanner scanner, DiskNode root)
    {
        _session = new DiskReportSession(scanner, root);
        Title = L.T($"Raport do czatu AI: {PathUtil.DisplayName(root.FullPath)}");
        Width = 1040;
        Height = 760;
        MinWidth = 720;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Topmost = App.Config?.AlwaysOnTop == true;

        // ---------------- góra: co to jest i opcje
        foreach (var n in DiskReportOptions.CharLimits) _limit.Items.Add(DiskReportSession.LimitText(n));
        foreach (var n in DiskReportOptions.TreeDepths) _depth.Items.Add(DiskReportSession.DepthText(n));
        _limit.SelectedIndex = Array.IndexOf(DiskReportOptions.CharLimits, _cfg.MaxChars);
        _depth.SelectedIndex = Array.IndexOf(DiskReportOptions.TreeDepths, _cfg.TreeDepth);
        _anonymize.IsChecked = _cfg.Anonymize;
        ToolTip.SetTip(_limit, L.T("Najwyższa długość raportu. Dłuższe listy są ucinane od najmniejszych pozycji, z dopiskiem, ile pominięto i ile to miejsca."));
        ToolTip.SetTip(_depth, L.T("Ile poziomów podfolderów pokazuje drzewo największych folderów."));
        ToolTip.SetTip(_anonymize, L.T("Nazwy zamienione na numery („folder-012”, „plik-034.mkv”). Zostają znane rozszerzenia i nazwy techniczne, np. node_modules, żeby diagnoza dalej była możliwa."));
        ToolTip.SetTip(_duplicates, L.T("Czyta i porównuje pliki o tym samym rozmiarze, więc na dużym dysku trwa. Odczyt może odświeżyć datę ostatniego dostępu tych plików. Pliki ukryte są pomijane."));
        var options = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        void Option(Control c, string? label = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 20, 4) };
            if (label != null)
            {
                var l = Look.Text(label, 13);
                l.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(l);
            }
            row.Children.Add(c);
            options.Children.Add(row);
        }
        Option(_limit, L.T("Długość do"));
        Option(_depth, L.T("Drzewo"));
        Option(_anonymize);
        Option(_duplicates);
        NoDuplicates();
        var top = new StackPanel { Margin = new Thickness(20, 14, 20, 8) };
        top.Children.Add(Look.Text(DiskReportSession.Intro, 13));
        top.Children.Add(options);
        top.Children.Add(_work);

        // ---------------- podgląd: surowy tekst, bo taki się wkleja
        _preview = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("monospace"),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_preview, ScrollBarVisibility.Auto);
        var card = Look.Framed(_preview);
        card.Margin = new Thickness(20, 0, 20, 0);

        // ---------------- stopka
        _length.VerticalAlignment = VerticalAlignment.Center;
        Steady.SameWidthDigits(_length);
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        _copy = new Button { Content = L.T("Kopiuj"), MinWidth = 100, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        _copy.Classes.Add("accent");
        _copy.Click += async (_, _) => await CopyAsync();
        _save = new Button { Content = L.T("Zapisz .md…"), Margin = new Thickness(12, 0, 8, 0) };
        Ready(false);
        _save.Click += async (_, _) => await SaveAsync();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        foreach (var b in new[] { close, _copy, _save })
        {
            DockPanel.SetDock(b, Dock.Right);
            footer.Children.Add(b);
        }
        footer.Children.Add(_length);

        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(footer);
        body.Children.Add(card);
        Content = body;

        _limit.SelectionChanged += (_, _) => OptionsChanged();
        _depth.SelectionChanged += (_, _) => OptionsChanged();
        _anonymize.IsCheckedChanged += (_, _) => OptionsChanged();
        _duplicates.IsCheckedChanged += async (_, _) => await DuplicatesChangedAsync();
        _timer.Tick += (_, _) => UpdateProgress();
        Opened += async (_, _) => await RefreshAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _session.Dispose();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    async void OptionsChanged()
    {
        _cfg.MaxChars = DiskReportOptions.CharLimits[Math.Max(0, _limit.SelectedIndex)];
        _cfg.TreeDepth = DiskReportOptions.TreeDepths[Math.Max(0, _depth.SelectedIndex)];
        _cfg.Anonymize = _anonymize.IsChecked == true;
        App.Ops.Save();
        await RefreshAsync();
    }

    async Task RefreshAsync()
    {
        // Do czasu nowego tekstu nie da się skopiować starego (np. sprzed włączenia anonimizacji).
        _text = null;
        Ready(false);
        _length.Text = L.T("Układam raport…");
        try
        {
            var text = await _session.RenderAsync(_cfg, _duplicates.IsChecked == true);
            if (text == null || _closed) return;
            _text = text;
            _preview.Text = text;
            _length.Text = DiskReportSession.LengthText(text);
            Ready(true);
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _length.Text = L.T("Nie ma raportu do skopiowania.");
            Failed(L.T($"Nie udało się ułożyć raportu: {SystemMessages.Explain(ex.Message)}"), () => _ = RefreshAsync());
        }
    }

    void Ready(bool ready)
    {
        var why = L.T("Raport się jeszcze układa.");
        Pieces.Enable(_copy, ready, why);
        Pieces.Enable(_save, ready, why);
    }

    void NoDuplicates() => _work.Info(L.T("Duplikaty nie są dodane do raportu. Żeby je dodać, zaznacz „Szukaj duplikatów”."));

    void Failed(string text, Action retry) => _work.Error(text, (L.T("Spróbuj ponownie"), retry));

    async Task DuplicatesChangedAsync()
    {
        if (_duplicates.IsChecked != true)
        {
            _session.StopDuplicates();
            NoDuplicates();
        }
        else if (_session.Duplicates == null)
        {
            _timer.Start();
            var search = _session.FindDuplicatesAsync();
            UpdateProgress();
            try
            {
                if (!await search || _closed) return;
                _work.Ok(L.T("Duplikaty są dodane do raportu."));
            }
            catch (Exception ex)
            {
                if (!_closed) Failed(L.T($"Nie udało się poszukać duplikatów: {SystemMessages.Explain(ex.Message)}"), () => _ = DuplicatesChangedAsync());
                return;
            }
            finally
            {
                // Ponowne zaznaczenie zaczyna nowe szukanie, zanim to się skończy - pasek należy wtedy do nowego.
                if (_session.Finder == null)
                    _timer.Stop();
            }
        }
        await RefreshAsync();
    }

    void UpdateProgress()
    {
        if (_duplicates.IsChecked != true || _session.Finder is not { } f) return; // przerwane jeszcze chwilę się kończy
        _work.Progress(_session.ProgressText, f.Progress.CurrentPath, f.Progress.Fraction);
    }

    async Task CopyAsync()
    {
        if (_text is not { } text || Clipboard is not { } clip) return;
        try
        {
            await clip.SetTextAsync(text);
            Done(L.T("Skopiowano raport do schowka"));
        }
        catch (Exception ex)
        {
            Failed(L.T($"Nie udało się skopiować raportu: {SystemMessages.Explain(ex.Message)}"), () => _ = CopyAsync());
        }
    }

    async Task SaveAsync()
    {
        if (_text is not { } text) return;
        var file = await StorageProvider.SaveAsync(new FilePickerSaveOptions
        {
            Title = L.T("Zapisz raport"),
            SuggestedFileName = DiskReportSession.FileName(DateTime.Now),
            DefaultExtension = "md",
            FileTypeChoices = [new FilePickerFileType(L.T("Pliki Markdown")) { Patterns = ["*.md"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, text, new System.Text.UTF8Encoding(false));
            Done(L.T($"Zapisano {path}"));
        }
        catch (Exception ex)
        {
            Failed(L.T($"Nie udało się zapisać pliku. Wybierz inny folder. {SystemMessages.Explain(ex.Message)}"), () => _ = SaveAsync());
        }
    }

    /// <summary>Potwierdzenie w tym oknie (pasek stanu głównego bywa zasłonięty) i w pasku stanu.</summary>
    void Done(string message)
    {
        if (_closed) return;
        _length.Text = message + (_text == null ? "" : " · " + DiskReportSession.LengthText(_text));
        App.Ops.Status(message);
    }
}
