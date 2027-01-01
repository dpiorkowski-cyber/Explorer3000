using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Właściwości pliku albo folderu (Linux): ogólne informacje, rozmiar folderu liczony w tle i uprawnienia
/// (właściciel / grupa / pozostali × odczyt / zapis / wykonanie, zapis ósemkowy) ze zmianą przez chmod.
/// Na Windows to samo robi natywne okno właściwości systemu.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class PropertiesWindow : DialogWindow
{
    readonly string _path;
    readonly CheckBox[,] _bits = new CheckBox[3, 3];
    readonly TextBlock _octal = Steady.Room(Look.Text("", 13, bold: true), "7777");
    Button? _apply;
    readonly CancellationTokenSource _cts = new();
    UnixFileMode _original;
    bool _updating;

    static readonly (UnixFileMode R, UnixFileMode W, UnixFileMode X)[] Who =
    {
        (UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute),
        (UnixFileMode.GroupRead, UnixFileMode.GroupWrite, UnixFileMode.GroupExecute),
        (UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute),
    };

    public static void ShowFor(Window owner, IReadOnlyList<FileItem> items, string currentFolder)
    {
        if (items.Count > 1)
        {
            ShowMany(owner, items);
            return;
        }
        var path = items.Count == 1 ? items[0].FullPath : currentFolder;
        if (!Path.Exists(path) && new FileInfo(path).LinkTarget == null) // zerwane dowiązanie też ma właściwości
        {
            _ = Dialogs.Info(owner, L.T("Właściwości"), L.F("Tego elementu już tu nie ma:\n{0}\n\nMógł zostać usunięty albo przeniesiony. Odśwież folder klawiszem F5.", PathUtil.Printable(path)));
            return;
        }
        new PropertiesWindow(path).Show(owner);
    }

    PropertiesWindow(string path) : base(L.T("Właściwości"), 600)
    {
        _path = path;
        bool dir = Directory.Exists(path);
        FileSystemInfo fsi = dir ? new DirectoryInfo(path) : new FileInfo(path);
        Title = L.T($"Właściwości: {fsi.Name}");
        Closed += (_, _) => _cts.Cancel();

        Body.Children.Add(Look.Text(string.IsNullOrEmpty(fsi.Name) ? path : fsi.Name, 15, bold: true));
        var info = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*"), RowSpacing = 4 };
        void Row(string label, string value)
        {
            int r = info.RowDefinitions.Count;
            info.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            var v = new SelectableTextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            info.Children.Add(l);
            info.Children.Add(v);
        }
        Row(L.T("Rodzaj"), dir ? L.T("Folder") : FileKind(fsi.Name));
        // „Otwiera: … [Zmień…]” jak we właściwościach pliku w Windows.
        if (!dir && OpenWith.CanChooseDefault(path))
        {
            int r = info.RowDefinitions.Count;
            info.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(L.T("Otwiera"), 13, muted: true);
            l.VerticalAlignment = VerticalAlignment.Center;
            var current = OpenWith.For(path).Default;
            var app = Steady.Line(new TextBlock { Text = current?.Name ?? L.T("nie wybrano programu"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var change = new Button { Content = L.T("Zmień…"), Padding = new Thickness(10, 2), Margin = new Thickness(12, 0, 0, 0) };
            change.Click += async (_, _) =>
            {
                if (await OpenWith.ChooseDefaultAsync(path, this) is { } chosen) app.Text = chosen.Name;
            };
            var panel = new DockPanel { Children = { change, app } };
            DockPanel.SetDock(change, Dock.Right);
            Grid.SetRow(l, r);
            Grid.SetRow(panel, r);
            Grid.SetColumn(panel, 1);
            info.Children.Add(l);
            info.Children.Add(panel);
        }
        Row(L.T("Położenie"), Path.GetDirectoryName(path) ?? path);
        if (fsi.LinkTarget is { } target) Row(L.T("Dowiązanie do"), target);
        SelectableTextBlock? sizeText = null;
        if (dir)
        {
            Row(L.T("Rozmiar"), L.T("liczę…"));
            sizeText = Steady.Line((SelectableTextBlock)info.Children[^1]);
        }
        else Row(L.T("Rozmiar"), $"{Fmt.Size(((FileInfo)fsi).Length)} ({((FileInfo)fsi).Length:N0} B)");
        Row(L.T("Zmodyfikowany"), FileDate.Text(() => fsi.LastWriteTime, "dd.MM.yyyy HH:mm:ss"));
        Row(L.T("Ostatni dostęp"), FileDate.Text(() => fsi.LastAccessTime, "dd.MM.yyyy HH:mm:ss"));
        if (FileItem.Visible(fsi.Attributes, fsi.Name, false) == false) Row(L.T("Ukryty"), L.T("tak (nazwa zaczyna się od kropki)"));
        var labels = FileLabels.Read(path);
        if (labels.Tags.Count > 0) Row(L.T("Etykiety"), string.Join(", ", labels.Tags));
        if (labels.Comment.Length > 0) Row(L.T("Komentarz"), labels.Comment);
        var (owner, group) = OwnerOf(path);
        Row(L.T("Właściciel"), owner);
        Row(L.T("Grupa"), group);
        Body.Children.Add(info);

        // ---- uprawnienia
        Body.Children.Add(Look.Text(L.T("Uprawnienia"), 14, bold: true));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,90,90,110"), RowSpacing = 2 };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        string[] heads = { L.T("Odczyt"), L.T("Zapis"), dir ? L.T("Wejście") : L.T("Wykonanie") };
        for (int c = 0; c < 3; c++)
        {
            var h = Look.Text(heads[c], 12, muted: true);
            Grid.SetColumn(h, c + 1);
            grid.Children.Add(h);
        }
        string[] who = { L.T("Właściciel"), L.T("Grupa"), L.T("Pozostali") };
        for (int r = 0; r < 3; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(who[r], 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, r + 1);
            grid.Children.Add(l);
            for (int c = 0; c < 3; c++)
            {
                var cb = new CheckBox();
                cb.IsCheckedChanged += (_, _) => UpdateOctal();
                _bits[r, c] = cb;
                Grid.SetRow(cb, r + 1);
                Grid.SetColumn(cb, c + 1);
                grid.Children.Add(cb);
            }
        }
        Body.Children.Add(grid);
        var octalRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        octalRow.Children.Add(Look.Text(L.T("Liczbą (jak w poleceniu chmod):"), 13, muted: true));
        octalRow.Children.Add(_octal);
        Body.Children.Add(octalRow);
        if (!dir)
            Body.Children.Add(Look.Text(L.T("Skrypt albo program uruchomisz po zaznaczeniu „Wykonanie” dla właściciela."), 12, muted: true));
        _apply = AddButton(L.T("Zastosuj"), Apply, primary: true);
        AddButton(L.T("Zamknij"), () => Close());
        Status.Clear();

        try
        {
            _original = File.GetUnixFileMode(path);
            SetChecks(_original);
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie można odczytać uprawnień: {ex.Message}"));
            foreach (var cb in _bits) Pieces.Enable(cb, false, L.T("Nie udało się odczytać uprawnień"));
            Pieces.Enable(_apply, false, L.T("Nie udało się odczytać uprawnień"));
        }

        if (dir && sizeText != null) _ = CountAsync(path, sizeText);
    }

    static string FileKind(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Length > 1 ? L.T($"Plik {ext.TrimStart('.').ToUpperInvariant()}") : L.T("Plik");
    }

    void SetChecks(UnixFileMode mode)
    {
        _updating = true;
        for (int r = 0; r < 3; r++)
        {
            _bits[r, 0].IsChecked = mode.HasFlag(Who[r].R);
            _bits[r, 1].IsChecked = mode.HasFlag(Who[r].W);
            _bits[r, 2].IsChecked = mode.HasFlag(Who[r].X);
        }
        _updating = false;
        UpdateOctal();
    }

    UnixFileMode FromChecks()
    {
        // Bity specjalne (setuid, setgid, sticky) zostają takie, jakie były.
        var mode = _original & (UnixFileMode.SetUser | UnixFileMode.SetGroup | UnixFileMode.StickyBit);
        for (int r = 0; r < 3; r++)
        {
            if (_bits[r, 0].IsChecked == true) mode |= Who[r].R;
            if (_bits[r, 1].IsChecked == true) mode |= Who[r].W;
            if (_bits[r, 2].IsChecked == true) mode |= Who[r].X;
        }
        return mode;
    }

    void UpdateOctal()
    {
        if (_updating) return;
        var mode = FromChecks();
        _octal.Text = Convert.ToString((int)mode & 0xFFF, 8).PadLeft(3, '0');
        if (_apply != null) Pieces.Enable(_apply, mode != _original, L.T("Najpierw zmień coś w tabeli uprawnień"));
    }

    void Apply()
    {
        var mode = FromChecks();
        try
        {
            File.SetUnixFileMode(_path, mode);
            _original = mode;
            UpdateOctal();
            Status.Ok(L.T($"Zapisano uprawnienia {_octal.Text}."));
        }
        catch (Exception ex)
        {
            Status.Error(L.T($"Nie udało się zmienić uprawnień: {ex.Message}"), AdminMode.Available ? [(L.T("Otwórz folder jako administrator"), OpenAsAdmin)] : []);
        }
    }

    void OpenAsAdmin()
    {
        if (AdminMode.Launch(Path.GetDirectoryName(_path) ?? _path) is { } error) Status.Error(error);
    }

    async Task CountAsync(string path, SelectableTextBlock target)
    {
        var ct = _cts.Token;
        try
        {
            var (bytes, files, folders) = await Task.Run(() =>
            {
                long b = 0; int f = 0, d = 0;
                // Bez wchodzenia w dowiązania i inne systemy plików - jak du -x w uproszczeniu.
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    if (e is FileInfo fi) { b += fi.Length; f++; } else d++;
                }
                return (b, f, d);
            }, ct);
            target.Text = L.T($"{Fmt.Size(bytes)} ({bytes:N0} B) · plików {files:N0}, folderów {folders:N0}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            target.Text = L.T($"nie udało się policzyć: {SystemMessages.Explain(ex)}");
        }
    }

    /// <summary>Nazwy właściciela i grupy przez stat (coreutils) - .NET nie podaje uid/gid.</summary>
    static (string Owner, string Group) OwnerOf(string path)
    {
        try
        {
            var psi = new ProcessStartInfo("stat") { RedirectStandardOutput = true, UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("%U|%G");
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(path);
            using var p = Process.Start(psi);
            if (p == null) return ("?", "?");
            var line = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(2000);
            var parts = line.Split('|');
            return parts.Length == 2 ? (parts[0], parts[1]) : ("?", "?");
        }
        catch
        {
            return ("?", "?");
        }
    }

    /// <summary>Kilka zaznaczonych: liczba i łączny rozmiar (foldery liczone w tle).</summary>
    static void ShowMany(Window owner, IReadOnlyList<FileItem> items)
    {
        var w = new InfoWindow(L.T("Właściwości"), L.T($"Zaznaczono {Fmt.Count(items.Count)}"));
        int dirs = items.Count(i => i.IsDirectory);
        long files = items.Where(i => !i.IsDirectory).Sum(i => i.Size ?? 0);
        var total = w.AddRow(L.T("Rozmiar"), dirs > 0 ? L.T("liczę…") : $"{Fmt.Size(files)} ({files:N0} B)", copyable: false);
        w.AddRow(L.T("Foldery / pliki"), $"{dirs} / {items.Count - dirs}", copyable: false);
        w.AddRow(L.T("Położenie"), Path.GetDirectoryName(items[0].FullPath) ?? "", copyable: true);
        w.Show(owner);
        if (dirs == 0) return;
        _ = Task.Run(() =>
        {
            long sum = files;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var d in items.Where(i => i.IsDirectory))
                try { sum += new DirectoryInfo(d.FullPath).EnumerateFiles("*", opts).Sum(f => f.Length); } catch { }
            return sum;
        }).ContinueWith(t => total.Text = t.IsCompletedSuccessfully ? $"{Fmt.Size(t.Result)} ({t.Result:N0} B)" : L.T("nie udało się policzyć"),
            TaskScheduler.FromCurrentSynchronizationContext());
    }
}
