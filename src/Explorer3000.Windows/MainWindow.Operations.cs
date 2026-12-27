using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Okno główne a operacje na plikach: niedokończone po starcie i zaznaczenie tego, co właśnie przybyło.</summary>
public partial class MainWindow
{
    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        // Po pokazaniu zawartości: pytanie nie może opóźniać startu.
        Dispatcher.BeginInvoke(App.Ops.OfferUnfinished, DispatcherPriority.Background);
    }

    /// <summary>Otwiera folder w aktywnym panelu, np. ten z dnia wybranego w oknie wcześniejszych wersji.</summary>
    public static void ShowFolder(string folder)
    {
        if (System.Windows.Application.Current?.MainWindow is not MainWindow mw) return;
        mw.BringToFront();
        if (mw.ActivePane is not { } pane) return;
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
            if (pane.IsVisible && pane.Shows(folder) && selected.SetEquals(pane.SelectedPaths)) pane.RefreshAndSelect(arrived);
    }
}
