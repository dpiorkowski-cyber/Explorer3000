using System.IO;
using System.Windows;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;

namespace Explorer3000.Controls;

/// <summary>
/// Komunikat w miejscu listy: pusty folder, brak wyników, wczytywanie, błąd (<see cref="ListMessage"/>). Leży na liście, więc
/// niczego nie przesuwa, a lista zachowuje klawiaturę. Linux: <c>FilePane.Message.cs</c>.
/// </summary>
public partial class FilePane
{
    /// <summary>Zamiast listy widać błąd (nie „pusty folder” ani „brak wyników”): nie ma na czym działać.</summary>
    bool _failed;

    /// <summary>Folder jeszcze się wczytuje, a stara lista jest już schowana.</summary>
    bool _loadingShown;

    /// <summary>Pliki i foldery pominięte, bo są ukryte: pusta lista ma o nich powiedzieć.</summary>
    int _hidden;

    void HideList(bool hide)
    {
        // Lista zostaje na miejscu i zachowuje klawiaturę: F5, Backspace i Alt+strzałki działają także przy komunikacie.
        FilesHost.Opacity = Thumbs.Opacity = hide ? 0 : 1;
        FilesHost.IsHitTestVisible = Thumbs.IsHitTestVisible = !hide;
    }

    static Button MessageButton(string label, Action run, bool primary = false)
    {
        var button = new Wpf.Ui.Controls.Button { Content = label };
        if (primary) button.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
        button.Click += (_, _) => run();
        return button;
    }

    /// <summary>Błąd w miejscu listy. Zawsze z „Spróbuj ponownie” i, gdy jest dokąd, „Przejdź wyżej”.</summary>
    void ShowError(string title, string text, params (string Label, Action Run)[] actions)
    {
        _items = new List<FileItem>();
        _folderItems = _items;
        _shown = _items;
        _shownSet = new HashSet<FileItem>();
        Files.ItemsSource = null;
        SetThumbsSource(null);
        _failed = true;
        _loadingShown = false;
        HideList(true);
        UpdateViewHosts();
        _offer = null;
        _hidden = 0;
        UpdateStrip();
        var buttons = actions.Select((a, i) => MessageButton(a.Label, a.Run, primary: i == 0))
            .Append(MessageButton(L.T("Spróbuj ponownie"), () =>
            {
                _awaitingConnect = false;
                _ = LoadAsync(navigation: true);
            }));
        if (!IsThisPc && !Network.IsServerRoot(State.CurrentPath)) buttons = buttons.Append(MessageButton(L.T("Przejdź wyżej"), GoUp));
        Message.Show(title, text, buttons.ToArray());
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
        Message.Show(L.T("Wczytuję folder…"), DisplayPath, MessageButton(L.T("Przerwij"), () =>
        {
            _loadCts?.Cancel();
            _reloading = false;
            ShowError(L.T("Przerwano wczytywanie folderu"), path);
        }));
    }

    /// <summary>Lista znów widoczna po wczytaniu.</summary>
    void ShowList()
    {
        _failed = _loadingShown = false;
        HideList(false);
        Message.Hide();
    }

    /// <summary>Pusta lista mówi dlaczego. Wyniki wyszukiwania mają własne komunikaty (<see cref="RunSearch"/>).</summary>
    void UpdateEmptyMessage()
    {
        if (_failed || _loadingShown || _filter.Length > 0 || _resultsMode) return;
        if (_shown.Count > 0 || IsThisPc)
        {
            Message.Hide();
            return;
        }
        if (_hidden > 0)
            Message.Show(L.T("Są tu tylko ukryte pliki"), L.F("Ukryte pliki i foldery w tym miejscu: {0}.", _hidden),
                MessageButton(L.T("Pokaż ukryte"), () => (Window.GetWindow(this) as MainWindow)?.RunCommand(Cmd.Hidden)));
        else if (IsArchive) Message.Show(L.T("Pusto w archiwum"));
        else Message.Show(L.T("Folder jest pusty"), L.T("Przeciągnij tu pliki albo kliknij prawym przyciskiem myszy, żeby coś utworzyć lub wkleić."));
    }
}
