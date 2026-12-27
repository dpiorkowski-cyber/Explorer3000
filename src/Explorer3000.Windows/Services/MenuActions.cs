using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Explorer3000.Dialogs;
using Explorer3000.Services.Sync;
using Explorer3000.Models;
using Microsoft.Win32;

namespace Explorer3000.Services;

public readonly record struct MenuAction(string Label, Action Run, bool Enabled = true);

/// <summary>Implementacje pozycji menu: nasze, dodatkowe i własne akcje użytkownika.</summary>
public static class MenuActions
{
    static string BuiltinLabel(string id)
    {
        var (label, gesture) = MenuCatalog.Builtins[id];
        // Skrót z ustawień (własny albo z zestawu Total Commandera), nie tylko domyślny.
        if (CommandOf(id) is { } command) gesture = Keys.Label(command);
        return gesture.Length > 0 ? $"{label}\t{gesture}" : label;
    }

    static string? CommandOf(string builtin) => builtin switch
    {
        "open" => Cmd.Open, "cut" => Cmd.Cut, "copy" => Cmd.Copy, "paste" => Cmd.Paste, "pasteShortcut" => Cmd.PasteShortcut,
        "rename" => Cmd.Rename, "createShortcut" => Cmd.CreateShortcut, "delete" => Cmd.Delete, "deletePermanent" => Cmd.DeletePermanently,
        "copyPath" => Cmd.CopyPath, "newFolder" => Cmd.NewFolder, "refresh" => Cmd.Refresh,
        _ => null,
    };

    static string WithKey(string label, string command) => Keys.Label(command) is { Length: > 0 } key ? $"{label}\t{key}" : label;

    static string X(string id) => MenuCatalog.Extras[id].Label;

    // =====================================================================
    // Nasze akcje podstawowe
    // =====================================================================

    public static MenuAction? Builtin(string id, MenuTarget t)
    {
        var pane = t.Pane;
        bool items = t.Items.Count > 0;
        bool files = !t.IsThisPc; // w "Ten komputer" nie ma operacji na plikach

        switch (id)
        {
            case "open" when items:
                return new MenuAction(BuiltinLabel(id), pane.OpenSelected);
            case "cut" when items && files:
                return new MenuAction(BuiltinLabel(id), () => App.Ops.CopyToClipboard(t.Paths, cut: true));
            case "copy" when items && files:
                return new MenuAction(BuiltinLabel(id), () => App.Ops.CopyToClipboard(t.Paths, cut: false));
            case "paste" when files:
                return new MenuAction(BuiltinLabel(id), () => _ = App.Ops.PasteAsync(t.FolderTarget ?? t.Folder), App.Ops.CanPaste);
            case "pasteShortcut" when files:
                return new MenuAction(BuiltinLabel(id), () => _ = App.Ops.PasteShortcutsAsync(t.FolderTarget ?? t.Folder), App.Ops.CanPasteShortcut);
            case "createShortcut" when items && files:
                return new MenuAction(BuiltinLabel(id), pane.CreateShortcut);
            case "rename" when t.Single != null && files:
                return new MenuAction(BuiltinLabel(id), pane.RenameSelected);
            case "rename" when t.Items.Count > 1 && files && !t.Items.Any(i => i.IsDrive):
                return new MenuAction(WithKey(L.T($"Zmień nazwy ({t.Items.Count})…"), Cmd.Rename), pane.RenameSelected);
            case "delete" when items && files:
                return new MenuAction(BuiltinLabel(id), () => _ = App.Ops.DeleteAsync(t.Paths, permanent: false));
            case "deletePermanent" when items && files:
                return new MenuAction(BuiltinLabel(id), () => _ = App.Ops.DeleteAsync(t.Paths, permanent: true));
            case "copyPath":
                return new MenuAction(items && t.Items.Count > 1 ? WithKey(L.T("Kopiuj ścieżki"), Cmd.CopyPath) : BuiltinLabel(id), pane.CopyPathsAsText);
            case "pin" when t.FolderTarget is string folder:
                return App.Ops.IsPinned(folder)
                    ? new MenuAction(L.T("Odepnij z paska"), () => App.Ops.Unpin(folder))
                    : new MenuAction(items ? L.T("Przypnij do paska") : L.T("Przypnij ten folder do paska"), () => App.Ops.Pin(folder));
            case "favorite" when files && t.Items.Any(i => !i.IsDirectory && !i.IsDrive):
            {
                // Ulubione to pliki - foldery przypina się na pasku bocznym.
                var favFiles = t.Items.Where(i => !i.IsDirectory && !i.IsDrive).Select(i => i.FullPath).ToList();
                return favFiles.Count == 1 && App.Ops.IsFavorite(favFiles[0])
                    ? new MenuAction(L.T("Usuń z ulubionych"), () => App.Ops.RemoveFavorite(favFiles[0]))
                    : new MenuAction(WithKey(L.T("Dodaj do ulubionych"), Cmd.AddFavorite), () => App.Ops.AddFavorites(favFiles), favFiles.Any(f => !App.Ops.IsFavorite(f)));
            }
            case "addSync" when t.FolderTarget is string syncFolder && SyncRunner.CanShowFolder(syncFolder):
                return new MenuAction(BuiltinLabel(id), () => App.Ops.AddToSync(syncFolder));
            case "share" when t.FolderTarget is string shareFolder && Sharing.ShareEdit.CanShare(shareFolder):
                return App.Config.SharedFolders.Any(s => PathUtil.SamePath(s.Path, shareFolder))
                    ? new MenuAction(L.T("Udostępnione w sieci - szczegóły…"), () => ShareUi.New(shareFolder))
                    : new MenuAction(BuiltinLabel(id), () => ShareUi.New(shareFolder));
            case "shareLink" when files && t.Single is { IsDrive: false } linkItem && Sharing.ShareLinks.CanLink(linkItem.FullPath):
                return new MenuAction(BuiltinLabel(id), () => ShareUi.ShowLinks(linkItem.FullPath));
            case "saveHost" when !items && pane.CanSaveShare:
                return new MenuAction(BuiltinLabel(id), pane.SaveShareToHosts);
            case "newFolder" when files:
                return new MenuAction(BuiltinLabel(id), pane.NewFolder);
            case "refresh" when !items:
                return new MenuAction(BuiltinLabel(id), pane.Refresh);
            case "setHome" when !items && files:
                return new MenuAction(BuiltinLabel(id), pane.SetCurrentAsHome);
            case "showInExplorer":
                return new MenuAction(BuiltinLabel(id), pane.ShowInWindowsExplorer);
        }
        return null;
    }

