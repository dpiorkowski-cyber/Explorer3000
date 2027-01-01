using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Explorer3000.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000;

/// <summary>Polecenia całego okna ze spisu <see cref="AppCommands"/>, skróty klawiszowe i paleta poleceń.</summary>
public partial class MainWindow
{
    readonly CommandPalette _palette = new();
    readonly QuickLook _quickLook = new();

    FilePane? ActivePane => CurrentView?.Active ?? CurrentView?.Panes.FirstOrDefault();

    void InitCommands()
    {
        PreviewKeyDown += Window_PreviewKeyDown;
        Keys.Changed += RefreshShortcutTips;
        RefreshShortcutTips();
        if (Content is Grid root)
        {
            foreach (var (overlay, level) in new (Grid, int)[] { (_quickLook, 90), (_palette, 100) })
            {
                Grid.SetRowSpan(overlay, Math.Max(1, root.RowDefinitions.Count));
                Panel.SetZIndex(overlay, level);
                root.Children.Add(overlay);
            }
        }
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_palette.IsOpen || _quickLook.IsOpen || Keys.From(e) is not { } chord) return;
        var command = Keys.Find(chord);
        // „Odśwież (F5), żeby spróbować jeszcze raz” - także wtedy, gdy zamiast listy jest ten komunikat.
        if (CurrentView?.Active is { ShowsError: true } failed && (chord == new KeyChord("F5") || command?.Id == Cmd.Refresh))
        {
            failed.Retry();
            e.Handled = true;
            return;
        }
        if (command is not { Window: true } || chord.NeedsList) return; // bez Ctrl i Alt np. spacja: tylko na liście plików
        if (Keyboard.FocusedElement is TextBox or System.Windows.Controls.PasswordBox && (!command.InText || chord.EditsText)) return;
        RunCommand(command.Id);
        e.Handled = true;
    }

    void ShowQuickLook(FilePane? pane)
    {
        if (pane == null || _quickLook.IsOpen || pane.IsVirtual || pane.SelectedCount == 0) return;
        _quickLook.Open(pane.StepSelection, pane.OpenSelected, pane.FocusList);
    }

    /// <summary>Wykonuje polecenie ze spisu: okna albo aktywnego panelu.</summary>
    public void RunCommand(string id)
    {
        if (id.StartsWith(Cmd.WorkspaceNumber, StringComparison.Ordinal) && int.TryParse(id.AsSpan(Cmd.WorkspaceNumber.Length), out int number))
        {
            SwitchWorkspace(number - 1);
            return;
        }
        switch (id)
        {
            case Cmd.Palette: ShowPalette(); break;
            case Cmd.QuickLook: ShowQuickLook(ActivePane); break;
            case Cmd.Undo: App.Ops.Undo(); break;
            case Cmd.Redo: App.Ops.Redo(); break;
            case Cmd.Operations: App.Ops.ShowOperations(); break;
            case Cmd.Hidden: ToggleHidden(); break;
            case Cmd.Extensions: ToggleExtensions(); break;
            case Cmd.FolderSizes: ToggleFolderSizes(); break;
            case Cmd.Preview: TogglePreview(); break;
            case Cmd.Sidebar: ToggleSidebar(); break;
            case Cmd.Favorites: ToggleFavorites(); break;
            case Cmd.LayoutNext: StepLayout(1); break;
            case Cmd.LayoutPrevious: StepLayout(-1); break;
            case Cmd.AlwaysOnTop: TopmostButton_Click(this, new RoutedEventArgs()); break;
            case Cmd.Path: ActivePane?.FocusPath(); break;
            case Cmd.NextPane: FocusNextPane(); break;
            case Cmd.WorkspaceNext: StepWorkspace(1); break;
            case Cmd.WorkspacePrevious: StepWorkspace(-1); break;
            case Cmd.WorkspaceNew: AddWorkspace_Click(this, new RoutedEventArgs()); break;
            case Cmd.WorkspaceRename when !CurrentWorkspace.IsTemporary: RenameWorkspace(Cfg.ActiveWorkspace); break;
            case Cmd.WorkspaceDuplicate when !CurrentWorkspace.IsTemporary: DuplicateWorkspace(Cfg.ActiveWorkspace); break;
            case Cmd.WorkspaceRename or Cmd.WorkspaceDuplicate: SetStatus(L.T("Ta zakładka jest tymczasowa. Najpierw prawy klik na niej → Zachowaj jako obszar.")); break;
            case Cmd.ComparePanes: CompareButton_Click(this, new RoutedEventArgs()); break;
            case Cmd.DiskUsage: DiskUsageButton_Click(this, new RoutedEventArgs()); break;
            case Cmd.Settings: ShowProgramSettings(); break;
            case Cmd.SharedSettings: ShowSharedSettings(); break;
            case Cmd.Shortcuts: ShortcutsDialog.ShowFor(this, ScheduleSave); break;
            case Cmd.SyncPlan: _favorites.ShowPlan(); break;
            case Cmd.SyncHistory: SyncHistoryDialog.ShowSingle(); break;
            case Cmd.HostVault: HostsVaultUi.Show(this); break;
            case Cmd.CustomActions: MenuActions.OpenMenuEditor(this); break;
            case Cmd.FirstRun: ShowFirstRun(firstRun: false); break;
            case Cmd.Updates: _ = CheckForUpdatesAsync(manual: true); break;
            case Cmd.WhatsNew: _ = ShowWhatsNewManualAsync(); break;
            case Cmd.ConfigFolder: OpenConfigFolder(); break;
            case Cmd.ReportBug: new BugReportDialog { Owner = this }.Show(); break;
            case Cmd.Help: new HelpDialog { Owner = this }.Show(); break;
            default: ActivePane?.Run(id); break;
        }
    }

    void RefreshShortcutTips()
    {
        SidebarButton.ToolTip = Keys.Map.Tip(L.T("Pokaż / ukryj pasek boczny"), Cmd.Sidebar);
        FavoritesButton.ToolTip = Keys.Map.Tip(L.T("Pokaż / ukryj ulubione i synchronizację"), Cmd.Favorites);
        UpdateLayoutButton();
        foreach (var pane in EveryPane) pane.RefreshShortcutTips();
    }

    string LayoutTip(string name)
    {
        var text = L.T($"Układ: {name}");
        return Keys.Map.First(Cmd.LayoutPrevious) is { } previous && Keys.Map.First(Cmd.LayoutNext) is { } next
            ? $"{text}  ({(previous.Label == "Ctrl+Shift+←" && next.Label == "Ctrl+Shift+→" ? "Ctrl+Shift+← / →" : previous.Label + ", " + next.Label)})" : text;
    }

    void OpenConfigFolder()
    {
        Directory.CreateDirectory(ConfigService.Dir);
        Process.Start(new ProcessStartInfo(ConfigService.Dir) { UseShellExecute = true });
    }

    void StepLayout(int step)
    {
        int count = LayoutTemplates.All.Length;
        ApplyTemplate(LayoutTemplates.All[(LayoutTemplates.IndexOf(CurrentWorkspace.Template) + step + count) % count].Id);
    }

    void StepWorkspace(int step)
    {
        int count = Cfg.Workspaces.Count;
        SwitchWorkspace((Cfg.ActiveWorkspace + step + count) % count);
    }

    /// <summary>Klawiatura do następnego widocznego panelu, w kółko.</summary>
    void FocusNextPane()
    {
        if (CurrentView is not { } view || view.Panes.Count(p => p.IsVisible) < 2) return;
        var panes = view.Panes.Where(p => p.IsVisible).ToList();
        var next = panes[(view.Active is { } active ? panes.IndexOf(active) + 1 : 0) % panes.Count];
        SetActivePane(view, next);
        next.FocusList();
    }

    // =====================================================================
    // Paleta poleceń
    // =====================================================================

    void ShowPalette()
    {
        if (_palette.IsOpen)
        {
            _palette.Close(focusBack: true);
            return;
        }
        var pane = ActivePane;
        _palette.Open(PaletteItems(pane), Cfg.PaletteRecent, item =>
        {
            PaletteSearch.Remember(Cfg.PaletteRecent, item);
            ScheduleSave();
            RunPaletteItem(item);
        }, () => pane?.FocusList());
    }

    List<PaletteItem> PaletteItems(FilePane? pane)
    {
        var items = new List<PaletteItem>();
        var context = (pane?.CommandState() ?? new CommandContext(CommandPlaces.None)) with
        {
            CanUndo = App.Ops.CanUndo,
            CanRedo = App.Ops.CanRedo,
            SecondPane = CurrentView?.Panes.Count(p => p.IsVisible) > 1,
            OtherWorkspace = Cfg.Workspaces.Count > 1,
            TemporaryWorkspace = CurrentWorkspace.IsTemporary,
        };
        items.AddRange(AppCommands.All.Where(c => Keys.Available(c.Id) && !c.HiddenInPalette)
            .Select(c => new PaletteItem(PaletteKind.Command, c.Id, c.Name, AppCommands.GroupName(c.Group), Keys.Map.Text(c.Id), c.Words) { Blocked = c.Blocked(context) ?? "" }));

        for (int i = 0; i < Cfg.Workspaces.Count; i++)
            if (i != Cfg.ActiveWorkspace)
                items.Add(new PaletteItem(PaletteKind.Workspace, Cfg.Workspaces[i].Name, Cfg.Workspaces[i].Name, L.T("Obszar roboczy"), i < 9 ? Keys.Map.Text(Cmd.WorkspaceNumber + (i + 1)) : ""));

        // Foldery: przypięte, z paska bocznego i otwarte w panelach. Bez sprawdzania dysku: zawieszony udział zatrzymałby okno.
        var seen = new HashSet<string>(PathUtil.Comparer);
        void Folder(string path, string? name, string words = "")
        {
            if (!string.IsNullOrEmpty(path) && seen.Add(path))
                items.Add(new PaletteItem(PaletteKind.Folder, path, name ?? PathUtil.DisplayName(path), KnownPaths.IsVirtualPlace(path) ? "" : path, "", words));
        }
        foreach (var pinned in Cfg.Pinned) Folder(pinned.Path, string.IsNullOrWhiteSpace(pinned.Name) ? null : pinned.Name, L.T("przypięte"));
        Folder(KnownPaths.ThisPc, L.T("Ten komputer"), L.T("dyski"));
        Folder(KnownPaths.Profile, null, L.T("folder domowy"));
        foreach (var dir in new[] { KnownPaths.Desktop, KnownPaths.Downloads, KnownPaths.Documents }) Folder(dir, null);
        foreach (var state in Cfg.Workspaces.SelectMany(w => w.Panes)) Folder(state.CurrentPath, null);

        if (App.Hosts.IsLocked) items.Add(new PaletteItem(PaletteKind.Host, "", L.T("Odblokuj bazę hostów"), L.T("Hosty"), "", L.T("serwer ssh sftp hasło główne")));
        else
            foreach (var h in App.Hosts.Database.Hosts)
                items.Add(new PaletteItem(PaletteKind.Host, h.Id, h.DisplayName, h.Address, "", h.Group + " " + h.User));

        foreach (var f in Cfg.Favorites)
            items.Add(new PaletteItem(PaletteKind.Favorite, f.Path, string.IsNullOrWhiteSpace(f.Name) ? Path.GetFileName(f.Path) : f.Name, Path.GetDirectoryName(f.Path) ?? "", "", L.T("ulubione")));
        foreach (var j in Cfg.SyncJobs)
            items.Add(new PaletteItem(PaletteKind.Job, j.Id, j.Name, L.T("Zadanie synchronizacji: podgląd i start"), "", L.T("synchronizuj kopia zapasowa uruchom")));
        if (pane != null)
            foreach (var a in pane.CustomActionsNow())
                items.Add(new PaletteItem(PaletteKind.CustomAction, a.Id, a.Name, L.T("Własna akcja")));
        return items;
    }

    void RunPaletteItem(PaletteItem item)
    {
        switch (item.Kind)
        {
            case PaletteKind.Command: RunCommand(item.Id); break;
            case PaletteKind.Workspace: SwitchWorkspace(Cfg.Workspaces.FindIndex(w => w.Name == item.Id)); break;
            case PaletteKind.Folder or PaletteKind.Path: NavigateActivePane(item.Id); break;
            case PaletteKind.Host when item.Id.Length == 0: _ = HostsVaultUi.EnsureUnlockedAsync(this); break;
            case PaletteKind.Host: _sidebar.OpenHostById(item.Id); break;
            case PaletteKind.Favorite: _favorites.OpenFavorite(item.Id); break;
            case PaletteKind.Job: _favorites.RunJobById(item.Id); break;
            case PaletteKind.CustomAction: ActivePane?.RunCustomAction(item.Id); break;
        }
    }
}
