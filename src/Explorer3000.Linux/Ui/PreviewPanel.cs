using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Okienko podglądu (menu Widok, Alt+P): zaznaczony plik aktywnego panelu. Obrazy wprost, tekst i kod
/// (początek pliku), reszta przez miniaturę z pamięci podręcznej pulpitu (~/.cache/thumbnails, standard
/// freedesktop - tworzą ją Nautilus, Nemo, Dolphin), foldery z liczbą elementów. Nagłówek, podgląd i opis pliku mają stałe
/// miejsca: wynik wczytywania niczego nie przesuwa.
/// </summary>
public sealed class PreviewPanel : UserControl
{
    public event Action? CloseRequested;

    // Treść podglądu: zawsze jedna z tych, w tym samym miejscu.
    readonly ListMessage _message = new();
    readonly Image _image = new() { Stretch = Stretch.Uniform };
    readonly Control _folder = Look.Icon(Look.FolderGeo, Look.FolderBrush, 72);
    readonly TextBox _plain = new()
    {
        IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.NoWrap,
        BorderThickness = new Thickness(0), Background = Brushes.Transparent,
    };
    readonly SelectableTextBlock _code = new() { FontFamily = CodeText.Mono, FontSize = 12, Margin = new Thickness(6, 4) };
    readonly ScrollViewer _codeScroll, _document = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly Variants _view;
    readonly Button _source;
    readonly Slot _sourceSlot;
    string _markdown = "";