    /// <summary>Polecenia z menu Windows, które robimy po swojemu (Kosz z cofaniem, okno konfliktów...).</summary>
    public static bool HandleNativeVerb(string verb, MenuTarget t)
    {
        if (t.IsThisPc) return false;
        switch (verb.ToLowerInvariant())
        {
            case "delete" when t.Items.Count > 0:
                _ = App.Ops.DeleteAsync(t.Paths, permanent: (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                return true;
            case "rename" when t.Single != null:
                t.Pane.RenameSelected();
                return true;
            case "cut" when t.Items.Count > 0:
                App.Ops.CopyToClipboard(t.Paths, cut: true);
                return true;
            case "copy" when t.Items.Count > 0:
                App.Ops.CopyToClipboard(t.Paths, cut: false);
                return true;
            case "paste":
                _ = App.Ops.PasteAsync(t.FolderTarget ?? t.Folder);
                return true;
            case "link" when t.Items.Count > 0:
                t.Pane.CreateShortcut();
                return true;
            case "pastelink":
                _ = App.Ops.PasteShortcutsAsync(t.FolderTarget ?? t.Folder);
                return true;
        }
        return false;
    }

    // =====================================================================
    // Dodatkowe akcje od nas
    // =====================================================================

    public static MenuAction? Extra(string id, MenuTarget t, Window owner)
    {
        var single = t.Single;
        bool singleFile = single is { IsDirectory: false };

        switch (id)
        {
            case "terminal":
            {
                var dir = single is { IsDirectory: true } d ? d.FullPath : !t.IsThisPc && t.IsBackground ? t.Folder : null;
                return dir == null ? null : new MenuAction(X(id), () => OpenTerminal(dir));
            }
            case "notepadpp" when t.AllFiles && AppDetect.NotepadPlusPlus is string npp:
                return new MenuAction(X(id), () => Start(npp, string.Join(" ", t.Paths.Select(Quote))));
            case "obsidian" when singleFile && single!.FullPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                                 && AppDetect.ObsidianVaultFor(single.FullPath) != null:
                return new MenuAction(X(id), () => OpenUrl("obsidian://open?path=" + Uri.EscapeDataString(single.FullPath)));
            case "notepad" when t.AllFiles && t.Items.Count <= 10:
                return new MenuAction(X(id), () =>
                {
                    foreach (var p in t.Paths) Start(SystemTools.Notepad, Quote(p));
                });
            case "zip" when t.Items.Count > 0 && !t.IsThisPc && !Archives.IsInside(t.Folder):
                return new MenuAction(X(id), () => _ = ZipAsync(t));
            case "unzip" when t.AllFiles && t.Items.All(i => Archives.CanBrowse(i.Name)) && !t.Items.Any(i => Archives.IsEntry(i.FullPath)):
                return new MenuAction(X(id), () => _ = UnzipAsync(t));
            case "compare" when !t.IsThisPc && (t.Items.Count == 2 && (t.AllFiles || t.AllFolders) || single != null):
            {
                // Dwa zaznaczone foldery / pliki w jednym panelu albo element zaznaczony tu z elementem zaznaczonym w drugim panelu.
                if (t.Items.Count == 2) return new MenuAction(X(id), () => FolderCompareDialog.Open(t.Items[0].FullPath, t.Items[1].FullPath));
                var other = MainWindow.OtherPaneSelection(t.Pane, single!.IsDirectory);
                if (other == null || PathUtil.SamePath(other, single.FullPath)) return null;
                return new MenuAction(L.T($"Porównaj z „{PathUtil.DisplayName(other)}” (zaznaczony w drugim panelu)…"), () => FolderCompareDialog.Open(single.FullPath, other));
            }
            case "diskUsage":
            {
                // Zaznaczony folder albo dysk (także w „Ten komputer”), a na tle: bieżący folder.
                var dir = single is { IsDirectory: true } d ? d.FullPath : t.IsBackground && !t.IsThisPc ? t.Folder : null;
                return dir == null ? null : new MenuAction(X(id), () => DiskUsageDialog.ShowFor(dir));
            }
            case "duplicates" when !t.IsThisPc && !RemotePath.IsRemote(t.Folder):
            {
                // Zaznaczone foldery (kilka naraz), a na tle: bieżący folder.
                var dirs = t.Items.Count > 0 && t.AllFolders ? t.Paths.ToArray() : t.IsBackground ? new[] { t.Folder } : null;
                return dirs == null ? null : new MenuAction(X(id), () => DuplicatesDialog.ShowFor(dirs));
            }
            case "tidy" when !RemotePath.IsRemote(t.Folder) && !Archives.IsInside(t.Folder):
            {
                // Zaznaczony folder albo dysk, a na tle: bieżący folder.
                var dir = single is { IsDirectory: true } d ? d.FullPath : t.IsBackground && !t.IsThisPc ? t.Folder : null;
                return dir == null ? null : new MenuAction(WithKey(X(id), Cmd.Tidy), () => TidyDialog.ShowFor(dir));
            }
            case "sums" when t.Items.Count > 0 && !t.IsThisPc && !RemotePath.IsRemote(t.Folder) && !Archives.IsInside(t.Folder):
                return singleFile && Checksums.IsList(single!.Name)
                    ? new MenuAction(WithKey(L.T("Sprawdź sumy…"), Cmd.VerifySums), () => _ = t.Pane.OpenChecksumsAsync(single.FullPath))
                    : new MenuAction(WithKey(L.T("Utwórz listę sum"), Cmd.CreateSums), t.Pane.CreateChecksums);
            case "versions" when !t.IsThisPc && t.Items.Count <= 1 && single is not { IsDrive: true } && !RemotePath.IsRemote(t.Folder) && !Archives.IsInside(t.Folder):
                return new MenuAction(WithKey(X(id), Cmd.Versions), () => EarlierVersionsDialog.ShowFor(single?.FullPath ?? t.Folder));
            case "hash" when singleFile:
                return new MenuAction(X(id), () => ShowHashes(single!.FullPath, owner));
            case "virustotal" when singleFile:
                return new MenuAction(X(id), () => _ = OpenVirusTotalAsync(single!));
            case "signature" when singleFile && Analyzer.IsSignable(single!.FullPath):
                return new MenuAction(X(id), () => ShowSignature(single.FullPath, owner));
            case "motw" when singleFile:
                return new MenuAction(X(id), () => ShowMotw(single!.FullPath, owner, t.Pane));
            case "ads" when singleFile:
                return new MenuAction(X(id), () => ShowAds(single!.FullPath, owner));
            case "properties":
            {
                var path = single?.FullPath ?? (t.Items.Count > 0 ? t.Items[0].FullPath : t.IsThisPc ? null : t.Folder);
                return path == null ? null : new MenuAction(X(id), () =>
                    ShellNative.SHObjectProperties(new WindowInteropHelper(owner).Handle, 0x2, path, null));
            }
        }
        return null;
    }

    static string Quote(string p) => p.Contains(' ') || p.Contains('&') ? $"\"{p}\"" : p;

    static void Start(string program, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się uruchomić {Path.GetFileName(program)}:\n{ex.Message}"));
        }
    }

    public static void OpenAsText(string path) => Start(AppDetect.NotepadPlusPlus ?? SystemTools.Notepad, Quote(path));

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się otworzyć adresu:\n{ex.Message}"));
        }
    }

    internal static void OpenTerminal(string dir)
    {
        var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
        try
        {
            if (File.Exists(wt))
                // „;” w nazwie folderu rozdzielałby w wt polecenia - cytowanie robi to samo co przy własnych akcjach.
                Process.Start(new ProcessStartInfo(wt, CustomCommand.WindowsArguments(wt, "-d \"{dir}\"", [], dir, dir)) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(SystemTools.PowerShell, "-NoExit") { UseShellExecute = true, WorkingDirectory = dir });
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się otworzyć terminala:\n{ex.Message}"));
        }
    }

    /// <summary>„Spakuj…”: zip / tar.gz (wbudowane) albo 7z (zainstalowany 7-Zip) - okno nazwy i formatu.</summary>
    static Task ZipAsync(MenuTarget t) => ArchiveUi.PackAsync(t.Paths, t.Folder);

    /// <summary>Każde zaznaczone archiwum do nowego folderu o jego nazwie (zwykłe kopiowanie: postęp, Cofnij).</summary>
    static async Task UnzipAsync(MenuTarget t)
    {
        foreach (var archive in t.Paths)
        {
            var dest = Path.Combine(t.Folder, ArchiveUi.StripArchiveExtension(Path.GetFileName(archive)));
            if (PathUtil.Exists(dest)) dest = PathUtil.UniqueName(dest, true);
            Directory.CreateDirectory(dest);
            await ArchiveUi.ExtractAllAsync(archive, dest, intoFolder: false);
            // Nic nie wypakowano (anulowane hasło, błąd): nie zostawiaj pustego folderu.
            try { if (!Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest); } catch { }
        }
    }

    // ---------------------------------------------------------- akcje analityka

    static void ShowHashes(string path, Window owner)
    {
        var dlg = new InfoDialog(L.T("Hash pliku"), PathUtil.Printable(Path.GetFileName(path))) { Owner = owner };
        var sha256 = dlg.AddRow("SHA-256", L.T("liczę…"));
        var sha1 = dlg.AddRow("SHA-1", L.T("liczę…"));
        var md5 = dlg.AddRow("MD5", L.T("liczę…"));
        var entropy = dlg.AddRow(L.T("Entropia"), L.T("liczę…"), copyable: false);
        string? hash = null;
        dlg.AddButton(L.T("Sprawdź w VirusTotal"), () =>
        {
            if (hash != null) OpenUrl("https://www.virustotal.com/gui/file/" + hash);
        });
        dlg.Loaded += async (_, _) =>
        {
            var r = await AnalysisWorker.Instance.AnalyzeNowAsync(path);
            if (r.Hash != HashState.Done)
            {
                sha256.Text = sha1.Text = md5.Text = entropy.Text = L.T("błąd odczytu pliku");
                return;
            }
            hash = r.Sha256;
            sha256.Text = r.Sha256 ?? "";
            sha1.Text = r.Sha1 ?? "";
            md5.Text = r.Md5 ?? "";
            entropy.Text = r.Entropy is double e ? $"{e:0.000} / 8" + (e > 7.2 ? L.T("  (wysoka: plik spakowany lub zaszyfrowany?)") : "") : "";
        };
        dlg.Show();
    }

    static async Task OpenVirusTotalAsync(FileItem item)
    {
        var sha = item.A is { Hash: HashState.Done, Sha256: string s } ? s : null;
        if (sha == null)
        {
            App.Ops.Status(L.T($"Liczę SHA-256 dla {item.Name}…"));
            var r = await AnalysisWorker.Instance.AnalyzeNowAsync(item.FullPath);
            sha = r.Sha256;
        }
        if (sha == null)
        {
            App.Ops.Warn(L.T("Nie udało się policzyć hasha pliku."));
            return;
        }
        App.Ops.Status(L.T("Otwieram VirusTotal (wysłany tylko hash)"));
        OpenUrl("https://www.virustotal.com/gui/file/" + sha);
    }

    static void ShowSignature(string path, Window owner)
    {
        var dlg = new InfoDialog(L.T("Podpis cyfrowy"), PathUtil.Printable(Path.GetFileName(path))) { Owner = owner };
        var status = dlg.AddRow(L.T("Stan"), L.T("sprawdzam…"), copyable: false);
        var signer = dlg.AddRow(L.T("Podpisał"), "");
        var kind = dlg.AddRow(L.T("Rodzaj"), "", copyable: false);
        var chain = dlg.AddRow(L.T("Łańcuch"), "", multiline: true);
        dlg.AddNote(L.T("Sprawdzanie odwołanych certyfikatów korzysta tylko z lokalnej pamięci Windows, bez zapytań do internetu."));
        dlg.Loaded += async (_, _) =>
        {
            var sig = await Task.Run(() => Analyzer.VerifySignature(path));
            status.Text = sig.Status;
            signer.Text = sig.Signer ?? "";
            kind.Text = !sig.Valid && sig.Signer == null ? "" : sig.Catalog ? L.T("Podpis katalogowy Windows (plik systemowy)") : L.T("Podpis osadzony w pliku (Authenticode)");
            chain.Text = string.Join(Environment.NewLine, sig.Chain.Select((c, i) => new string(' ', i * 2) + c));
        };
        dlg.Show();
    }

    static void ShowMotw(string path, Window owner, Controls.FilePane pane)
    {
        var raw = Analyzer.ReadMotwRaw(path);
        var dlg = new InfoDialog("Mark-of-the-Web", PathUtil.Printable(Path.GetFileName(path))) { Owner = owner };
        if (raw == null)
        {
            dlg.AddRow(L.T("Stan"), L.T("Brak znacznika: plik nie jest oznaczony jako pobrany z internetu."), copyable: false);
        }
        else
        {
            var (zone, host, referrer) = Analyzer.ReadMotw(path);
            dlg.AddRow(L.T("Strefa"), zone is int z ? $"{z} - {Analyzer.ZoneName(z)}" : L.T("brak"), copyable: false);
            dlg.AddRow(L.T("Pobrano z (HostUrl)"), host ?? "");
            dlg.AddRow(L.T("Strona źródłowa (ReferrerUrl)"), referrer ?? "");
            dlg.AddRow("Zone.Identifier", raw.Trim(), multiline: true);
            dlg.AddButton(L.T("Odblokuj (usuń znacznik)"), () =>
            {
                if (MessageBox.Show(dlg, L.T("Usunąć Mark-of-the-Web?\n\nWindows przestanie ostrzegać przy otwieraniu tego pliku, a SmartScreen i Office nie potraktują go jako pobranego z internetu."),
                        L.T("Odblokuj plik"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                try
                {
                    Analyzer.RemoveMotw(path);
                    dlg.Close();
                    pane.Refresh();
                    App.Ops.Status(L.T($"Odblokowano {Path.GetFileName(path)}"));
                }
                catch (Exception ex)
                {
                    App.Ops.Warn(L.T($"Nie udało się usunąć znacznika:\n{ex.Message}"));
                }
            });
        }
        dlg.Show();
    }

    static void ShowAds(string path, Window owner)
    {
        var streams = Analyzer.ListStreams(path);
        var dlg = new InfoDialog(L.T("Alternatywne strumienie danych"), PathUtil.Printable(Path.GetFileName(path))) { Owner = owner };
        if (streams.Count == 0)
            dlg.AddRow(L.T("Strumienie"), L.T("Brak - plik ma tylko główny strumień danych."), copyable: false);
        foreach (var (name, size) in streams)
            dlg.AddRow(name, $"{Fmt.Size(size)} ({size:N0} B)", copyable: false);
        if (streams.Count > 0)
            dlg.AddNote(L.T("Odczyt strumienia w PowerShellu: Get-Content -Path \"plik\" -Stream NAZWA"));
        dlg.Show();
    }

    // =====================================================================
    // Własne akcje użytkownika
    // =====================================================================

    public static bool CustomApplies(CustomAction a, MenuTarget t)
    {
        if (string.IsNullOrWhiteSpace(a.Program)) return false;
        switch (a.AppliesTo)
        {
            case "background":
                return t.IsBackground && !t.IsThisPc;
            case "folders":
                return t.AllFolders;
            case "both":
                return t.Items.Count > 0;
            default:
                if (!t.AllFiles) return false;
                var exts = a.Extensions.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(e => e.StartsWith('.') ? e : "." + e)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return exts.Count == 0 || t.Items.All(i => exts.Contains(Path.GetExtension(i.FullPath)));
        }
    }

    public static void RunCustom(CustomAction a, MenuTarget t, Window owner)
    {
        var targets = t.IsBackground ? new List<string> { t.Folder } : t.Paths;
        if (a.Confirm)
        {
            var what = targets.Count == 1 ? PathUtil.Printable(Path.GetFileName(targets[0].TrimEnd('\\'))) : Fmt.Count(targets.Count);
            if (MessageBox.Show(owner, L.T($"Uruchomić „{PathUtil.Printable(a.Name)}” dla: {what}?"), L.T("Własna akcja"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }

        var batches = a.MultiMode == "once" || t.IsBackground
            ? new List<List<string>> { targets }
            : targets.Select(p => new List<string> { p }).ToList();

        foreach (var batch in batches)
        {
            var program = CustomCommand.WindowsProgram(Expand(a.Program, batch, t), Environment.GetEnvironmentVariable("PATH"), File.Exists);
            string args;
            try { args = CustomCommand.WindowsArguments(program, a.Arguments, batch, t.Folder, t.IsThisPc ? "" : t.Folder); }
            catch (FormatException ex)
            {
                App.Ops.Warn(L.T($"Akcja „{a.Name}” nie uruchomiła się:\n{ex.Message}"));
                return;
            }
            var wd = Expand(a.WorkingDirectory, batch, t);
            if (!Directory.Exists(wd)) wd = t.IsThisPc ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : t.Folder;
            try
            {
                var psi = new ProcessStartInfo(program, args) { WorkingDirectory = wd };
                if (a.HideWindow && !a.RunAsAdmin)
                {
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                }
                else
                {
                    psi.UseShellExecute = true;
                    if (a.RunAsAdmin) psi.Verb = "runas";
                    if (a.HideWindow) psi.WindowStyle = ProcessWindowStyle.Hidden;
                }
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return; // anulowano okno UAC
            }
            catch (Exception ex)
            {
                App.Ops.Warn(L.T($"Akcja „{PathUtil.Printable(a.Name)}” nie uruchomiła się:\n{ex.Message}\n\nProgram: {PathUtil.Printable(program)}\nArgumenty: {PathUtil.Printable(args)}"));
                return;
            }
        }
    }

    /// <summary>Program i folder roboczy akcji; argumenty cytuje <see cref="CustomCommand.WindowsArguments"/>.</summary>
    static string Expand(string template, List<string> batch, MenuTarget t)
    {
        var first = batch.Count > 0 ? batch[0] : t.Folder;
        var name = Path.GetFileName(first.TrimEnd('\\'));
        return template
            .Replace("{paths}", string.Join(" ", batch.Select(p => $"\"{p}\"")))
            .Replace("{path}", first)
            .Replace("{dir}", t.IsThisPc ? "" : t.Folder)
            .Replace("{nameNoExt}", Path.GetFileNameWithoutExtension(name))
            .Replace("{name}", name)
            .Replace("{ext}", Path.GetExtension(name));
    }

    // =====================================================================
    // "Wszystkie opcje Windows": propozycja dodania często używanych
    // =====================================================================

    public static void RecordWindowsUsage(string label)
    {
        var m = App.Config.Menu;
        if (m.Entries.Any(e => e.Kind == MenuEntryKind.Windows &&
                               string.Equals(ShellNative.NormalizeLabel(e.Id), label, StringComparison.CurrentCultureIgnoreCase)))
            return;
        if (m.WindowsNever.Contains(label, StringComparer.CurrentCultureIgnoreCase)) return;

        m.WindowsUsage.TryGetValue(label, out var n);
        m.WindowsUsage[label] = ++n;
        App.Ops.SaveConfig();
        if (n < MenuConfig.SuggestAfterUses) return;

        App.Ops.Prompt(L.T($"Często używasz „{label}” z „Wszystkie opcje Windows”. Dodać do menu?"),
            (L.T("Tak"), () =>
            {
                int at = m.Entries.FindLastIndex(e => e.Kind == MenuEntryKind.Windows);
                if (at < 0) at = m.Entries.FindIndex(e => e.Kind == MenuEntryKind.Extra) - 1;
                m.Entries.Insert(Math.Clamp(at + 1, 0, m.Entries.Count), new MenuEntry { Kind = MenuEntryKind.Windows, Id = label });
                m.WindowsUsage.Remove(label);
                App.Ops.SaveConfig();
                App.Ops.Status(L.T($"Dodano „{label}” do menu"));
            }),
            (L.T("Nie teraz"), () =>
            {
                m.WindowsUsage[label] = 0;
                App.Ops.SaveConfig();
            }),
            (L.T("Nigdy"), () =>
            {
                m.WindowsNever.Add(label);
                m.WindowsUsage.Remove(label);
                App.Ops.SaveConfig();
            }));
    }

    public static void OpenMenuEditor(Window owner)
    {
        var dlg = new MenuEditorDialog(App.Config.Menu.Clone()) { Owner = owner };
        if (dlg.ShowDialog() != true) return;
        App.Config.Menu = dlg.Result;
        App.Config.Menu.Normalize();
        App.Ops.SaveConfig();
        App.Ops.Status(L.T("Zapisano menu kontekstowe"));
    }
}

/// <summary>Wykrywanie zainstalowanych programów (dla akcji i okna "Polecane programy").</summary>
public static class AppDetect
{
    static string? _npp;
    static bool _nppChecked;
    static List<string>? _vaults;
    static DateTime _vaultsStamp;

    public static void Reset()
    {
        _nppChecked = false;
        _vaults = null;
    }

    public static string? NotepadPlusPlus
    {
        get
        {
            if (_nppChecked) return _npp;
            _nppChecked = true;
            _npp = null;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var key = hklm.OpenSubKey(@"SOFTWARE\Notepad++");
                    if (key?.GetValue(null) is string dir)
                    {
                        var exe = Path.Combine(dir, "notepad++.exe");
                        if (File.Exists(exe)) return _npp = exe;
                    }
                }
                catch { }
            }
            foreach (var pf in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var exe = Path.Combine(Environment.GetFolderPath(pf), "Notepad++", "notepad++.exe");
                if (File.Exists(exe)) return _npp = exe;
            }
            return null;
        }
    }

    /// <summary>Vault Obsidiana zawierający plik (z %APPDATA%\obsidian\obsidian.json) albo null.</summary>
    public static string? ObsidianVaultFor(string path)
    {
        var cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obsidian", "obsidian.json");
        try
        {
            if (!File.Exists(cfg)) return null;
            var stamp = File.GetLastWriteTimeUtc(cfg);
            if (_vaults == null || stamp != _vaultsStamp)
            {
                _vaults = new List<string>();
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                if (doc.RootElement.TryGetProperty("vaults", out var vaults))
                    foreach (var v in vaults.EnumerateObject())
                        if (v.Value.TryGetProperty("path", out var p) && p.GetString() is string s)
                            _vaults.Add(s);
                _vaultsStamp = stamp;
            }
            return _vaults.FirstOrDefault(v => PathUtil.IsSameOrInside(path, v));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Czy w rejestrze odinstalowywania jest program o nazwie zaczynającej się od prefix.</summary>
    public static bool InstalledByDisplayName(string prefix)
    {
        var roots = new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Registry64),
        };
        foreach (var (hive, view) in roots)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall == null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    using var k = uninstall.OpenSubKey(name);
                    if (k?.GetValue("DisplayName") is string dn && dn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
        }
        return false;
    }

    /// <summary>Program dostępny w PATH, w aliasach WindowsApps albo w linkach winget.</summary>
    public static bool OnPath(string exe)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new List<string>
        {
            Path.Combine(local, "Microsoft", "WindowsApps", exe),
            Path.Combine(local, "Microsoft", "WinGet", "Links", exe),
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), exe));
        return candidates.Any(c =>
        {
            try { return File.Exists(c); }
            catch { return false; }
        });
    }
}
