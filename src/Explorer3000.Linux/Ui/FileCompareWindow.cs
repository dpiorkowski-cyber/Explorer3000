using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Porównanie dwóch plików: jedno zdanie z wynikiem i mała tabelka, lewy obok prawego. Zawartość czytana w tle z postępem,
/// zamknięcie okna przerywa. Nie blokuje pracy.
/// </summary>
sealed class FileCompareWindow : DialogWindow
{
    readonly string _left, _right;
    readonly WorkState _work = new();
    readonly TextBlock[,] _cells = new TextBlock[4, 2];
    readonly CancellationTokenSource _closing = new();

    public FileCompareWindow(string left, string right) : base(L.T("Porównaj pliki"), 700)
    {
        (_left, _right) = (left, right);
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Body.Children.Add(_work);

        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("80,*,16,*"), RowDefinitions = new RowDefinitions("28,28,28,28,28") };
        T Put<T>(T c, int row, int column) where T : Control
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            table.Children.Add(c);
            return c;
        }
        var heads = new[] { (L.T("Lewy"), Look.CompareLeft), (L.T("Prawy"), Look.CompareRight) };
        for (int side = 0; side < 2; side++) Put(Look.Text(heads[side].Item1, 14, bold: true), 0, 1 + 2 * side).Foreground = heads[side].Item2;
        var names = new[] { L.T("Nazwa"), L.T("Folder"), L.T("Rozmiar"), L.T("Data") };
        for (int i = 0; i < names.Length; i++)
        {
            Put(Look.Text(names[i], 13, muted: true), i + 1, 0);
            for (int side = 0; side < 2; side++) _cells[i, side] = Put(Pieces.Line("", 14), i + 1, 1 + 2 * side);
        }
        foreach (var (path, side) in new[] { (left, 0), (right, 1) })
        {
            _cells[0, side].Text = PathUtil.Printable(Path.GetFileName(path)); // układ: jeden wiersz, dłuższy tekst się skraca
            _cells[1, side].Text = PathUtil.Printable(PathUtil.Short(Path.GetDirectoryName(path) ?? "")); // układ: jeden wiersz, dłuższy tekst się skraca
            ToolTip.SetTip(_cells[0, side], PathUtil.Printable(path));
        }
        Body.Children.Add(table);

        AddButton(L.T("Pokaż lewy"), () => MainWindow.Reveal(left));
        AddButton(L.T("Pokaż prawy"), () => MainWindow.Reveal(right));
        AddButton(L.T("Zamknij"), Close, primary: true);
        Opened += (_, _) => Start();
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
        (_cells[line, 0].Text, _cells[line, 1].Text) = (left, right);
        _cells[line, 1].Foreground = _cells[line, 0].Foreground = left == right ? Look.TextColor : Look.CompareDifferent;
    }
}
