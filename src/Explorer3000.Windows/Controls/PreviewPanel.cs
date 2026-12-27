using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Okienko podglądu (menu Widok, Alt+P): zaznaczony plik aktywnego panelu. Obrazy wprost, tekst i kod
/// (początek pliku), reszta przez miniaturę powłoki Windows (PDF, filmy, Office), foldery z liczbą elementów.
/// Ładuje w tle, z krótką zwłoką - szybkie przechodzenie strzałkami nie czyta każdego pliku.
/// </summary>
public sealed class PreviewPanel : UserControl
{
    public event Action? CloseRequested;

    readonly ContentControl _view = new() { Focusable = false };
    readonly StackPanel _info = new() { Margin = new Thickness(12, 8, 12, 12) };
    readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    CancellationTokenSource? _cts;
    FileItem? _pending;
    int _pendingCount;
    string? _shownPath;

    public PreviewPanel()
    {
        var title = new TextBlock { Text = L.T("Podgląd"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var close = new Button { Content = "✕", Padding = new Thickness(7, 1, 7, 2), FontSize = 11, ToolTip = L.T("Zamknij podgląd (Alt+P)"), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        close.Click += (_, _) => CloseRequested?.Invoke();
        var header = new DockPanel { Margin = new Thickness(12, 6, 6, 4) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(title);

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var infoScroll = new ScrollViewer { Content = _info, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 220 };
        DockPanel.SetDock(infoScroll, Dock.Bottom);
        root.Children.Add(infoScroll);
        root.Children.Add(new Border { Margin = new Thickness(8, 0, 8, 0), Child = _view });

        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(3),
            Child = root,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        Content = frame;

        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            _ = LoadAsync(_pending, _pendingCount);
        };
        ShowMessage(L.T("Zaznacz plik, aby zobaczyć podgląd."));
    }

    /// <summary>Nowe zaznaczenie w aktywnym panelu (pojedynczy element albo liczba zaznaczonych).</summary>
    public void Show(FileItem? item, int selectedCount)
    {
        // Zaplanowany inny plik jest już nieaktualny, także gdy wróciło się do pokazanego.
        _delay.Stop();
        if (item != null && item.FullPath == _shownPath && selectedCount == 1) return;
        _pending = item;
        _pendingCount = selectedCount;
        _delay.Start();
    }

    /// <summary>Plik mógł się zmienić - przeczytaj go jeszcze raz.</summary>
    public void Reload()
    {
        _shownPath = null;
        Show(_pending, _pendingCount);
    }

    async Task LoadAsync(FileItem? item, int count)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        _info.Children.Clear();
        _shownPath = item?.FullPath;

        if (item == null || item.IsDrive)
        {
            ShowMessage(count > 1 ? L.T($"Zaznaczono {Fmt.Count(count)}.") : L.T("Zaznacz plik, aby zobaczyć podgląd."));
            return;
        }

        var kind = await Task.Run(() => Preview.KindOf(item.FullPath, item.IsDirectory));
        if (ct.IsCancellationRequested) return;
        AddInfo(L.T("Nazwa"), PathUtil.Printable(item.Name));
        AddInfo(L.T("Typ"), item.TypeName);
        if (!item.IsDirectory && item.Size is long size) AddInfo(L.T("Rozmiar"), $"{Fmt.Size(size)} ({size:N0} B)");
        AddInfo(L.T("Zmodyfikowany"), item.ModifiedText);
        if (item.CreatedText.Length > 0) AddInfo(L.T("Utworzony"), item.CreatedText);
        AddInfo("Folder", item.ParentFolder);

        try
        {
            switch (kind)
            {
                case PreviewKind.Image:
                {
                    var img = await Task.Run(() => LoadImage(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    if (img == null) goto default;
                    var dims = await Task.Run(() => Preview.ImageSize(item.FullPath), ct);
                    if (dims is { } d) InsertInfo(2, L.T("Wymiary"), $"{d.Width} × {d.Height} px");
                    ShowImage(img);
                    break;
                }
                case PreviewKind.Text:
                {
                    var (text, truncated) = await Task.Run(() => Preview.ReadText(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    ShowTextFile(item.Name, text, truncated);
                    break;
                }
                case PreviewKind.Folder:
                {
                    ShowImage(await Task.Run(() => ShellThumbnail.Get(item.FullPath, 256), ct), small: true);
                    var (folders, files, more) = await Task.Run(() => Preview.CountFolder(item.FullPath, ct: ct), ct);
                    if (ct.IsCancellationRequested) return;
                    InsertInfo(2, L.T("Zawiera"), more
                        ? L.T($"ponad {Fmt.Count(folders + files)}: folderów {folders}, plików {files}")
                        : L.T($"{Fmt.Count(folders + files)}: folderów {folders}, plików {files}"));
                    break;
                }
                default:
                {
                    var thumb = await Task.Run(() => ShellThumbnail.Get(item.FullPath, 512), ct);
                    if (ct.IsCancellationRequested) return;
                    if (thumb != null) ShowImage(thumb, small: thumb is BitmapSource b && b.PixelWidth <= 256);
                    else ShowMessage(L.T("Brak podglądu dla tego typu pliku."));
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) ShowMessage(L.T("Nie można odczytać pliku:\n") + ex.Message);
        }
    }

    static BitmapSource? LoadImage(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // plik zamknięty od razu - nie blokuje zmiany nazwy ani usuwania
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 1200;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            // Format bez kodeka WPF (np. webp bez rozszerzenia systemu) - miniatura powłoki.
            return ShellThumbnail.Get(path, 1024, iconFallback: false) as BitmapSource;
        }
    }

    void ShowImage(ImageSource? img, bool small = false)
    {
        if (img == null)
        {
            ShowMessage(L.T("Brak podglądu."));
            return;
        }
        var image = new Image
        {
            Source = img,
            Stretch = Stretch.Uniform,
            StretchDirection = small ? StretchDirection.DownOnly : StretchDirection.Both,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = small ? 256 : double.PositiveInfinity,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        _view.Content = image;
    }

    /// <summary>Markdown jako dokument, znane języki z kolorami, reszta jako zwykły tekst.</summary>
    void ShowTextFile(string name, string text, bool truncated)
    {
        if (truncated) text += L.T("\n\n… (podgląd pokazuje początek pliku)");
        var ext = Path.GetExtension(name);
        if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
            ShowMarkdown(text);
        else if (CodeColors.LanguageFor(name) is { } language && text.Length <= MaxColoredChars)
            ShowCode(text, language);
        else
            ShowText(text);
    }

    /// <summary>Powyżej tego kolorowanie (tysiące kawałków tekstu) trwałoby dłużej niż samo przeczytanie.</summary>
    const int MaxColoredChars = 60_000;
    const int MaxBlocks = 600;
    bool _markdownSource;

    void ShowMarkdown(string text)
    {
        var toggle = new Button { Content = _markdownSource ? L.T("Pokaż dokument") : L.T("Pokaż źródło"), FontSize = 11, Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right };
        toggle.Click += (_, _) =>
        {
            _markdownSource = !_markdownSource;
            ShowMarkdown(text);
        };
        var dock = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Top);
        dock.Children.Add(toggle);
        dock.Children.Add(_markdownSource ? PlainBox(text) : DocumentView(MarkdownDocument.Render(text, file: true, narrow: true, maxBlocks: MaxBlocks)));
        _view.Content = dock;
    }

    void ShowCode(string text, string language)
    {
        var code = new System.Windows.Documents.Paragraph { Margin = new Thickness(0) };
        code.Inlines.AddRange(CodeText.Inlines(text, language));
        var doc = new FlowDocument(code) { FontFamily = CodeText.Mono, FontSize = 12, PagePadding = new Thickness(6, 4, 10, 4), TextAlignment = TextAlignment.Left };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "TextFillColorPrimaryBrush");
        // Kod bez zawijania: strona szeroka jak najdłuższy wiersz (znak Consolas 12 to ok. 6,6 punktu), przewijana w bok.
        doc.MinPageWidth = Math.Min(8000, text.Split('\n').Max(line => line.Length) * 6.7 + 24);
        _view.Content = DocumentView(doc);
    }

    static FlowDocumentScrollViewer DocumentView(FlowDocument doc) => new()
    {
        Document = doc,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        IsToolBarVisible = false,
    };

    void ShowText(string text) => _view.Content = PlainBox(text);

    static TextBox PlainBox(string text) => new()
    {
        Text = text,
        IsReadOnly = true,
        FontFamily = CodeText.Mono,
        FontSize = 12,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.NoWrap,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Padding = new Thickness(4),
        AcceptsReturn = true,
    };

    void ShowMessage(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _view.Content = t;
    }

    void AddInfo(string label, string value) => _info.Children.Add(InfoRow(label, value));

    void InsertInfo(int index, string label, string value) => _info.Children.Insert(Math.Min(index, _info.Children.Count), InfoRow(label, value));

    static FrameworkElement InfoRow(string label, string value)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, FontSize = 12 };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        // Zaznaczalne (kopiowanie ścieżki, rozmiaru), wygląda jak zwykły tekst.
        var v = new TextBox { Text = value, FontSize = 12, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), TextWrapping = TextWrapping.Wrap, MinHeight = 0 };
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
        return grid;
    }
}
