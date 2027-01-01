using System.Windows;
using System.Windows.Input;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>Polecenia panelu ze spisu <see cref="AppCommands"/>: klawisze na liście i w miniaturach oraz paleta wołają to samo.</summary>
public partial class FilePane
{
    public CommandPlaces Place =>
        IsThisPc ? CommandPlaces.ThisPc : IsRemote ? CommandPlaces.Remote : IsArchive ? CommandPlaces.Archive : CommandPlaces.Folder;

    /// <summary>Stan panelu dla palety: czego dotyczą polecenia i co ma sens.</summary>
    public CommandContext CommandState()
    {
        var selected = SelectedFileItems;
        return new CommandContext(Place, selected.Count, selected.Count(i => !i.IsDirectory))
        {
            OtherPane = MainWindow.OtherPaneFolder(this) != null,
            Thumbnails = _thumbMode,
            CanPaste = App.Ops.CanPaste,
            CanPasteShortcut = App.Ops.CanPasteShortcut,
            CanBack = _back.Count > 0,
            CanForward = _forward.Count > 0,
        };
    }

    /// <summary>To, na czym działają akcje menu: zaznaczenie albo bieżący folder.</summary>
    MenuTarget CommandTarget() => new()
    {
        Pane = this,
        Items = SelectedFileItems,
        Folder = State.CurrentPath,
        IsThisPc = IsThisPc,
    };

