using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Komunikat w miejscu listy albo podglądu: pusty folder, brak wyników, wczytywanie, błąd. Stoi nad treścią, a nie obok niej,
/// więc niczego nie przesuwa. Tekst kończy się zawsze w tym samym miejscu i rośnie w górę, pod nim są przyciski.
/// </summary>
public sealed class ListMessage : Panel
{
    readonly SelectableTextBlock _text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 4) };
    readonly ScrollViewer _scroll;
    readonly WrapPanel _actions = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 0) };
    readonly Slot _slot;

    public ListMessage()
    {
        _scroll = new ScrollViewer { Content = _text, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var rows = new Grid { RowDefinitions = new RowDefinitions("3*,2*"), MaxWidth = 560 };
        Grid.SetRow(_actions, 1);
        rows.Children.Add(_scroll);
        rows.Children.Add(_actions);
        _slot = new Slot(rows);
        Children.Add(_slot);
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public bool Shown => _slot.Shown;
    public string Title { get; private set; } = "";
    public string Text { get; private set; } = "";

    /// <summary>Bez przycisków komunikat przepuszcza klik do listy: menu folderu i przeciąganie działają jak na pustym miejscu.</summary>
    public void Show(string title, string text = "", params Button[] actions)
    {
        (Title, Text) = (title, text);
        _text.Inlines = [new Run(title) { FontSize = 15, FontWeight = FontWeight.SemiBold }];
        if (text.Length > 0) _text.Inlines.AddRange([new LineBreak(), new Run(text) { Foreground = Look.Muted }]);
        _scroll.Offset = default;
        // układ: przyciski należą do komunikatu, mają pod nim własne stałe miejsce i zmieniają się tylko razem z nim
        _actions.Children.Clear();
        foreach (var button in actions)
        {
            button.Margin = new Thickness(4);
            _actions.Children.Add(button);
        }
        IsHitTestVisible = actions.Length > 0;
        _slot.Shown = true;
    }

    public void Hide()
    {
        IsHitTestVisible = false;
        _slot.Shown = false;
    }
}

/// <summary>Brakujący program: przycisk instalacji (systemowe okno hasła) i gotowe polecenie do terminala.</summary>
public static class ProgramAdvice
{
    /// <summary>„Kopiuj polecenie”; skutek widać na samym przycisku.</summary>
    public static Button Copy(string command)
    {
        var button = Pieces.CopyButton(() => command, L.T("Kopiuj polecenie"));
        ToolTip.SetTip(button, L.F("Polecenie do wklejenia w terminalu: {0}", command));
        return button;
    }

    /// <summary>
    /// Przyciski do pakietów z repozytorium systemu: „Zainstaluj”, gdy program umie to zrobić, i „Kopiuj polecenie”.
    /// </summary>
    /// <param name="done">Po udanej instalacji.</param>
    /// <param name="failed">Powód niepowodzenia (także anulowane hasło).</param>
    public static Button[] Buttons(SystemPackage packages, Action done, Action<string> failed)
    {
        var copy = Copy(SystemPackages.Hint(packages));
        if (SystemPackages.Current == PackageFamily.Unknown) return []; // nie ma polecenia, komunikat nazywa pakiet
        if (!LinuxUpdates.CanInstallPackages) return [copy];
        string label = L.T("Zainstaluj"), busy = L.T("Instaluję…");
        var install = Steady.Captions(new Button { Content = label }, label, busy);
        install.Classes.Add("accent");
        ToolTip.SetTip(install, L.T("System zapyta o hasło administratora"));
        install.Click += async (_, _) =>
        {
            install.IsEnabled = false;
            install.Content = busy;
            string? error;
            try { error = await LinuxUpdates.InstallPackagesAsync(packages.Name(SystemPackages.Current).Split(' ')); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { error = SystemMessages.Explain(ex.Message); }
            install.Content = label;
            install.IsEnabled = true;
            if (error == null) done();
            else failed(error);
        };
        return [install, copy];
    }
}

public sealed partial class FilePane
{
    readonly ListMessage _message = new();

    /// <summary>Zamiast listy widać błąd (nie „pusty folder” ani „brak wyników”): nie ma na czym działać.</summary>
    bool _failed;

    /// <summary>Folder jeszcze się wczytuje, a stara lista jest już schowana.</summary>
    bool _loadingShown;

    /// <summary>Pliki i foldery pominięte, bo są ukryte: pusta lista ma o nich powiedzieć.</summary>
    int _hidden;

    void HideList(bool hide)
    {
        // Lista zostaje na miejscu i zachowuje klawiaturę: F5, Backspace i Alt+strzałki działają także przy komunikacie.
        _gridHost.Opacity = _thumbs.Opacity = hide ? 0 : 1;
        _gridHost.IsHitTestVisible = _thumbs.IsHitTestVisible = !hide;
    }

    Button RetryButton() => Look.Button(L.T("Spróbuj ponownie"), () =>
    {
        _awaitingConnect = false;
        _ = LoadAsync(navigation: true);
    });

    /// <summary>Błąd w miejscu listy. Zawsze z „Spróbuj ponownie” i, gdy jest dokąd, „Przejdź wyżej”.</summary>
    void ShowError(string title, string text, params (string Label, Action Run)[] actions)
    {
        _items = new List<FileItem>();
        _folderItems = _items;
        _shown = _items;
        _shownSet = new HashSet<FileItem>();
        _grid.ItemsSource = null;
        SetThumbsSource(null);
        _failed = true;
        _loadingShown = false;
        HideList(true);
        UpdateColumnView();
        _offer = null;
        _unreadable = _hidden = 0;
        UpdateStrip();
        var buttons = actions.Select((a, i) =>
        {
            var button = Look.Button(a.Label, a.Run);
            if (i == 0) button.Classes.Add("accent");
            return button;
        }).Append(RetryButton()).ToList();
        if (UpFolder() != null) buttons.Add(Look.Button(L.T("Przejdź wyżej"), GoUp));
        _message.Show(title, text, buttons.ToArray());
        InfoChanged?.Invoke(this);
    }

    /// <summary>Po ludzku, dlaczego folderu nie da się otworzyć; tekst systemu tylko jako dodatek.</summary>
    static string WhyNotOpened(Exception ex, string path) => ex switch
    {
        DirectoryNotFoundException => L.F("Tego folderu już nie ma albo dysk jest odłączony.\n{0}", path),
        _ => L.F("{0}\nOdpowiedź systemu: {1}", path, SystemMessages.Explain(ex.Message)),
    };

    /// <summary>
    /// Folder wczytuje się dłużej niż chwilę: przy przejściu do niego znika stara lista (i tak nie można na niej działać),
    /// przy odświeżaniu wystarczy napis na dole.
    /// </summary>
    async Task ShowLoadingAsync(bool navigation, CancellationToken done)
    {
        try { await Task.Delay(400, done); }
        catch (OperationCanceledException) { return; }
        if (done.IsCancellationRequested) return;
        _reloading = true;
        UpdateStrip();
        if (!navigation && !ListIsStale && !_failed) return;
        _loadingShown = true;
        HideList(true);
        var path = State.CurrentPath;
        _message.Show(L.T("Wczytuję folder…"), DisplayPath, Look.Button(L.T("Przerwij"), () =>
        {
            _loadCts?.Cancel();
            ShowError(L.T("Przerwano wczytywanie folderu"), path);
        }));
    }

    /// <summary>Lista znów widoczna po wczytaniu.</summary>
    void ShowList()
    {
        _failed = _loadingShown = false;
        HideList(false);
        _message.Hide();
    }

    /// <summary>Pusta lista mówi dlaczego. Wyniki wyszukiwania mają własne komunikaty (<see cref="RunSearch"/>).</summary>
    void UpdateEmptyMessage()
    {
        if (_failed || _loadingShown || Searching && (_filter.Length > 0 || _resultsMode)) return;
        if (_shown.Count > 0 || IsThisPc)
        {
            _message.Hide();
            return;
        }
        if (IsTrash) _message.Show(L.T("Kosz jest pusty"));
        else if (_hidden > 0)
            _message.Show(L.T("Są tu tylko ukryte pliki"), L.F("Ukryte pliki i foldery w tym miejscu: {0}. Ich nazwy zaczynają się od kropki.", _hidden),
                Look.Button(L.T("Pokaż ukryte"), () => (TopLevel.GetTopLevel(this) as MainWindow)?.RunCommand(Cmd.Hidden)));
        else if (_unreadable > 0) _message.Show(L.T("Nie ma tu nic, co da się pokazać"), UnreadableNames.Explanation);
        else if (IsArchive) _message.Show(L.T("Pusto w archiwum"));
        else _message.Show(L.T("Folder jest pusty"), L.T("Przeciągnij tu pliki albo kliknij prawym przyciskiem myszy, żeby coś utworzyć lub wkleić."));
    }

    void InitMessage() => _message.PointerPressed += (_, e) =>
    {
        // Klik obok przycisków komunikatu znaczy to samo, co klik w puste miejsce listy.
        if (_failed || _loadingShown || e.Handled) return;
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) ShowContextMenu();
        else FocusList();
    };
}
