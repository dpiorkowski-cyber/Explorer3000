using Avalonia.Controls;
using Avalonia.Threading;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Okno główne a operacje na plikach: niedokończone po starcie i zaznaczenie tego, co właśnie przybyło.</summary>
public sealed partial class MainWindow
{
    bool _askedAboutUnfinished;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_askedAboutUnfinished) return; // okno schowane w tle otwiera się wiele razy
        _askedAboutUnfinished = true;
        // Po pokazaniu zawartości: pytanie nie może opóźniać startu.
        Dispatcher.UIThread.Post(App.Ops.OfferUnfinished, DispatcherPriority.Background);
    }

    /// <summary>Folder w aktywnym panelu, z oknem na wierzchu (np. folder z migawki).</summary>
    public static void ShowFolder(string folder)
    {
        if ((Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow mw) return;
        mw.BringToFront();
        if ((mw.CurrentView?.Active ?? mw.CurrentView?.Panes.FirstOrDefault()) is not { } pane) return;
        pane.NavigateTo(folder);
        pane.FocusList();
    }

    /// <summary>Widoczne panele z tym folderem i ich zaznaczenie, zanim coś w nim przybędzie.</summary>
    public IReadOnlyList<(FilePane Pane, HashSet<string> Selected)> SelectionIn(string folder) =>
        (CurrentView?.Panes ?? []).Where(p => p.Shows(folder)).Select(p => (p, p.SelectedPaths.ToHashSet(PathUtil.Comparer))).ToList();

    /// <summary>
    /// Zaznacza nowe elementy tam, gdzie od początku operacji nikt nie zmienił folderu ani zaznaczenia: inaczej Delete
    /// wciśnięte chwilę później trafiłoby w coś innego, niż użytkownik zaznaczył.
    /// </summary>
    public void SelectArrivals(string folder, IReadOnlyList<(FilePane Pane, HashSet<string> Selected)> before, IReadOnlyCollection<string> arrived)
    {
        foreach (var (pane, selected) in before)
            if (pane.IsEffectivelyVisible && pane.Shows(folder) && selected.SetEquals(pane.SelectedPaths)) pane.RefreshAndSelect(arrived);
    }
}
