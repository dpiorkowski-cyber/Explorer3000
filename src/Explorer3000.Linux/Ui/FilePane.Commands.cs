using Avalonia.Controls;
using Avalonia.Input;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Polecenia panelu ze spisu <see cref="AppCommands"/>: klawisze na liście i w miniaturach oraz paleta wołają to samo.</summary>
public sealed partial class FilePane
{
    public CommandPlaces Place =>
        IsThisPc ? CommandPlaces.ThisPc : IsTrash ? CommandPlaces.Trash : IsRemote ? CommandPlaces.Remote : IsArchive ? CommandPlaces.Archive : CommandPlaces.Folder;

    /// <summary>Stan panelu dla palety: czego dotyczą polecenia i co ma sens.</summary>
    public CommandContext CommandState()
    {
        var selected = SelectedFileItems;
        return new CommandContext(Place, selected.Count, selected.Count(i => !i.IsDirectory))
        {
            OtherPane = MainWindow.OtherPaneFolder(this) != null,
            Thumbnails = _thumbMode,
            CanPaste = App.Ops.CanPaste,
            CanPasteShortcut = Ops.CanPasteShortcut,
            CanBack = _back.Count > 0,
            CanForward = _forward.Count > 0,
        };
    }

    /// <summary>Własne akcje, które menu prawego przycisku pokazałoby dla zaznaczenia (albo dla tego folderu).</summary>
    public List<CustomAction> CustomActionsNow()
    {
        var selected = SelectedFileItems;
        return IsVirtual || IsPlace ? new() : App.Config.Menu.CustomActions.Where(a => Ops.CustomApplies(a, selected, background: selected.Count == 0)).ToList();
    }

    public void RunCustomAction(string id)
    {
        if (CustomActionsNow().FirstOrDefault(a => a.Id == id) is not { } action) return;
        App.Ops.RunCustom(action, SelectedPaths is { Count: > 0 } paths ? paths.ToList() : [State.CurrentPath], State.CurrentPath);
    }

