using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Raport do czatu AI…” z analizy zajętości: podgląd dokładnie tego tekstu, który trafi do
/// schowka albo pliku, i opcje (długość, głębokość drzewa, anonimizacja nazw, duplikaty). Dane pochodzą z gotowej
/// analizy - zmiana opcji niczego nie skanuje ponownie, tylko duplikaty czytają pliki.
/// </summary>
public sealed class DiskReportDialog : DialogBase
{
    readonly DiskReportSession _session;
    readonly DiskReportSettings _cfg = App.Config.DiskReport;
    readonly ComboBox _limit = Steady.Choice(new() { MinWidth = 140 });
    readonly ComboBox _depth = Steady.Choice(new() { MinWidth = 120 });
    readonly CheckBox _anonymize = new() { Content = L.T("Anonimizuj nazwy") };
    readonly CheckBox _duplicates = new() { Content = L.T("Szukaj duplikatów (od 1 MB)") };
    readonly WorkState _work = new() { Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBox _preview;
    readonly TextBlock _length = Pieces.Line("", 12, muted: true);
    readonly Button _copy, _save;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    string? _text;
    bool _closed;

    public DiskReportDialog(DiskUsageScanner scanner, DiskNode root) : base(L.T($"Raport do czatu AI: {PathUtil.DisplayName(root.FullPath)}"), 1040)
    {
        _session = new DiskReportSession(scanner, root);
        Height = 760;
        MinWidth = 720;
        MinHeight = 420;
        ResizeMode = ResizeMode.CanResize;

        // ---------------- góra: co to jest i opcje
        foreach (var n in DiskReportOptions.CharLimits) _limit.Items.Add(DiskReportSession.LimitText(n));
        foreach (var n in DiskReportOptions.TreeDepths) _depth.Items.Add(DiskReportSession.DepthText(n));
        _limit.SelectedIndex = Array.IndexOf(DiskReportOptions.CharLimits, _cfg.MaxChars);
        _depth.SelectedIndex = Array.IndexOf(DiskReportOptions.TreeDepths, _cfg.TreeDepth);
        _anonymize.IsChecked = _cfg.Anonymize;
        _limit.ToolTip = L.T("Najwyższa długość raportu. Dłuższe listy są ucinane od najmniejszych pozycji, z dopiskiem, ile pominięto i ile to miejsca.");
        _depth.ToolTip = L.T("Ile poziomów podfolderów pokazuje drzewo największych folderów.");
        _anonymize.ToolTip = L.T("Nazwy zamienione na numery („folder-012”, „plik-034.mkv”). Zostają znane rozszerzenia i nazwy techniczne, np. node_modules, żeby diagnoza dalej była możliwa.");
        _duplicates.ToolTip = L.T("Czyta i porównuje pliki o tym samym rozmiarze, więc na dużym dysku trwa. Odczyt może odświeżyć datę ostatniego dostępu tych plików. Pliki ukryte są pomijane.");
        var options = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        void Option(FrameworkElement c, string? label = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 20, 4) };
            if (label != null)
            {
                var l = Label(label, size: 13);
                l.VerticalAlignment = VerticalAlignment.Center;
                l.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(l);
            }
            c.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(c);
            options.Children.Add(row);
        }
        Option(_limit, L.T("Długość do"));
        Option(_depth, L.T("Drzewo"));
        Option(_anonymize);
        Option(_duplicates);
        NoDuplicates();
        var top = new StackPanel { Margin = new Thickness(20, 4, 20, 8) };
        top.Children.Add(Label(DiskReportSession.Intro, size: 13));
        top.Children.Add(options);
        top.Children.Add(_work);

        // ---------------- podgląd: surowy tekst, bo taki się wkleja
        _preview = new TextBox
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            IsUndoEnabled = false,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var card = Card(_preview);
        card.Margin = new Thickness(20, 0, 20, 0);

