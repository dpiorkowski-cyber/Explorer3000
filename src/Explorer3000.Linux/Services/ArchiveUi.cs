using Avalonia.Controls;
using Avalonia.Media;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Archiwa w oknie Linuxa (faza 1.5): pytanie o hasło, wypakowanie z postępem, „Spakuj…”. Logika w Core
/// (<see cref="Archives"/>); tu tylko okna i karta postępu. Odpowiednik ArchiveUi z wersji Windows.
/// </summary>
public static class ArchiveUi
{
    static Window Owner => App.Ops.Owner;

    /// <summary>
    /// Wykonuje operację na archiwum; zaszyfrowane albo złe hasło - okno hasła (sprawdzane od razu) i ponowienie.
    /// Fałsz = anulowane okno hasła.
    /// </summary>
    public static async Task<bool> WithPasswordAsync(Func<Task> operation)
    {
        while (true)
        {
            try
            {
                await operation();
                return true;
            }
            catch (ArchivePasswordException ex)
            {
                if (!await AskPassword(ex.Archive, ex.Message)) return false;
            }
        }
    }

    /// <summary>Okno hasła: hasło sprawdzane przed zamknięciem okna (złe - komunikat w oknie, można poprawić).</summary>
    static async Task<bool> AskPassword(string archive, string message)
    {
        var w = new DialogWindow(L.T("Hasło do archiwum"), 460);
        w.Body.Children.Add(Look.Text(message));
        var box = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(box);
        var error = new TextBlock { Foreground = Look.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        w.Body.Children.Add(error);
        bool ok = false;
        Button? submit = null;
        submit = w.AddButton("OK", async () =>
        {
            submit!.IsEnabled = false;
            Archives.SetPassword(archive, box.Text ?? "");
            try
            {
                await Archives.VerifyPasswordAsync(archive);
                ok = true;
                w.Close(true);
            }
            catch (ArchivePasswordException)
            {
                error.Text = L.T("Złe hasło.");
                error.IsVisible = true;
                box.SelectAll();
                box.Focus();
            }
            finally
            {
                submit.IsEnabled = true;
            }
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => box.Focus();
        await w.ShowOverAsync(Owner);
        return ok;
    }

    /// <summary>Elementy wypakowane do folderu roboczego, gotowe do przeniesienia na miejsce.</summary>
    /// <param name="Paths">Wypakowane elementy z <paramref name="Temp"/>.</param>
    /// <param name="Beside">Folder roboczy leży w folderze docelowym.</param>
    /// <param name="Row">Wiersz, w którym trwa cała operacja, od wypakowania po podsumowanie.</param>
    public sealed record Extracted(IReadOnlyList<string> Paths, string Temp, bool Beside, string Archive, OperationRow Row, CancellationTokenSource Abort, TimeSpan Elapsed)
    {
        /// <summary>Ścieżka do pokazania: archiwum zamiast folderu roboczego.</summary>
        public string Shown(string path) => PathUtil.Rebase(path, Temp, Archive);
    }

    /// <summary>
    /// Wypakowuje elementy z archiwów, z postępem w oknie operacji. Duże od razu w folderze docelowym (<see cref="Archives.NewTemp"/>).
    /// Null: anulowano albo błąd, o którym użytkownik już wie.
    /// </summary>
    public static async Task<Extracted?> ExtractToTempAsync(IReadOnlyList<string> sources, string targetDir)
    {
        var groups = sources.GroupBy(s => Archives.TrySplit(s, out var a, out _) ? a : "", PathUtil.Comparer).ToList();
        (long Bytes, int Files) size = default;
        (string Folder, bool Beside) temp;
        long? free;
        try
        {
            // Hasło przed otwarciem okna postępu: pytanie zadane później zostawało pod nim.
            if (!await WithPasswordAsync(() => Task.Run(() =>
                {
                    Archives.RequirePassword(sources);
                    size = Archives.Measure(sources);
                }))) return null;
            (temp, free) = await Task.Run(() =>
            {
                var place = Archives.NewTemp(sources, targetDir, size.Bytes);
                // Bez miejsca w folderze docelowym też nie ma po co zaczynać, nawet gdy pliki idą przez inny dysk.
                var there = PackSize.FreeSpace(targetDir);
                return (place, PackSize.MayNotFit(size.Bytes, there) ? there : PackSize.FreeSpace(Path.GetDirectoryName(place.Folder)!));
            });
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się wypakować:\n{ex.Message}"));
            return null;
        }
        if (PackSize.MayNotFit(size.Bytes, free))
        {
            await Task.Run(() => TryDelete(temp.Folder));
            App.Ops.Warn(L.F("Za mało miejsca, żeby wypakować: potrzeba {0}, a wolne jest {1}.", Fmt.Size(size.Bytes), Fmt.Size(free!.Value)));
            return null;
        }
        var skipped = new List<string>();
        var name = Path.GetFileName(groups[0].Key);
        Extracted? result = null;
        await App.Ops.WorkAsync(L.T("Wypakowywanie"), groups.Count == 1 ? $"„{name}”" : Fmt.Count(sources.Count), PathUtil.DisplayName(targetDir),
            [Path.GetDirectoryName(groups[0].Key)!, targetDir], _ => size, async work =>
            {
                bool ok = await WithPasswordAsync(async () =>
                {
                    skipped.Clear(); // ponowienie po haśle zaczyna od nowa
                    foreach (var group in groups)
                        skipped.AddRange(await work.RunAsync(() => Archives.ExtractAsync(group.ToList(), temp.Folder, Archives.ShowTarget(work.Progress, temp.Folder, targetDir), work.Token, work.Checkpoint)));
                });
                return ok ? L.F("Wypakowano: {0}", name) : null;
            }, L.T("Nie udało się wypakować."), L.T("Anulowano"), next: (row, abort, elapsed) =>
            {
                // Wskazane dowiązanie, którego nie utworzono, nie ma czego przenosić (mówi o nim komunikat niżej).
                var paths = sources.Select(s => Path.Combine(temp.Folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(s))))
                    .Where(p => skipped.Count == 0 || Path.Exists(p) || new FileInfo(p).LinkTarget != null).ToList();
                result = new Extracted(paths, temp.Folder, temp.Beside, groups[0].Key, row, abort, elapsed);
            });
        if (result == null) await Task.Run(() => TryDelete(temp.Folder));
        else if (Archives.SkippedLinksText(skipped) is { } text) App.Ops.Warn(text);
        return result;
    }

    /// <summary>Usuwa folder roboczy; nieudane usuwanie to nie błąd operacji.</summary>
    public static void TryDelete(string dir) => TempFiles.Delete(dir);

    /// <summary>Plik z archiwum do otwarcia programem (wypakowanie do folderu tymczasowego). Zwraca ścieżkę albo null.</summary>
    public static async Task<string?> ExtractForOpenAsync(string path)
    {
        string? result = null;
        using var card = App.Ops.StartProgress(L.T("Wypakowywanie z archiwum"), delayMs: 400);
        try
        {
            if (!await WithPasswordAsync(async () => result = await Archives.ExtractForOpenAsync(path, card.Token))) return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się wypakować:\n{ex.Message}"));
            return null;
        }
        return result;
    }

    /// <summary>„Wypakuj tutaj” / „Wypakuj do folderu”: cała zawartość archiwum przez zwykłe kopiowanie (konflikty, postęp, Cofnij).</summary>
    public static async Task ExtractAllAsync(string archive, string targetDir, bool intoFolder)
    {
        if (intoFolder)
        {
            if (await WritablePlaceAsync(targetDir) is not { } place) return;
            targetDir = Path.Combine(place, StripArchiveExtension(Path.GetFileName(archive)));
            try { Directory.CreateDirectory(targetDir); }
            catch (Exception ex)
            {
                App.Ops.Warn(L.T($"Nie udało się wypakować:\n{ex.Message}"));
                return;
            }
        }
        // Linux, archiwum tar do pustego folderu: systemowy tar wprost do celu - bez kopii w /tmp (na CachyOS i Fedorze
        // to pamięć RAM), z prawami, dowiązaniami i każdą kompresją, którą zna tar (gz, xz, bz2, zst). Bez Cofnij.
        if (!OperatingSystem.IsWindows() && Archives.IsTarFamily(archive) && Desktop.Which("tar") != null && IsEmptyDir(targetDir))
        {
            await SystemTarAsync(archive, targetDir);
            return;
        }
        IReadOnlyList<string> top;
        try
        {
            top = (await Task.Run(() => Archives.ListItems(archive, showHidden: true))).Select(i => i.FullPath).ToList();
        }
        catch (ArchivePasswordException)
        {
            if (!await WithPasswordAsync(() => Task.Run(() => Archives.ListItems(archive, showHidden: true)))) return;
            top = (await Task.Run(() => Archives.ListItems(archive, showHidden: true))).Select(i => i.FullPath).ToList();
        }
        catch (Exception ex)
        {
            App.Ops.Warn(ex.Message);
            return;
        }
        if (top.Count == 0) return;
        await App.Ops.TransferAsync(top, targetDir, isMove: false);
    }

    /// <summary>Ten sam folder, a gdy leży na dysku tylko do odczytu - wskazany przez użytkownika (null = anulowano).</summary>
    public static async Task<string?> WritablePlaceAsync(string folder)
    {
        while (TreeDelete.IsReadOnlyDisk(folder))
        {
            if (await FolderPickerWindow.PickAsync(Owner, L.T("Ten dysk jest tylko do odczytu - wybierz, gdzie wypakować"), Downloads) is not { } chosen) return null;
            folder = chosen;
        }
        return folder;
    }

    static string Downloads => Directory.Exists(KnownPaths.Downloads) ? KnownPaths.Downloads : KnownPaths.Profile;

    static bool IsEmptyDir(string dir)
    {
        try { return Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }

    /// <summary>
    /// Archiwum tar do pustego folderu: systemowy tar wprost do celu (<see cref="SystemTar"/>), z postępem w oknie operacji.
    /// </summary>
    static Task SystemTarAsync(string archive, string targetDir) =>
        App.Ops.WorkAsync(L.T("Wypakowywanie"), $"„{Path.GetFileName(archive)}”", PathUtil.DisplayName(targetDir),
            [Path.GetDirectoryName(archive)!, targetDir], _ => (new FileInfo(archive).Length, 0), async work =>
            {
                var error = await work.RunAsync(() => SystemTar.ExtractAsync(archive, targetDir, work.Progress, work.Token, work.Checkpoint));
                return error == null ? L.T($"Wypakowano do: {targetDir}") : throw new IOException(error);
            }, L.T("Nie udało się wypakować."), L.T("Przerwano. W folderze zostało to, co zdążyło się wypakować."));

    /// <summary>„paczka.tar.gz” → „paczka”, „zdjęcia.zip” → „zdjęcia”.</summary>
    public static string StripArchiveExtension(string name)
    {
        foreach (var ext in new[] { ".tar.gz", ".tar.xz", ".tar.bz2", ".tar.zst" })
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return name[..^ext.Length];
        var stripped = Path.GetFileNameWithoutExtension(name);
        return stripped.Length > 0 ? stripped : name;
    }

    /// <summary>„Spakuj…”: nazwa, format (zip, tar.gz, 7z gdy jest 7-Zip) i dowiązania, archiwum w <paramref name="folder"/>.</summary>
    public static async Task PackAsync(IReadOnlyList<string> sources, string folder)
    {
        if (sources.Count == 0) return;
        var suggested = sources.Count == 1
            ? StripArchiveExtension(Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0])))
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } f ? f : L.T("Archiwum");
        if (await AskPack(suggested, sources, folder) is not { } choice) return;
        var dest = Path.Combine(choice.Folder, choice.Name + Archives.Extension(choice.Format));
        if (File.Exists(dest))
        {
            App.Ops.Warn(L.T($"Plik {Path.GetFileName(dest)} już istnieje - wybierz inną nazwę."));
            return;
        }
        long before = 0;
        var warnings = new List<string>();
        var unrestorable = new List<string>();
        bool packed = await App.Ops.WorkAsync(L.T("Pakowanie"), sources.Count == 1 ? $"„{Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0]))}”" : Fmt.Count(sources.Count),
            Path.GetFileName(dest), [folder, choice.Folder], ct =>
            {
                var count = PackSize.Measure(sources, null, ct);
                before = count.Bytes;
                return (count.Bytes, (int)Math.Min(count.Files, int.MaxValue));
            }, async work =>
            {
                warnings.AddRange(await work.RunAsync(() => Archives.PackAsync(sources, dest, choice.Format, work.Progress, work.Token, choice.KeepLinks, unrestorable, work.Checkpoint)));
                return PackSize.Done(dest, before);
            }, L.T("Nie udało się spakować."), L.T("Przerwano pakowanie, niedokończone archiwum usunięto."),
            canPause: choice.Format != Archives.PackFormat.SevenZip); // 7-Zip to osobny program
        if (packed && Archives.PackReport(Path.GetFileName(dest), warnings, unrestorable) is { } report) App.Ops.Warn(report);
        App.Ops.RefreshAfterExternalDrop();
    }

    /// <summary>
    /// Okno „Spakuj”: nazwa archiwum, format i dowiązania; null = anulowano. Na dysku tylko do odczytu także miejsce
    /// zapisu (domyślnie Pobrane), zanim zacznie się długie pakowanie.
    /// </summary>
    static async Task<(string Name, Archives.PackFormat Format, bool KeepLinks, string Folder)?> AskPack(string suggested, IReadOnlyList<string> sources, string folder)
    {
        using var stop = new CancellationTokenSource();
        PackCount counted = default;
        bool counting = true;
        Action? showSize = null;
        var report = new Progress<PackCount>(c =>
        {
            if (!counting) return;
            counted = c;
            showSize?.Invoke();
        });
        var count = Task.Run(() => PackSize.Measure(sources, report, stop.Token));
        // Zwykle wiadomo od razu, że skrótów nie ma: wtedy okno o nich nie wspomina.
        await Task.WhenAny(count, Task.Delay(250));
        bool noLinks = count.IsCompletedSuccessfully && !count.Result.HasLinks;

        var w = new DialogWindow(L.T("Spakuj"), 460);
        w.Body.Children.Add(Look.Text(L.T("Nazwa archiwum"), muted: true));
        var name = new TextBox { Text = suggested };
        w.Body.Children.Add(name);
        w.Body.Children.Add(Look.Text(L.T("Format"), muted: true));
        var formats = new List<(string Label, Archives.PackFormat Format)>
        {
            ("zip", Archives.PackFormat.Zip),
            ("tar.gz", Archives.PackFormat.TarGz),
        };
        if (SevenZip.Available) formats.Add(("7z (7-Zip)", Archives.PackFormat.SevenZip)); // i18n: bez tłumaczenia
        var combo = new ComboBox { ItemsSource = formats.Select(f => f.Label).ToList(), MinWidth = 160 };
        combo.SelectedIndex = Math.Clamp(formats.FindIndex(f => (int)f.Format == App.Config.LastPackFormat), 0, formats.Count - 1);
        w.Body.Children.Add(combo);
        if (!SevenZip.Available)
            w.Body.Children.Add(Look.Text(L.T("Format 7z jest dostępny po zainstalowaniu 7-Zip (pakiet 7zip albo p7zip)."), 12, muted: true));
        var links = new CheckBox();
        ToolTip.SetTip(links, PackCount.LinksTip);
        var linksHint = Look.Text("", 12, muted: true);
        linksHint.TextWrapping = TextWrapping.Wrap;
        linksHint.MinHeight = 66; // dwa teksty różnej długości, jeden rozmiar okna
        var linksBox = new StackPanel { Children = { links, linksHint }, Margin = new Avalonia.Thickness(0, 4, 0, 0) };
        bool wantLinks = App.Config.PackKeepLinks;
        void UpdateLinks()
        {
            bool can = Archives.CanStoreLinks(formats[Math.Max(0, combo.SelectedIndex)].Format);
            links.IsEnabled = can;
            links.IsChecked = can && wantLinks;
            links.Content = counted.LinksLabel;
            linksHint.Text = can ? counted.LinksHint : Archives.LinksUnavailableText;
            linksBox.IsVisible = counted.HasLinks;
        }
        combo.SelectionChanged += (_, _) => UpdateLinks();
        links.IsCheckedChanged += (_, _) =>
        {
            if (links.IsEnabled) wantLinks = links.IsChecked == true;
        };
        TextBox? place = null;
        if (TreeDelete.IsReadOnlyDisk(folder))
        {
            var why = Look.Text(L.T("Ten dysk jest tylko do odczytu, więc archiwum trzeba zapisać gdzie indziej:"), 13);
            why.TextWrapping = TextWrapping.Wrap;
            why.Margin = new Avalonia.Thickness(0, 8, 0, 0);
            w.Body.Children.Add(why);
            place = new TextBox { Text = Downloads };
            var browse = Look.Button("…", async () =>
            {
                if (await FolderPickerWindow.PickAsync(w, L.T("Gdzie zapisać archiwum"), place.Text) is { } p) place.Text = p;
            }, L.T("Wybierz folder"));
            browse.Margin = new Avalonia.Thickness(6, 0, 0, 0);
            DockPanel.SetDock(browse, Dock.Right);
            w.Body.Children.Add(new DockPanel { Children = { browse, place } });
        }
        // Dwa wiersze od początku, żeby okno nie zmieniało rozmiaru w czasie liczenia.
        var size = Look.Text("", 12, muted: true);
        size.TextWrapping = TextWrapping.Wrap;
        size.MinHeight = 34;
        size.Margin = new Avalonia.Thickness(0, 6, 0, 0);
        w.Body.Children.Add(size);
        if (!noLinks)
        {
            w.Body.Children.Add(linksBox);
            w.Reserve(linksBox);
        }
        long? free = null;
        void ShowSize()
        {
            size.Text = PackSize.Text(counted, counting, free);
            size.Foreground = PackSize.MayNotFit(counted.Bytes, free) ? Look.Alert : Look.Muted;
            UpdateLinks();
        }
        showSize = ShowSize;
        async Task FreeAsync()
        {
            var where = place?.Text ?? folder;
            var space = await Task.Run(() => PackSize.FreeSpace(where)); // dysk sieciowy bez odpowiedzi nie zatrzymuje okna
            if (where != (place?.Text ?? folder)) return;
            free = space;
            ShowSize();
        }
        if (place != null) place.TextChanged += (_, _) => _ = FreeAsync();
        async Task CountAsync()
        {
            try { counted = await count; }
            catch (OperationCanceledException) { return; }
            counting = false;
            ShowSize();
        }
        ShowSize();
        var error = new TextBlock { Foreground = Look.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        w.Body.Children.Add(error);
        (string, Archives.PackFormat, bool, string)? result = null;
        w.AddButton(L.T("Spakuj"), () =>
        {
            var n = (name.Text ?? "").Trim();
            if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error.Text = L.T("Nieprawidłowa nazwa pliku.");
                error.IsVisible = true;
                return;
            }
            var where = place == null ? folder : (place.Text ?? "").Trim();
            if (where.StartsWith('~')) where = KnownPaths.Profile + where[1..];
            if (place != null && (!Path.IsPathFullyQualified(where) || !Directory.Exists(where) || TreeDelete.IsReadOnlyDisk(where)))
            {
                error.Text = L.T("W tym folderze nie da się zapisać archiwum. Wybierz inny.");
                error.IsVisible = true;
                return;
            }
            var format = formats[Math.Max(0, combo.SelectedIndex)].Format;
            App.Config.LastPackFormat = (int)format;
            App.Config.PackKeepLinks = wantLinks;
            App.Ops.Save();
            result = (n, format, linksBox.IsVisible && links.IsEnabled && wantLinks, where);
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
            _ = FreeAsync();
            _ = CountAsync();
        };
        await w.ShowOverAsync(Owner);
        stop.Cancel();
        return result;
    }
}
