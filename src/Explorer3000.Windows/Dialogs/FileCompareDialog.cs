using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Porównanie dwóch plików: jedno zdanie z wynikiem i mała tabelka, lewy obok prawego. Zawartość czytana w tle z postępem,
/// zamknięcie okna przerywa. Nie blokuje pracy. Linux: <c>FileCompareWindow</c>.
/// </summary>
sealed class FileCompareDialog : DialogBase
{
    readonly string _left, _right;
    readonly WorkState _work = new();
    readonly TextBlock[,] _cells = new TextBlock[4, 2];
    readonly CancellationTokenSource _closing = new();

    public FileCompareDialog(string left, string right) : base(L.T("Porównaj pliki"), 700)
    {
        (_left, _right) = (left, right);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var table = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var width in new[] { new GridLength(80), new GridLength(1, GridUnitType.Star), new GridLength(16), new GridLength(1, GridUnitType.Star) })
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        for (int i = 0; i < 5; i++) table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        TextBlock Put(TextBlock c, int row, int column)
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            table.Children.Add(c);
            return c;
        }
        var heads = new[] { (L.T("Lewy"), Look.CompareLeft), (L.T("Prawy"), Look.CompareRight) };
        for (int side = 0; side < 2; side++) Put(Pieces.Text(heads[side].Item1, 14, bold: true, color: heads[side].Item2), 0, 1 + 2 * side);
        var names = new[] { L.T("Nazwa"), L.T("Folder"), L.T("Rozmiar"), L.T("Data") };
        for (int i = 0; i < names.Length; i++)
        {
            Put(Pieces.Text(names[i], 13, muted: true), i + 1, 0);
            for (int side = 0; side < 2; side++) _cells[i, side] = Put(Pieces.Line("", 14), i + 1, 1 + 2 * side);
        }
        foreach (var (path, side) in new[] { (left, 0), (right, 1) })
        {
            _cells[0, side].Text = PathUtil.Printable(Path.GetFileName(path)); // układ: jeden wiersz, dłuższy tekst się skraca
            _cells[1, side].Text = PathUtil.Printable(PathUtil.Short(Path.GetDirectoryName(path) ?? "")); // układ: jeden wiersz, dłuższy tekst się skraca
            _cells[0, side].ToolTip = PathUtil.Printable(path);
        }

        var close = Primary(L.T("Zamknij"), Close);
        close.IsCancel = true;
        SetBody(new StackPanel
        {
            Margin = new Thickness(20, 8, 20, 20),
            Children =
            {
                _work, table,
                Buttons(Button(L.T("Pokaż lewy"), () => MainWindow.Reveal(left)), Button(L.T("Pokaż prawy"), () => MainWindow.Reveal(right)), close),
            },
        });
        Loaded += (_, _) => Start();
        Closed += (_, _) => _closing.Cancel();
    }

    async void Start()
    {
        _work.Progress(L.T("Porównuję…"));
        var progress = new Progress<CompareProgress>(p =>
        {
            if (_work.IsRunning && p.BytesTotal > 0) _work.Progress(L.T($"Porównuję zawartość: {Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)}"), null, (double)p.BytesDone / p.BytesTotal);
        });
        try
        {
            var result = await Task.Run(() => FolderCompare.Compare(_left, _right, deep: true, progress, _closing.Token));
            var row = result.Rows[0];
            Fill(2, Bytes(row.LeftSize), Bytes(row.RightSize));
            Fill(3, row.LeftModifiedText, row.RightModifiedText);
            if (row.State == CompareState.Same) _work.Ok(FolderCompare.Verdict(result));
            else _work.Info(FolderCompare.Verdict(result));
        }
        catch (OperationCanceledException) { }
        catch (FileNotFoundException ex) { _work.Error(ex.Message, (L.T("Spróbuj ponownie"), Start)); }
        catch (Exception ex)
        {
            _work.Error(L.T($"Nie udało się porównać: {SystemMessages.Explain(ex)}"), (L.T("Spróbuj ponownie"), Start));
        }
    }

    /// <summary>Dokładnie, bo różnica bywa jednym bajtem.</summary>
    static string Bytes(long? size) => size is { } s ? s < 1024 ? Fmt.Size(s) : $"{Fmt.Size(s)} ({s:N0} B)" : "";

    void Fill(int line, string left, string right)
    {
        for (int side = 0; side < 2; side++)
        {
            var cell = _cells[line, side];
            cell.Text = side == 0 ? left : right;
            if (left == right) cell.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            else cell.Foreground = Look.CompareDifferent;
        }
    }
}