        // ---------------- stopka
        _length.VerticalAlignment = VerticalAlignment.Center;
        Steady.SameWidthDigits(_length);
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();
        _copy = new Wpf.Ui.Controls.Button { Content = L.T("Kopiuj"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, MinWidth = 100, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        _copy.Click += (_, _) => CopyReport();
        _save = new Button { Content = L.T("Zapisz .md…"), Margin = new Thickness(12, 0, 8, 0) };
        Ready(false);
        _save.Click += (_, _) => SaveReport();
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
        SetBody(body);

        _limit.SelectionChanged += (_, _) => OptionsChanged();
        _depth.SelectionChanged += (_, _) => OptionsChanged();
        _anonymize.Checked += (_, _) => OptionsChanged();
        _anonymize.Unchecked += (_, _) => OptionsChanged();
        _duplicates.Checked += async (_, _) => await DuplicatesChangedAsync();
        _duplicates.Unchecked += async (_, _) => await DuplicatesChangedAsync();
        _timer.Tick += (_, _) => UpdateProgress();
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _session.Dispose();
        };
    }

    async void OptionsChanged()
    {
        _cfg.MaxChars = DiskReportOptions.CharLimits[Math.Max(0, _limit.SelectedIndex)];
        _cfg.TreeDepth = DiskReportOptions.TreeDepths[Math.Max(0, _depth.SelectedIndex)];
        _cfg.Anonymize = _anonymize.IsChecked == true;
        App.Ops.SaveConfig();
        await RefreshAsync();
    }

    async Task RefreshAsync()
    {
        // Do czasu nowego tekstu nie da się skopiować starego (np. sprzed włączenia anonimizacji).
        _text = null;
        Ready(false);
        _length.Text = L.T("Układam raport…"); // układ: jedna linia o stałej wysokości w stopce
        try
        {
            var text = await _session.RenderAsync(_cfg, _duplicates.IsChecked == true);
            if (text == null || _closed) return;
            _text = text;
            _preview.Text = text; // układ: pole podglądu zajmuje resztę okna i przewija się w środku
            _length.Text = DiskReportSession.LengthText(text); // układ: jak wyżej
            Ready(true);
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _length.Text = L.T("Nie ma raportu do skopiowania."); // układ: jak wyżej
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
                if (_session.Finder == null) _timer.Stop();
            }
        }
        await RefreshAsync();
    }

    void UpdateProgress()
    {
        if (_duplicates.IsChecked != true || _session.Finder is not { } f) return; // przerwane jeszcze chwilę się kończy
        _work.Progress(_session.ProgressText, f.Progress.CurrentPath, f.Progress.Fraction);
    }

    void CopyReport()
    {
        if (_text is not { } text) return;
        if (App.Ops.SetClipboardText(text)) Done(L.T("Skopiowano raport do schowka"));
        else Failed(L.T("Nie udało się skopiować raportu: schowek jest zajęty przez inny program."), CopyReport);
    }

    void SaveReport()
    {
        if (_text is not { } text) return;
        var dlg = new SaveFileDialog
        {
            Title = L.T("Zapisz raport"),
            FileName = DiskReportSession.FileName(DateTime.Now),
            Filter = L.T("Pliki Markdown (*.md)|*.md|Wszystkie pliki|*.*"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, text, new System.Text.UTF8Encoding(false));
            Done(L.T($"Zapisano {dlg.FileName}"));
        }
        catch (Exception ex)
        {
            Failed(L.T($"Nie udało się zapisać pliku. Wybierz inny folder. {SystemMessages.Explain(ex.Message)}"), SaveReport);
        }
    }

    /// <summary>Potwierdzenie w tym oknie (pasek stanu głównego bywa zasłonięty) i w pasku stanu.</summary>
    void Done(string message)
    {
        if (_closed) return;
        // układ: jedna linia o stałej wysokości w stopce
        _length.Text = message + (_text == null ? "" : " · " + DiskReportSession.LengthText(_text));
        App.Ops.Status(message);
    }
}