    /// <summary>Akcja z menu kontekstowego (ta sama, z tym samym „kiedy działa”). Bez okna nadrzędnego nic nie robi.</summary>
    void RunExtra(string id, string? nothing = null)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        if (MenuActions.Extra(id, CommandTarget(), owner) is { } action) action.Run();
        else if (nothing != null) App.Ops.Status(nothing);
    }

    /// <summary>Własne akcje, które menu prawego przycisku pokazałoby dla zaznaczenia (albo dla tego folderu).</summary>
    public List<CustomAction> CustomActionsNow()
    {
        if (IsThisPc || IsRemote || IsArchive) return new();
        var target = CommandTarget();
        return App.Config.Menu.CustomActions.Where(a => MenuActions.CustomApplies(a, target)).ToList();
    }

    public void RunCustomAction(string id)
    {
        if (CustomActionsNow().FirstOrDefault(a => a.Id == id) is { } action && Window.GetWindow(this) is { } owner)
            MenuActions.RunCustom(action, CommandTarget(), owner);
    }

    /// <summary>Wykonuje polecenie panelu. False = to nie jest polecenie panelu.</summary>
    public bool Run(string id)
    {
        switch (id)
        {
            case Cmd.Open: OpenSelected(); break;
            case Cmd.Edit: EditSelected(); break;
            case Cmd.Cut: App.Ops.CopyToClipboard(SelectedPaths, cut: true); break;
            case Cmd.Copy: App.Ops.CopyToClipboard(SelectedPaths, cut: false); break;
            case Cmd.Paste: _ = App.Ops.PasteAsync(State.CurrentPath); break;
            case Cmd.CopyPath: CopyPathsAsText(); break;
            case Cmd.CreateShortcut: CreateShortcut(); break;
            case Cmd.PasteShortcut: _ = App.Ops.PasteShortcutsAsync(State.CurrentPath); break;
            case Cmd.Rename: RenameSelected(); break;
            case Cmd.CopyToOther: TransferToOther(move: false); break;
            case Cmd.MoveToOther: TransferToOther(move: true); break;
            case Cmd.Delete: _ = App.Ops.DeleteAsync(SelectedPaths, permanent: false); break;
            case Cmd.DeletePermanently: _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true); break;
            case Cmd.NewFolder: NewFolder(); break;
            case Cmd.Pack: RunExtra("zip", L.T("Zaznacz pliki do spakowania")); break;
            case Cmd.Unpack: RunExtra("unzip", L.T("Zaznacz archiwa do wypakowania")); break;
            case Cmd.AddFavorite:
                var favorites = SelectedFileItems.Where(i => !i.IsDirectory && !i.IsDrive).Select(i => i.FullPath).ToList();
                if (favorites.Count > 0) App.Ops.AddFavorites(favorites);
                break;
            case Cmd.Hash: RunExtra("hash"); break;
            case Cmd.VerifySums: VerifyChecksums(); break;
            case Cmd.CreateSums: CreateChecksums(); break;
            case Cmd.Versions: RunExtra("versions"); break;
            case Cmd.Compute: AnalyzeSelectedNow(); break;
            case Cmd.Properties: if (!IsThisPc) RunExtra("properties"); break;

            case Cmd.SelectAll: Select(_ => true, add: false); break;
            case Cmd.SelectNone: Select(_ => false, add: false); break;
            case Cmd.SelectPattern: AskPattern(select: true); break;
            case Cmd.UnselectPattern: AskPattern(select: false); break;
            case Cmd.SelectInvert: InvertSelection(); break;
            case Cmd.SelectSameType: SelectSameType(); break;

            case Cmd.Refresh: HardRefresh(); break;
            case Cmd.Thumbnails: ToggleThumbs(); break;
            case Cmd.ColumnView: ToggleColumnView(); break;
            case Cmd.ZoomIn: ApplyThumbSize(ThumbPixels + 16, save: true); break;
            case Cmd.ZoomOut: ApplyThumbSize(ThumbPixels - 16, save: true); break;
            case Cmd.Analyst: ToggleAnalystView(); break;

            case Cmd.Back: GoBack(); break;
            case Cmd.Forward: GoForward(); break;
            case Cmd.Up: GoUp(); break;
            case Cmd.Home: GoHome(); break;
            case Cmd.Search: ShowSearch(""); break;
            case Cmd.Terminal:
                if (!IsThisPc && !IsRemote && !IsArchive)
                    MenuActions.OpenTerminal(SingleSelected is { IsDirectory: true } folder ? folder.FullPath : State.CurrentPath);
                break;
            case Cmd.SystemManager: ShowInWindowsExplorer(); break;
            case Cmd.Pin: App.Ops.Pin(State.CurrentPath); break;
            case Cmd.SetHome: SetCurrentAsHome(); break;
            case Cmd.Tidy: if (!IsThisPc && !IsRemote && !IsArchive) TidyDialog.ShowFor(State.CurrentPath); break;
            case Cmd.Duplicates: if (!IsThisPc && !IsRemote) DuplicatesDialog.ShowFor(State.CurrentPath); break;
            default: return false;
        }
        return true;
    }

    /// <summary>Dymki przycisków z aktualnymi skrótami.</summary>
    public void RefreshShortcutTips()
    {
        BackButton.ToolTip = Keys.Map.Tip(L.T("Wstecz"), Cmd.Back);
        ForwardButton.ToolTip = Keys.Map.Tip(L.T("Naprzód"), Cmd.Forward);
        RefreshButton.ToolTip = Keys.Map.Tip(L.T("Odśwież"), Cmd.Refresh);
        AnalystButton.ToolTip = Keys.Map.Tip(L.T("Widok analityka"), Cmd.Analyst);
        SearchButton.ToolTip = Keys.Map.Tip(L.T("Szukaj (albo zacznij pisać)"), Cmd.Search);
    }

    /// <summary>Kursor do pola ze ścieżką (Ctrl+L), cały adres zaznaczony.</summary>
    public void FocusPath()
    {
        Activate();
        PathBox.Focus();
        Keyboard.Focus(PathBox);
        PathBox.SelectAll();
    }

    /// <summary>Kopiowanie i przenoszenie do drugiego panelu bez pytania, jak przeciąganie: konflikty, postęp i Cofnij jak zwykle.</summary>
    void TransferToOther(bool move)
    {
        if (IsThisPc) return;
        var paths = SelectedPaths;
        if (paths.Count == 0)
        {
            App.Ops.Status(L.T("Zaznacz pliki do skopiowania albo przeniesienia"));
            return;
        }
        if (MainWindow.OtherPaneFolder(this) is not { } target)
        {
            App.Ops.Status(L.T("Nie ma drugiego panelu - otwórz układ z co najmniej dwoma panelami"));
            return;
        }
        _ = App.Ops.TransferAsync(paths, target, isMove: move);
    }
}
