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

    // Treść podglądu: zawsze jedna z tych, w tym samym miejscu.
    readonly ListMessage _message = new();
    readonly Image _image = new() { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBox _plain = new()
    {
        IsReadOnly = true, AcceptsReturn = true, FontFamily = CodeText.Mono, FontSize = 12, TextWrapping = TextWrapping.NoWrap,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(4),
    };
    readonly FlowDocumentScrollViewer _document = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, IsToolBarVisible = false,
    };
    readonly Variants _view;
    readonly Button _source;
    readonly Slot _sourceSlot;
    string _markdown = "";

    // Opis pliku: tyle samo wierszy dla każdego, wartość dłuższa niż miejsce jest skrócona, a całość ma w dymku.
    const int InfoRows = 7;
    readonly List<(Slot Slot, TextBlock Label, TextBox Value)> _rows = new();
    readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    CancellationTokenSource? _cts;
    FileItem? _pending;
    int _pendingCount;
    (string, DateTime, long?)? _shown;

    static (string, DateTime, long?)? Key(FileItem? item) => item == null ? null : (item.FullPath, item.Modified, item.Size);

    public PreviewPanel()
    {
        var title = new TextBlock { Text = L.T("Podgląd"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var close = new Button { Content = "✕", Padding = new Thickness(7, 1, 7, 2), FontSize = 11, ToolTip = L.T("Zamknij podgląd (Alt+P)"), Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        close.Click += (_, _) => CloseRequested?.Invoke();
        var header = new DockPanel { Height = 26, Margin = new Thickness(12, 5, 6, 3) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        _source = Steady.Captions(new Button { Content = SourceCaption, FontSize = 11, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 6, 0), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center },
            L.T("Pokaż dokument"), L.T("Pokaż źródło"));
        _source.ToolTip = L.T("Dokument z formatowaniem albo tekst pliku, tak jak jest zapisany");
        _source.Click += (_, _) =>
        {
            _markdownSource = !_markdownSource;
            ShowMarkdown(_markdown);
        };
        _sourceSlot = new Slot(_source);
        DockPanel.SetDock(_sourceSlot, Dock.Right);
        header.Children.Add(_sourceSlot);
        header.Children.Add(title);

        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _view = new Variants(_message, _image, _plain, _document) { Margin = new Thickness(8, 0, 8, 0) };

        var info = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        for (int i = 0; i < InfoRows; i++)
        {
            var label = Steady.Line(new TextBlock { FontSize = 12 });
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            // Zaznaczalne (kopiowanie ścieżki, rozmiaru), wygląda jak zwykły tekst.
            var value = new TextBox { FontSize = 12, Height = 17, MinHeight = 0, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), TextWrapping = TextWrapping.NoWrap };
            value.SetValue(Steady.LiveProperty, true);
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
            var slot = new Slot(grid);
            _rows.Add((slot, label, value));
            info.Children.Add(slot);
        }

        // W niskim panelu opis ustępuje podglądowi i przewija się.
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MaxHeight = InfoRows * 20 + 18 });
        var infoScroll = new ScrollViewer { Content = info, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(_view, 1);
        Grid.SetRow(infoScroll, 2);
        root.Children.Add(header);
        root.Children.Add(_view);
        root.Children.Add(infoScroll);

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
        ShowNothing(0);
    }

    void ShowNothing(int count)
    {
        SetInfo([]);
        if (count > 1) ShowMessage(L.T($"Zaznaczono {Fmt.Count(count)}"), L.T("Podgląd pokazuje jeden plik naraz."));
        else ShowMessage(L.T("Nic nie jest zaznaczone"), L.T("Zaznacz plik, aby zobaczyć podgląd."));
    }

    /// <summary>Nowe zaznaczenie w aktywnym panelu (pojedynczy element albo liczba zaznaczonych).</summary>
    public void Show(FileItem? item, int selectedCount)
    {
        // Zaplanowany inny plik jest już nieaktualny, także gdy wróciło się do pokazanego.
        _delay.Stop();
        if (item != null && Key(item) == _shown && selectedCount == 1) return;
        _pending = item;
        _pendingCount = selectedCount;
        _delay.Start();
    }

    /// <summary>Plik mógł się zmienić - przeczytaj go jeszcze raz.</summary>
    public void Reload()
    {
        _shown = null;
        Show(_pending, _pendingCount);
    }

    async Task LoadAsync(FileItem? item, int count)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        _shown = Key(item);

        if (item == null || item.IsDrive)
        {
            ShowNothing(item == null ? count : 0);
            return;
        }

        bool onDisk = !RemotePath.IsRemote(item.FullPath) && !Archives.IsEntry(item.FullPath);
        using var done = new CancellationTokenSource();
        _ = ShowWaitingAsync(done.Token);
        try
        {
            var kind = !onDisk ? item.IsDirectory ? PreviewKind.Folder : PreviewKind.None : await Task.Run(() => Preview.KindOf(item.FullPath, item.IsDirectory));
            if (ct.IsCancellationRequested) return;

            // Wszystkie wiersze naraz, także te, których wartość przyjdzie później: nic się między nimi nie wciska.
            const string later = "…";
            SetInfo([
                (L.T("Nazwa"), PathUtil.Printable(item.Name)),
                (L.T("Typ"), item.TypeName),
                item.IsDirectory ? (L.T("Zawiera"), onDisk ? later : "-") : (L.T("Rozmiar"), item.Size is long size ? $"{Fmt.Size(size)} ({size:N0} B)" : "-"),
                (L.T("Zmodyfikowany"), item.ModifiedText),
                (L.T("Utworzony"), item.CreatedText),
                (L.T("Folder"), item.ParentFolder), // i18n: to samo słowo w obu językach
                (L.T("Wymiary"), kind == PreviewKind.Image ? later : ""),
            ]);

            if (!onDisk)
            {
                if (item.IsDirectory) ShowMessage(L.T("Folder"));
                else if (RemotePath.IsRemote(item.FullPath)) ShowMessage(L.T("Plik jest na serwerze"), L.T("Podgląd działa dla plików na dysku. Skopiuj plik do siebie albo otwórz go dwuklikiem."));
                else ShowMessage(L.T("Plik jest w archiwum"), L.T("Podgląd działa dla plików na dysku. Wypakuj plik albo otwórz go dwuklikiem."));
                return;
            }
            switch (kind)
            {
                case PreviewKind.Image:
                {
                    var img = await Task.Run(() => LoadImage(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    var dims = await Task.Run(() => Preview.ImageSize(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    SetInfo(L.T("Wymiary"), dims is { } d ? $"{d.Width} × {d.Height} px" : "-");
                    if (img != null) ShowImage(img);
                    else ShowMessage(L.T("Nie można pokazać obrazu"), L.T("Plik jest uszkodzony albo to odmiana formatu, której program nie zna. Dwuklik otwiera go w innym programie."), Retry());
                    break;
                }
                case PreviewKind.Text:
                {
                    var (text, truncated) = await Task.Run(() => Preview.ReadText(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    if (text.Length == 0) ShowMessage(L.T("Plik jest pusty"));
                    else ShowTextFile(item.Name, text, truncated);
                    break;
                }
                case PreviewKind.Folder:
                {
                    var icon = await Task.Run(() => ShellThumbnail.Get(item.FullPath, 256), ct);
                    if (ct.IsCancellationRequested) return;
                    if (icon != null) ShowImage(icon, small: true);
                    else ShowMessage(L.T("Folder"));
                    var (folders, files, more) = await Task.Run(() => Preview.CountFolder(item.FullPath, ct: ct), ct);
                    if (ct.IsCancellationRequested) return;
                    SetInfo(L.T("Zawiera"), more
                        ? L.T($"ponad {Fmt.Count(folders + files)}: folderów {folders}, plików {files}")
                        : L.T($"{Fmt.Count(folders + files)}: folderów {folders}, plików {files}"));
                    break;
                }
                default:
                {
                    var thumb = await Task.Run(() => ShellThumbnail.Get(item.FullPath, 512), ct);
                    if (ct.IsCancellationRequested) return;
                    if (thumb != null) ShowImage(thumb, small: thumb is BitmapSource b && b.PixelWidth <= 256);
                    else ShowMessage(L.T("Brak podglądu"), L.T("Takich plików program nie umie pokazać. Dwuklik otwiera plik w odpowiednim programie."));
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            ShowMessage(L.T("Nie można odczytać pliku"), ex switch
            {
                UnauthorizedAccessException => L.T("Nie masz uprawnień do tego pliku. Zmienisz je w menu prawego przycisku: Właściwości."),
                FileNotFoundException or DirectoryNotFoundException => L.T("Tego pliku już nie ma albo dysk jest odłączony."),
                _ => L.F("Odpowiedź systemu: {0}", SystemMessages.Explain(ex.Message)),
            }, Retry());
        }
        finally { done.Cancel(); }

        Button Retry()
        {
            var again = new Button { Content = L.T("Spróbuj ponownie") };
            again.Click += (_, _) => _ = LoadAsync(item, 1);
            return again;
        }
    }

    /// <summary>Dłuższe wczytywanie (duży plik, wolny dysk): stary podgląd znika, bo nie pasuje już do opisu.</summary>
    async Task ShowWaitingAsync(CancellationToken done)
    {
        try { await Task.Delay(300, done); }
        catch (OperationCanceledException) { return; }
        if (!done.IsCancellationRequested) ShowMessage(L.T("Przygotowywanie podglądu…"));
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

    void ShowView(FrameworkElement view)
    {
        // Schowane nie trzyma starej treści w pamięci.
        if (view != _image) _image.Source = null;
        if (view != _plain) _plain.Text = "";
        if (view != _document) _document.Document = null;
        _view.Show(view);
        if (view != _document && !(view == _plain && _markdown.Length > 0))
        {
            _markdown = "";
            _sourceSlot.Shown = false;
        }
    }

    void ShowImage(ImageSource img, bool small = false)
    {
        _image.StretchDirection = small ? StretchDirection.DownOnly : StretchDirection.Both;
        _image.MaxWidth = small ? 256 : double.PositiveInfinity; // układ: obraz leży w stałym miejscu podglądu
        _image.Source = img;
        ShowView(_image);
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
        {
            _markdown = "";
            _plain.Text = text;
            ShowView(_plain);
        }
    }

    /// <summary>Powyżej tego kolorowanie (tysiące kawałków tekstu) trwałoby dłużej niż samo przeczytanie.</summary>
    const int MaxColoredChars = 60_000;
    const int MaxBlocks = 600;
    bool _markdownSource;

    string SourceCaption => _markdownSource ? L.T("Pokaż dokument") : L.T("Pokaż źródło");

    void ShowMarkdown(string text)
    {
        _markdown = text;
        _source.Content = SourceCaption;
        _sourceSlot.Shown = true;
        if (_markdownSource)
        {
            _plain.Text = text;
            ShowView(_plain);
            return;
        }
        ShowView(_document);
        _document.Document = MarkdownDocument.Render(text, file: true, narrow: true, maxBlocks: MaxBlocks);
    }

    void ShowCode(string text, string language)
    {
        var code = new System.Windows.Documents.Paragraph { Margin = new Thickness(0) };
        code.Inlines.AddRange(CodeText.Inlines(text, language));
        var doc = new FlowDocument(code) { FontFamily = CodeText.Mono, FontSize = 12, PagePadding = new Thickness(6, 4, 10, 4), TextAlignment = TextAlignment.Left };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "TextFillColorPrimaryBrush");
        // Kod bez zawijania: strona szeroka jak najdłuższy wiersz (znak Consolas 12 to ok. 6,6 punktu), przewijana w bok.
        doc.MinPageWidth = Math.Min(8000, text.Split('\n').Max(line => line.Length) * 6.7 + 24);
        ShowView(_document);
        _document.Document = doc;
    }

    void ShowMessage(string title, string text = "", params Button[] actions)
    {
        _message.Show(title, text, actions);
        ShowView(_message);
    }

    void SetInfo(IReadOnlyList<(string Label, string Value)> rows)
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            var (slot, label, value) = _rows[i];
            bool shown = i < rows.Count && rows[i].Value.Length > 0;
            label.Text = shown ? rows[i].Label : "";
            value.Text = shown ? rows[i].Value : "";
            value.ToolTip = shown ? rows[i].Value : null;
            slot.Shown = shown;
        }
    }

    void SetInfo(string label, string value)
    {
        if (_rows.FirstOrDefault(r => r.Label.Text == label) is { Value: { } box })
        {
            box.Text = value;
            box.ToolTip = value;
        }
    }
}