    void Grid_KeyDown(object? sender, KeyEventArgs e)
    {
        bool plainEdge = e.Key is Key.Home or Key.End && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0;
        if (plainEdge && sender == _grid) MoveToEdge(e.Key, e.KeyModifiers);
        else if (e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None && sender == _grid && ColumnViewActive && _inlineItem == null) ColumnArrow(e.Key);
        else if (e.Key == Key.Escape && (_filter.Length > 0 || _resultsMode)) CloseSearch(reload: true);
        else if (Keys.Find(e) is { } command && command.WorksIn(new CommandContext(Place) { Thumbnails = _thumbMode }))
        {
            if (!Run(command.Id)) (TopLevel.GetTopLevel(this) as MainWindow)?.RunCommand(command.Id);
        }
        else if (e.Key == Key.Apps) ShowContextMenu();
        else return;
        e.Handled = true;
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
            case Cmd.CreateShortcut: _ = CreateShortcut(); break;
            case Cmd.PasteShortcut: _ = App.Ops.PasteShortcutsAsync(State.CurrentPath); break;
            case Cmd.Rename: _ = RenameSelected(); break;
            case Cmd.CopyToOther: TransferToOther(move: false); break;
            case Cmd.MoveToOther: TransferToOther(move: true); break;
            // Kosz: Delete usuwa na zawsze (z pytaniem), jak w Dolphinie.
            case Cmd.Delete or Cmd.DeletePermanently when IsTrash: _ = DeleteFromTrashAsync(); break;
            case Cmd.Delete or Cmd.DeletePermanently: _ = App.Ops.DeleteAsync(SelectedPaths, permanent: id == Cmd.DeletePermanently); break;
            case Cmd.Restore: _ = RestoreFromTrashAsync(); break;
            case Cmd.NewFolder: _ = NewFolder(); break;
            case Cmd.NewTextFile: _ = NewTextFile(); break;
            case Cmd.Pack:
                if (SelectedPaths.Count == 0) App.Ops.Status(L.T("Zaznacz pliki do spakowania"));
                else _ = App.Ops.ZipAsync(SelectedPaths, State.CurrentPath);
                break;
            case Cmd.Unpack:
                if (SelectedFileItems is { Count: > 0 } packed && packed.All(i => !i.IsDirectory && Archives.CanBrowse(i.Name)))
                    _ = App.Ops.UnzipAsync(SelectedPaths, State.CurrentPath);
                else App.Ops.Status(L.T("Zaznacz archiwa do wypakowania"));
                break;
            case Cmd.AddFavorite:
                var favorites = SelectedFileItems.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
                if (favorites.Count > 0) App.Ops.AddFavorites(favorites);
                break;
            case Cmd.Hash:
                if (SingleSelected is { IsDirectory: false } hashed) App.Ops.ShowHashes(hashed.FullPath);
                break;
            case Cmd.VerifySums: VerifyChecksums(); break;
            case Cmd.CreateSums: CreateChecksums(); break;
            case Cmd.Compute: AnalyzeSelectedNow(); break;
            case Cmd.RepairPermissions:
                bool background = SelectedPaths.Count == 0;
                _ = App.Ops.RepairPermissionsAsync(background ? [State.CurrentPath] : SelectedPaths, opened: background);
                break;
            case Cmd.Versions: EarlierVersionsWindow.ShowFor(SingleSelected?.FullPath ?? State.CurrentPath); break;
            case Cmd.Properties:
                if (!IsThisPc && TopLevel.GetTopLevel(this) is Window owner && OperatingSystem.IsLinux())
                    PropertiesWindow.ShowFor(owner, SelectedFileItems, State.CurrentPath);
                break;

            case Cmd.SelectAll: Select(_ => true, add: false); break;
            case Cmd.SelectNone: Select(_ => false, add: false); break;
            case Cmd.SelectPattern: AskPattern(select: true); break;
            case Cmd.UnselectPattern: AskPattern(select: false); break;
            case Cmd.SelectInvert: InvertSelection(); break;
            case Cmd.SelectSameType: SelectSameType(); break;

            case Cmd.Refresh: HardRefresh(); break;
            case Cmd.Thumbnails: ToggleThumbs(); break;
            case Cmd.ColumnView: ToggleColumnView(); break;
            case Cmd.Labels: _ = EditLabelsAsync(); break;
            case Cmd.ZoomIn: SetThumbSize(_thumbPx + 16, save: true); break;
            case Cmd.ZoomOut: SetThumbSize(_thumbPx - 16, save: true); break;

            case Cmd.Back: GoBack(); break;
            case Cmd.Forward: GoForward(); break;
            case Cmd.Up: GoUp(); break;
            case Cmd.Home: GoHome(); break;
            case Cmd.Search: ShowSearch(""); break;
            case Cmd.Terminal: Dialogs.OpenTerminal(this, SingleSelected is { IsDirectory: true } folder ? folder.FullPath : State.CurrentPath); break;
            case Cmd.SystemManager when IsTrash: Desktop.Open("trash:///"); break;
            case Cmd.SystemManager: ShowInSystemFileManager(); break;
            case Cmd.Pin: App.Ops.Pin(State.CurrentPath); break;
            case Cmd.SetHome: SetCurrentAsHome(); break;
            case Cmd.Duplicates: DuplicatesWindow.ShowFor([State.CurrentPath]); break;
            case Cmd.Tidy: TidyWindow.ShowFor(State.CurrentPath); break;
            default: return false;
        }
        return true;
    }

    /// <summary>Kursor do pola ze ścieżką (Ctrl+L), cały adres zaznaczony.</summary>
    public void FocusPath()
    {
        _pathBox.Focus();
        _pathBox.SelectAll();
    }

    /// <summary>Plik w edytorze tekstu; to, czego nie da się edytować, otwiera się domyślnym programem.</summary>
    void EditSelected()
    {
        if (SingleSelected is not { IsDirectory: false, IsDrive: false } item) return;
        if (!IsRemote && !IsArchive && !PathUtil.IsSpecialFile(item.FullPath) && DesktopApps.LooksLikeText(item.FullPath)) _ = Editors.EditAsync(item.FullPath);
        else OpenItem(item);
    }

    /// <summary>Kopiowanie i przenoszenie do drugiego panelu bez pytania, jak przeciąganie: konflikty, postęp i Cofnij jak zwykle.</summary>
    void TransferToOther(bool move)
    {
        if (IsThisPc) return;
        // Z kosza tylko kopia: przeniesienie zostawiłoby w koszu opis bez pliku (do tego jest „Przywróć”).
        if (IsTrash && move)
        {
            App.Ops.Status(L.T("Z kosza: kopiowanie albo „Przywróć” w menu"));
            return;
        }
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
