using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Wcześniejsze wersje jednego pliku albo folderu ze wszystkich miejsc naraz: migawki btrfs, kopie restic, wersje
/// z synchronizacji. Lista rośnie w miarę szukania, a przywrócenie to zwykła operacja z Ctrl+Z.
/// </summary>
public sealed class EarlierVersionsWindow : Window
{
    static readonly List<EarlierVersionsWindow> Open = new();

    sealed record Row(FileVersion V)
    {
        const string Format = "yyyy-MM-dd HH:mm:ss";
        public string Modified => V.Modified.ToString(Format, CultureInfo.InvariantCulture);
        public string Saved => V.Saved.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        public string Size => V.IsDirectory ? "" : Fmt.Size(V.Size);
        public string From
        {
            get
            {
                var from = V.Repeats > 1 ? L.T($"{V.From} i {V.Repeats - 1:N0} {L.Pl(V.Repeats - 1, "inne miejsce", "inne miejsca", "innych miejsc")}") : V.From;
                return V.IsCurrent ? L.T($"{from} (taka jak teraz)") : from;
            }
        }
    }

    readonly string _path;
    readonly bool _isFolder;
    readonly TextBlock _now = Look.Text("", 12, muted: true), _status = Look.Text("", 12, muted: true);
    readonly DataGrid _grid;
    readonly StackPanel _notes = new() { Spacing = 8, Margin = new Thickness(20, 0, 20, 0) };
    readonly Button _replace, _beside, _open, _reveal;
    readonly QuickLook _quickLook = new();
    readonly CancellationTokenSource _closing = new();
    readonly List<FileVersion> _found = new();
    readonly List<string> _searching = new(), _errors = new();
    /// <summary>Wersje wydobyte do podglądu albo otwarcia: skąd i gdzie leżą.</summary>
    readonly Dictionary<FileVersion, string> _extracted = new(ReferenceEqualityComparer.Instance);
    bool _busy;

    public static void ShowFor(string path)
    {
        path = PathUtil.Normalize(path);
        if (Open.FirstOrDefault(w => PathUtil.SamePath(w._path, path)) is { } open)
        {
            open.Activate();
            return;
        }
        new EarlierVersionsWindow(path).Show();
    }