    // Opis pliku: tyle samo wierszy dla każdego, wartość dłuższa niż miejsce jest skrócona, a całość ma w dymku.
    const int InfoRows = 7;
    readonly List<(Slot Slot, TextBlock Label, TextBlock Value)> _rows = new();
    readonly TextBlock _comment = Steady.Lines(new SelectableTextBlock { FontSize = 12 }, 3);
    readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(140) };
    CancellationTokenSource? _cts;
    FileItem? _pending;
    int _pendingCount;
    (string, DateTime, long?, LabelInfo?)? _shown;

    // Etykiety i komentarz nie zmieniają daty pliku, więc są częścią klucza.
    static (string, DateTime, long?, LabelInfo?)? Key(FileItem? item) => item == null ? null : (item.FullPath, item.Modified, item.Size, item.Labels is { IsEmpty: false } labels ? labels : null);

    /// <param name="closable">Z „✕”. W widoku kolumnowym podgląd jest stałą kolumną i nie ma czego zamykać.</param>
    public PreviewPanel(bool closable = true)
    {
        var header = new DockPanel { Height = 26, Margin = new Thickness(12, 5, 6, 3) };
        if (closable)
        {
            var close = new Button { Content = "✕", Padding = new Thickness(7, 1), FontSize = 11, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(close, L.T("Zamknij podgląd"));
            close.Click += (_, _) => CloseRequested?.Invoke();
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
        }
        _source = Steady.Captions(new Button { Content = SourceCaption, FontSize = 11, Padding = new Thickness(8, 2), Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center }, L.T("Pokaż dokument"), L.T("Pokaż źródło"));
        ToolTip.SetTip(_source, L.T("Dokument z formatowaniem albo tekst pliku, tak jak jest zapisany"));
        _source.Click += (_, _) =>
        {
            _markdownSource = !_markdownSource;
            ShowMarkdown(_markdown);
        };
        _sourceSlot = new Slot(_source);
        DockPanel.SetDock(_sourceSlot, Dock.Right);
        header.Children.Add(_sourceSlot);
        var title = Look.Text(L.T("Podgląd"), 13, bold: true, muted: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);

        _folder.HorizontalAlignment = HorizontalAlignment.Center;
        _folder.VerticalAlignment = VerticalAlignment.Center;
        _codeScroll = new ScrollViewer { Content = _code, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        _view = new Variants(_message, _image, _folder, _plain, _codeScroll, _document) { Margin = new Thickness(8, 0) };

        var info = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        for (int i = 0; i < InfoRows; i++)
        {
            var label = Steady.Line(Look.Text("", 12, muted: true));
            var value = Steady.Line(new SelectableTextBlock { FontSize = 12 }); // zaznaczalne: kopiowanie ścieżki, rozmiaru
            var slot = new Slot(InfoRow(label, value));
            _rows.Add((slot, label, value));
            info.Children.Add(slot);
        }
        info.Children.Add(InfoRow(new TextBlock(), _comment));

        // W niskim panelu opis ustępuje podglądowi i przewija się.
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,3*,2*") };
        root.RowDefinitions[2].MaxHeight = 7 * 20 + 3 * 17 + 18;
        var infoScroll = new ScrollViewer { Content = info };
        Grid.SetRow(_view, 1);
        Grid.SetRow(infoScroll, 2);
        root.Children.Add(header);
        root.Children.Add(_view);
        root.Children.Add(infoScroll);

        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Look.Stroke,
            Background = Look.Card,
            Margin = new Thickness(3),
            Child = root,
        };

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

    public void Show(FileItem? item, int selectedCount)
    {
        // Zaplanowany inny plik jest już nieaktualny, także gdy wróciło się do pokazanego.
        _delay.Stop();
        if (item != null && Key(item) == _shown && selectedCount == 1) return;
        _pending = item;
        _pendingCount = selectedCount;
        _delay.Start();
    }

    /// <summary>„Spróbuj ponownie” przy komunikacie.</summary>
    void Reload(FileItem item) => _ = LoadAsync(item, 1);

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
            var labels = onDisk && FileLabels.Supported ? await Task.Run(() => FileLabels.Read(item.FullPath)) : LabelInfo.None;
            if (ct.IsCancellationRequested) return;

            // Wszystkie wiersze naraz, także te, których wartość przyjdzie później: nic się między nimi nie wciska.
            var media = onDisk && kind is not (PreviewKind.Image or PreviewKind.Text or PreviewKind.Folder) ? SandboxPreview.KindOf(item.FullPath) : null;
            bool dimensions = kind == PreviewKind.Image || media == SandboxPreview.Media.Video;
            const string later = "…";
            SetInfo([
                (L.T("Nazwa"), PathUtil.Printable(item.Name)),
                (L.T("Typ"), item.TypeName),
                item.IsDirectory ? (L.T("Zawiera"), onDisk ? later : "-") : (L.T("Rozmiar"), item.Size is long size ? $"{Fmt.Size(size)} ({size:N0} B)" : "-"),
                (L.T("Zmodyfikowany"), item.ModifiedText),
                (L.T("Folder"), item.ParentFolder), // i18n: to samo słowo w obu językach
                (L.T("Wymiary"), dimensions ? later : ""),
                (L.T("Etykiety"), string.Join(", ", labels.Tags)),
            ], labels.Comment);

            if (!onDisk)
            {
                if (item.IsDirectory) ShowView(_folder);
                else if (RemotePath.IsRemote(item.FullPath)) ShowMessage(L.T("Plik jest na serwerze"), L.T("Podgląd działa dla plików na dysku. Skopiuj plik do siebie albo otwórz go dwuklikiem."));
                else ShowMessage(L.T("Plik jest w archiwum"), L.T("Podgląd działa dla plików na dysku. Wypakuj plik albo otwórz go dwuklikiem."));
                return;
            }
            switch (kind)
            {
                case PreviewKind.Image:
                {
                    var bmp = await Task.Run(() => LoadBitmap(item.FullPath, 1200), ct);
                    if (ct.IsCancellationRequested) return;
                    var dims = await Task.Run(() => Preview.ImageSize(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    SetInfo(L.T("Wymiary"), dims is { } d ? $"{d.Width} × {d.Height} px" : "-");
                    if (bmp != null) ShowImage(bmp, fill: false);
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
                    ShowView(_folder);
                    var (folders, files, more) = await Task.Run(() => Preview.CountFolder(item.FullPath, ct: ct), ct);
                    if (ct.IsCancellationRequested) return;
                    SetInfo(L.T("Zawiera"), more
                        ? L.T($"ponad {Fmt.Count(folders + files)}: folderów {folders}, plików {files}")
                        : L.T($"{Fmt.Count(folders + files)}: folderów {folders}, plików {files}"));
                    break;
                }
                default:
                {
                    if (media is { } m)
                    {
                        await ShowMediaAsync(item, m, ct);
                        break;
                    }
                    var thumb = await Task.Run(() => CachedThumbnail(item.FullPath), ct);
                    if (ct.IsCancellationRequested) return;
                    if (thumb != null) ShowImage(thumb, fill: false);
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

        Button Retry() => Look.Button(L.T("Spróbuj ponownie"), () => Reload(item));
    }

    /// <summary>Dłuższe wczytywanie (duży plik, wolny dysk): stary podgląd znika, bo nie pasuje już do opisu.</summary>
    async Task ShowWaitingAsync(CancellationToken done)
    {
        try { await Task.Delay(300, done); }
        catch (OperationCanceledException) { return; }
        if (!done.IsCancellationRequested) ShowMessage(L.T("Przygotowywanie podglądu…"));
    }

    /// <summary>Jeden program na raz: przy szybkim chodzeniu po liście filmów nie startuje ich kilkanaście.</summary>
    static readonly SemaphoreSlim Renderer = new(1);

    /// <summary>Pierwsza strona PDF albo klatka filmu (w piaskownicy, <see cref="SandboxPreview"/>).</summary>
    async Task ShowMediaAsync(FileItem item, SandboxPreview.Media media, CancellationToken ct)
    {
        var path = item.FullPath;
        bool video = media == SandboxPreview.Media.Video;
        // Miniatura z pulpitu od razu, własny obraz chwilę później, gdy się zrobi: w tej samej wielkości.
        var thumb = await Task.Run(() => CachedThumbnail(path), ct);
        if (ct.IsCancellationRequested) return;
        if (thumb != null) ShowImage(thumb, fill: true);
        else ShowMessage(L.T("Przygotowywanie podglądu…"));
        var missing = await Task.Run(() => SandboxPreview.Missing(media), ct);
        var blocked = missing.Count > 0 ? null : await Task.Run(SandboxPreview.Blocked, ct);
        if (ct.IsCancellationRequested) return;
        if (missing.Count > 0 || blocked != null)
        {
            if (video) SetInfo(L.T("Wymiary"), "-");
            if (thumb == null) ShowAdvice(missing, blocked, () => Reload(item));
            return;
        }
        await Renderer.WaitAsync(ct);
        (Bitmap? Image, int Width, int Height, TimeSpan? Duration) made = default;
        try
        {
            made = await Task.Run(() =>
            {
                using var r = SandboxPreview.Render(path, 1200, ct);
                return r == null ? default : (LoadBitmap(r.Image, 1200), r.Width, r.Height, r.Duration);
            }, ct);
        }
        finally { Renderer.Release(); }
        if (ct.IsCancellationRequested) return;
        if (video)
            SetInfo(L.T("Wymiary"), (made.Width > 0 ? $"{made.Width} × {made.Height} px" : "-")
                                    + (made.Duration is { } d ? " · " + L.F("długość {0}", SandboxPreview.DurationText(d)) : ""));
        if (made.Image != null) ShowImage(made.Image, fill: true);
        else if (thumb == null)
            ShowMessage(L.T("Nie udało się przygotować podglądu"), video ? L.T("Plik jest uszkodzony albo ma format, którego ffmpeg nie zna. Dwuklik otwiera go w odtwarzaczu.") : L.T("Plik jest uszkodzony albo zabezpieczony hasłem. Dwuklik otwiera go w przeglądarce PDF."),
                Look.Button(L.T("Spróbuj ponownie"), () => Reload(item)));
    }

    /// <summary>Brak programów albo zablokowana piaskownica: powód i przyciski, które to rozwiązują.</summary>
    internal static (string Title, string Text, Button[] Actions) Advice(IReadOnlyList<string> missing, string? blocked, Action retry, Action<string> failed)
    {
        if (missing.Count > 0)
        {
            var package = SystemPackages.ForPrograms(missing);
            return (L.T("Brakuje programów do podglądu"),
                L.F("Podgląd i tekst plików PDF oraz filmów robią programy: {0}. Nie ma ich w systemie. Polecenie do terminala: {1}", string.Join(", ", missing), package == null ? "-" : SystemPackages.Hint(package)),
                package == null ? [] : ProgramAdvice.Buttons(package, retry, failed));
        }
        var buttons = new List<Button>();
        if (SandboxPreview.UnblockCommand(SystemPackages.Current) is { } command) buttons.Add(ProgramAdvice.Copy(command));
        buttons.Add(HelpButton());
        buttons.Add(Look.Button(L.T("Spróbuj ponownie"), retry));
        return (L.T("System blokuje podgląd"),
            L.F("Plik PDF i film program otwiera tylko w piaskownicy (bwrap): bez internetu i bez dostępu do Twoich plików. Ten system nie pozwala jej uruchomić. Co zrobić, opisuje Pomoc.\nOdpowiedź systemu: {0}", blocked ?? "-"),
            buttons.ToArray());
    }

    /// <summary>„Otwórz Pomoc” od razu na temacie o podglądzie.</summary>
    static Button HelpButton()
    {
        Button button = null!;
        return button = Look.Button(L.T("Otwórz Pomoc"), () =>
        {
            if (TopLevel.GetTopLevel(button) is Window owner) new HelpWindow(L.T("Paleta poleceń, skróty i zaznaczanie")).Show(owner);
        });
    }

    void ShowAdvice(IReadOnlyList<string> missing, string? blocked, Action retry)
    {
        var (title, text, actions) = Advice(missing, blocked, retry, why => ShowMessage(L.T("Nie udało się zainstalować programu"), why, Look.Button(L.T("Spróbuj ponownie"), retry)));
        ShowMessage(title, text, actions);
    }

    static Bitmap? LoadBitmap(string path, int width)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Bitmap.DecodeToWidth(fs, width, BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Miniatura z pamięci podręcznej pulpitu: nazwa to MD5 adresu file:// pliku, w podfolderach
    /// x-large / large / normal. Tworzy ją systemowy menedżer plików - jeśli jej nie ma, nie ma podglądu.
    /// </summary>
    static Bitmap? CachedThumbnail(string path)
    {
        try
        {
            var uri = new Uri(path).AbsoluteUri;
            var md5 = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant();
            var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x
                ? x
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
            foreach (var size in new[] { "xx-large", "x-large", "large", "normal" })
            {
                var file = Path.Combine(cache, "thumbnails", size, md5 + ".png");
                if (File.Exists(file) && File.GetLastWriteTimeUtc(file) >= File.GetLastWriteTimeUtc(path).AddSeconds(-2))
                    return LoadBitmap(file, 512);
            }
        }
        catch { }
        return null;
    }

    void ShowView(Control view)
    {
        // Schowane nie trzyma starej treści w pamięci.
        if (view != _image) _image.Source = null;
        if (view != _plain) _plain.Text = "";
        if (view != _codeScroll) _code.Inlines = [];
        if (view != _document) _document.Content = null; // układ: przewijany dokument ma stałe miejsce, zmienia się tylko jego wnętrze
        _view.Show(view);
        if (view != _document && !(view == _plain && _markdown.Length > 0))
        {
            _markdown = "";
            _sourceSlot.Shown = false;
        }
    }

    /// <param name="fill">Obraz na całe miejsce, także mniejszy: miniatura i gotowy podgląd mają wtedy tę samą wielkość.</param>
    void ShowImage(Bitmap bmp, bool fill)
    {
        _image.StretchDirection = fill ? StretchDirection.Both : StretchDirection.DownOnly;
        _image.Source = bmp;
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
            ShowText(text);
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
        var body = new StackPanel { Margin = new Thickness(6, 4, 10, 4) };
        foreach (var block in MarkdownLite.Parse(text, document: true).Take(MaxBlocks)) body.Children.Add(MarkdownView.Render(block, narrow: true));
        ShowView(_document);
        _document.Content = body; // układ: przewijany dokument ma stałe miejsce, zmienia się tylko jego wnętrze
        _document.Offset = default;
    }

    void ShowCode(string text, string language)
    {
        ShowView(_codeScroll);
        _code.Inlines = CodeText.Inlines(text, language);
        _codeScroll.Offset = default;
    }

    void ShowText(string text)
    {
        _markdown = "";
        _plain.Text = text;
        ShowView(_plain);
    }

    void ShowMessage(string title, string text = "", params Button[] actions)
    {
        _message.Show(title, text, actions);
        ShowView(_message);
    }

    void SetInfo(IReadOnlyList<(string Label, string Value)> rows, string comment = "")
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            var (slot, label, value) = _rows[i];
            bool shown = i < rows.Count && rows[i].Value.Length > 0;
            label.Text = shown ? rows[i].Label : "";
            value.Text = shown ? rows[i].Value : "";
            slot.Shown = shown;
        }
        _comment.Text = comment;
    }

    void SetInfo(string label, string value)
    {
        if (_rows.FirstOrDefault(r => r.Label.Text == label) is { Value: { } text }) text.Text = value;
    }

    static Control InfoRow(TextBlock label, TextBlock value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("96,*"), Margin = new Thickness(0, 0, 0, 3) };
        Grid.SetColumn(value, 1);
        grid.Children.Add(label);
        grid.Children.Add(value);
        return grid;
    }
}

/// <summary>Czego brakuje do czytania PDF i co z tym zrobić (z wyników szukania w treści).</summary>
sealed class PreviewHelpWindow : DialogWindow
{
    readonly ListMessage _message = new() { Height = 260 };

    public PreviewHelpWindow(string title) : base(title, 560)
    {
        Body.Children.Add(_message);
        AddButton(L.T("Zamknij"), () => Close(true), primary: true);
        Opened += async (_, _) => await CheckAsync();
    }

    async Task CheckAsync()
    {
        _message.Show(L.T("Sprawdzam…"));
        var missing = await Task.Run(() => SandboxPreview.MissingForText());
        var blocked = missing.Count > 0 ? null : await Task.Run(SandboxPreview.Blocked);
        Show(missing, blocked);
    }

    void Show(IReadOnlyList<string> missing, string? blocked)
    {
        if (missing.Count == 0 && blocked == null)
        {
            _message.Show(L.T("Wszystko jest gotowe"), L.T("Zamknij to okno: szukanie zacznie się od nowa, razem z plikami PDF."));
            return;
        }
        void Retry() => _ = CheckAsync();
        var (title, text, actions) = PreviewPanel.Advice(missing, blocked, Retry, why => _message.Show(L.T("Nie udało się zainstalować programu"), why, Look.Button(L.T("Spróbuj ponownie"), Retry)));
        _message.Show(title, text, actions);
    }
}
