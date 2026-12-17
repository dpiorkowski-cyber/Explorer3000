using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Explorer3000.Android.Services;
using Explorer3000.Models;
using Explorer3000.Services;

using Button = Avalonia.Controls.Button;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Panel plików na telefon: „Ten telefon” (nośniki), foldery i pliki; dotknięcie folderu - wejście,
/// strzałka albo systemowe „Wstecz” - folder wyżej. Sortowanie jak na desktopie (<see cref="FileItem.Compare"/>).
/// </summary>
public sealed class FilePane : DockPanel
{
    readonly Button _up;
    readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _path = new() { FontSize = 12, Opacity = 0.6, TextTrimming = TextTrimming.PrefixCharacterEllipsis };
    readonly StackPanel _titles;
    readonly ListBox _list = new() { Background = Brushes.Transparent };
    readonly TextBlock _message = new() { Margin = new Thickness(24), Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    /// <summary>Bieżący folder; null - „Ten telefon”.</summary>
    string? _current;
    List<PhoneVolume> _volumes = new();
    CancellationTokenSource? _cts;

    public FilePane()
    {
        _up = new Button
        {
            Width = 48,
            Height = 48,
            Background = Brushes.Transparent,
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Look.BackGeo,
                Stroke = Brushes.Gray,
                StrokeThickness = 2,
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
            },
        };
        _up.Click += (_, _) => GoUp();

        _titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _title, _path } };
        var header = new DockPanel { Margin = new Thickness(4, 4, 12, 4), MinHeight = 48 };
        DockPanel.SetDock(_up, Dock.Left);
        header.Children.Add(_up);
        header.Children.Add(_titles);
        var bar = new Border
        {
            Child = header,
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)),
        };
        DockPanel.SetDock(bar, Dock.Top);
        Children.Add(bar);

        DockPanel.SetDock(_message, Dock.Top);
        Children.Add(_message);

        // Wiersz ok. 56 dp jak listy w aplikacjach Androida (Fluent ma dla ListBoxItem większe marginesy - pod mysz).
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(12, 4)) },
        });
        _list.ItemTemplate = new FuncDataTemplate<FileItem>((item, _) => Row(item), supportsRecycling: false);
        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is not FileItem item) return;
            _list.SelectedItem = null; // dotknięcie to otwarcie, nie zaznaczenie
            Open(item);
        };
        Children.Add(_list);

        Navigate(null);
    }

    /// <summary>Folder wyżej (nośnik - „Ten telefon”). False, gdy już w „Ten telefon” (wtedy „Wstecz” zamyka program).</summary>
    public bool GoUp()
    {
        if (_current == null) return false;
        bool isRoot = _volumes.Any(v => string.Equals(v.Root, _current, StringComparison.Ordinal));
        Navigate(isRoot ? null : Path.GetDirectoryName(_current));
        return true;
    }

    /// <summary>Odświeżenie bieżącego widoku (np. po powrocie do programu - mogła dojść karta SD).</summary>
    public void Refresh() => Navigate(_current);

    void Open(FileItem item)
    {
        if (item.IsDirectory || item.IsDrive) Navigate(item.FullPath);
        // Otwieranie plików w innych aplikacjach (FileProvider) - następny krok.
    }

    async void Navigate(string? path)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _current = path;
        UpdateHeader();
        _message.IsVisible = false;
        try
        {
            var items = await Task.Run(() => path == null ? Volumes() : Enumerate(path, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;
            _list.ItemsSource = items;
            if (items.Count == 0) ShowMessage(path == null ? L.T("Nie znaleziono pamięci telefonu.") : L.T("Folder jest pusty."));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _list.ItemsSource = null;
            ShowMessage(ex is UnauthorizedAccessException
                ? L.T("Brak dostępu do tego folderu.")
                : L.T($"Nie można otworzyć folderu.\n{ex.Message}"));
        }
    }

    void ShowMessage(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
    }

    void UpdateHeader()
    {
        _up.IsVisible = _current != null;
        _titles.Margin = new Thickness(_current == null ? 12 : 0, 0, 0, 0);
        if (_current == null)
        {
            _title.Text = L.T("Ten telefon");
            _path.Text = "";
            _path.IsVisible = false;
            return;
        }
        var volume = _volumes.FirstOrDefault(v => string.Equals(v.Root, _current, StringComparison.Ordinal));
        _title.Text = volume?.Name ?? Path.GetFileName(_current);
        _path.Text = _current;
        _path.IsVisible = true;
    }

    List<FileItem> Volumes()
    {
        var volumes = PhoneVolumes.List();
        _volumes = volumes;
        return volumes.Select(v => new FileItem
        {
            Name = v.Name,
            FullPath = v.Root,
            IsDirectory = true,
            IsDrive = true,
            DriveUsage = v.Total > 0 ? 1.0 - (double)v.Free / v.Total : 0,
            DriveSpaceText = v.Total > 0 ? L.T($"{Fmt.Size(v.Free)} wolne z {Fmt.Size(v.Total)}") : "",
        }).ToList();
    }

    static List<FileItem> Enumerate(string path, CancellationToken ct)
    {
        var list = new List<FileItem>();
        // Jak na Linuksie: bez IgnoreInaccessible folder bez uprawnień daje komunikat, a nie pustą listę.
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (!FileItem.Visible(fsi.Attributes, fsi.Name, showHidden: false)) continue;
            try
            {
                bool dir = fsi is DirectoryInfo;
                list.Add(new FileItem
                {
                    Name = fsi.Name,
                    FullPath = fsi.FullName,
                    IsDirectory = dir,
                    Modified = fsi.LastWriteTime,
                    Created = fsi.CreationTime,
                    Attributes = fsi.Attributes,
                    Size = dir ? null : ((FileInfo)fsi).Length,
                });
            }
            catch { } // plik zniknął w trakcie
        }
        list.Sort((a, b) => FileItem.Compare(a, b, "Name", descending: false));
        return list;
    }

    static Control Row(FileItem? item)
    {
        if (item == null) return new Panel();
        string details = item.IsDrive ? item.DriveSpaceText
            : item.IsDirectory ? item.ModifiedText
            : $"{item.SizeText}   {item.ModifiedText}";
        var texts = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = item.Name, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = details, FontSize = 12, Opacity = 0.6 },
            },
        };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("44,*"),
            MinHeight = 48,
        };
        grid.Children.Add(Look.Icon(item, 28));
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        return grid;
    }
}