    EarlierVersionsWindow(string path)
    {
        _path = path;
        _isFolder = Directory.Exists(path);
        Title = L.T($"Wcześniejsze wersje: {Path.GetFileName(path)}");
        Width = 980;
        Height = 560;
        MinWidth = 640;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config.AlwaysOnTop;

        var heading = Look.Text(path, 15, bold: true);
        heading.TextWrapping = TextWrapping.NoWrap;
        heading.TextTrimming = TextTrimming.PrefixCharacterEllipsis;
        ToolTip.SetTip(heading, path);
        var top = new StackPanel { Spacing = 2, Margin = new Thickness(20, 14, 20, 10) };
        top.Children.Add(heading);
        top.Children.Add(_now);

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = false,
            CanUserResizeColumns = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 28,
            Margin = new Thickness(20, 0, 20, 10),
        };
        DataGridTextColumn Column(string header, string property, double width) =>
            new() { Header = header, Binding = new Binding(property), Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star) };
        if (!_isFolder)
        {
            _grid.Columns.Add(Column(L.T("Zmieniony"), nameof(Row.Modified), 190));
            _grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = L.T("Rozmiar"),
                Width = new DataGridLength(110),
                CellTemplate = new FuncDataTemplate<Row>((_, _) =>
                {
                    var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0) };
                    t.Bind(TextBlock.TextProperty, new Binding(nameof(Row.Size)));
                    return t;
                }, supportsRecycling: true),
            });
        }
        _grid.Columns.Add(Column(L.T("Kopia z dnia"), nameof(Row.Saved), 160));
        _grid.Columns.Add(Column(L.T("Skąd"), nameof(Row.From), 0));
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.DoubleTapped += (_, _) => _ = OpenSelected();

        _replace = Look.Button(L.T("Zastąp obecny plik"), () => _ = Restore(beside: false), L.T("Obecny plik trafi do kosza. Ctrl+Z przywraca go z powrotem."));
        _replace.Classes.Add("accent");
        _replace.IsVisible = !_isFolder;
        _beside = Look.Button(L.T("Przywróć obok"), () => _ = Restore(beside: true), L.T("Osobna kopia w tym samym folderze, z datą w nazwie. Nic nie jest zastępowane."));
        _open = Look.Button(_isFolder ? L.T("Otwórz w panelu") : L.T("Otwórz"), () => _ = OpenSelected(),
            _isFolder ? L.T("Folder z tego dnia, tylko do odczytu. Można z niego skopiować pojedyncze pliki, także te już usunięte.") : null);
        _reveal = Look.Button(L.T("Pokaż w folderze"), () =>
        {
            if (Selected?.Path is { } at) MainWindow.Reveal(at);
        });
        _reveal.IsVisible = !_isFolder;
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _replace, _beside, _open, _reveal } });
        _status.Margin = new Thickness(20, 6, 20, 0);

        var bottom = new StackPanel();
        bottom.Children.Add(_notes);
        bottom.Children.Add(_status);
        bottom.Children.Add(footer);
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(top);
        body.Children.Add(bottom);
        body.Children.Add(_grid);
        var all = new Panel();
        all.Children.Add(body);
        all.Children.Add(_quickLook);
        Content = all;

        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        Open.Add(this);
        Closed += (_, _) =>
        {
            Open.Remove(this);
            _closing.Cancel();
        };
        Search();
    }

    FileVersion? Selected => (_grid.SelectedItem as Row)?.V;

    void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_quickLook.IsOpen) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Space when _grid.IsKeyboardFocusWithin && Selected is { IsDirectory: false }: _ = Preview(); break;
            case Key.Enter when _grid.IsKeyboardFocusWithin && Selected != null: _ = OpenSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    // =====================================================================
    // Szukanie
    // =====================================================================

    void Search()
    {
        _found.Clear();
        _notes.Children.Clear();
        ShowNow();
        var sources = FileVersions.Sources(_path, App.Config.SyncJobs);
        foreach (var source in sources)
        {
            if (source.Find == null) AddHint(source);
            else if (source.AsksPassword) AddQuestion(source);
            else _ = LookInto(source);
        }
        ShowFound();
    }

    void ShowNow()
    {
        var file = new FileInfo(_path);
        _now.Text = _isFolder ? L.T("Folder z wybranego dnia można otworzyć i odzyskać z niego także usunięte pliki.")
            : file.Exists ? L.T($"Teraz: zmieniony {FileDate.Local(file).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}, {Fmt.Size(file.Length)}")
            : L.T("Tego pliku już tu nie ma.");
    }

    async Task LookInto(FileVersionSource source)
    {
        _searching.Add(source.Title);
        ShowFound();
        try
        {
            var found = await Task.Run(() => source.Find!(_closing.Token));
            _found.AddRange(found);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _errors.Add($"{source.Title}: {ex.Message}");
        }
        _searching.Remove(source.Title);
        if (!_closing.IsCancellationRequested) ShowFound();
    }

    void ShowFound()
    {
        var keep = Selected;
        var rows = FileVersions.Merge(_found, _path).Select(v => new Row(v)).ToList();
        _grid.ItemsSource = rows;
        _grid.SelectedItem = rows.FirstOrDefault(r => keep != null && r.V.Path == keep.Path && r.V.Saved == keep.Saved && r.V.From == keep.From)
                             ?? rows.FirstOrDefault(r => !r.V.IsCurrent) ?? rows.FirstOrDefault();
        var parts = new List<string>();
        if (_searching.Count > 0) parts.Add(L.T($"Szukam: {string.Join(", ", _searching)}…"));
        else if (rows.Count == 0) parts.Add(_notes.Children.Count > 0 ? L.T("W miejscach, do których program ma dostęp, nie ma wcześniejszych wersji.")
            : L.T("Nie ma wcześniejszych wersji. Program szuka ich w migawkach systemu (btrfs), w kopiach zapasowych restic i w synchronizacji z zachowywaniem wersji."));
        else parts.Add(L.T($"Wersji: {rows.Count:N0}"));
        parts.AddRange(_errors);
        _status.Text = string.Join("\n", parts);
        UpdateButtons();
        if (rows.Count > 0 && !_grid.IsKeyboardFocusWithin && !_quickLook.IsOpen) Dispatcher.UIThread.Post(() => _grid.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Miejsce, do którego nie ma dostępu, i polecenie, które go daje.</summary>
    void AddHint(FileVersionSource source)
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Look.Text(source.Hint ?? "", 13));
        if (source.Command is { } command)
        {
            var copy = Look.Button(L.T("Kopiuj"), () => _ = Clipboard?.SetTextAsync(command) ?? Task.CompletedTask);
            var line = new DockPanel();
            DockPanel.SetDock(copy, Dock.Right);
            line.Children.Add(copy);
            line.Children.Add(new SelectableTextBlock { Text = command, FontFamily = CodeText.Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(line);
        }
        _notes.Children.Add(Look.Framed(body));
    }

    /// <summary>Miejsce za hasłem administratora: dopiero na kliknięcie.</summary>
    void AddQuestion(FileVersionSource source)
    {
        var body = new DockPanel();
        var frame = Look.Framed(body);
        var show = Look.Button(L.T("Pokaż…"), () =>
        {
            _notes.Children.Remove(frame);
            _ = LookInto(source);
        });
        DockPanel.SetDock(show, Dock.Right);
        body.Children.Add(show);
        var text = Look.Text(L.T("Są tu też migawki snappera, które czyta tylko administrator. System może zapytać o hasło."), 13);
        text.VerticalAlignment = VerticalAlignment.Center;
        body.Children.Add(text);
        _notes.Children.Add(frame);
    }

    // =====================================================================
    // Co z wersją
    // =====================================================================

    void UpdateButtons()
    {
        var v = _busy ? null : Selected;
        _replace.IsEnabled = v is { IsCurrent: false };
        _beside.IsEnabled = v != null;
        _open.IsEnabled = v is { IsDirectory: false } or { Path: not null };
        _reveal.IsEnabled = v?.Path != null;
    }

    async Task Work(Func<FileVersion, Task> work)
    {
        if (_busy || Selected is not { } version) return;
        _busy = true;
        UpdateButtons();
        try { await work(version); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { await Dialogs.Info(this, L.T("Wcześniejsze wersje"), ex.Message); }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    Task Restore(bool beside) => Work(async version =>
    {
        if (await App.Ops.RestoreVersionAsync(version, _extracted.GetValueOrDefault(version), _path, beside) is not { } done) return;
        ShowNow();
        ShowFound();
        _status.Text = beside || version.IsDirectory ? L.T($"Przywrócono obok: {Path.GetFileName(done)}") : L.T("Przywrócono. Poprzedni plik jest w koszu, a Ctrl+Z w głównym oknie cofa zamianę.");
    });

    Task OpenSelected() => Work(async version =>
    {
        if (version.IsDirectory)
        {
            if (version.Path != null) MainWindow.ShowFolder(version.Path);
        }
        else if (await Readable(version) is { } file) await OpenWith.OpenAsync(file);
    });

    Task Preview() => Work(async version =>
    {
        if (await Readable(version) is not { } file) return;
        _quickLook.Open(_ => new FileItem { Name = Path.GetFileName(_path), FullPath = file, Modified = version.Modified, Size = version.Size },
            () => _ = OpenSelected(), () => _grid.Focus());
    });

    /// <summary>Ścieżka do czytania; wersja spoza dysku jest wydobywana raz, do folderu tymczasowego sprzątanego jak ten po archiwach.</summary>
    async Task<string?> Readable(FileVersion version)
    {
        if (version.Path != null) return version.Path;
        if (_extracted.TryGetValue(version, out var ready) && File.Exists(ready)) return ready;
        if (RemoteOpenGuard.NotEnoughSpace(Archives.TempRoot, Path.GetFileName(_path), version.Size) is { } noSpace) throw new IOException(noSpace);
        var into = Path.Combine(Archives.TempRoot, "wersja-" + Guid.NewGuid().ToString("N")[..8]);
        return _extracted[version] = await App.Ops.ExtractVersionAsync(version, into, _closing.Token);
    }
}
