using Avalonia.Controls;
using Avalonia.Layout;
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
        var status = w.Status;
        bool ok = false;
        Button? submit = null;
        submit = w.AddButton(L.T("Otwórz archiwum"), async () =>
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
                status.Error(L.T("To nie jest hasło do tego archiwum. Sprawdź wielkość liter i spróbuj jeszcze raz."));
                box.SelectAll();
                box.Focus();
            }
            catch (Exception ex)
            {
                // Plik zniknął, jest uszkodzony albo dysk przestał odpowiadać: inne hasło tu nie pomoże.
                status.Error(ex.Message);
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

    sealed record PackChoice(string Name, Archives.PackFormat Format, PackLevel Level, string Password, bool KeepLinks, string Folder)
    {
        /// <summary>Hasło nie ma prawa trafić do dziennika przez wypisanie całego wyboru.</summary>
        public override string ToString() => $"{Name}{Archives.Extension(Format)}";
    }

    /// <summary>„Spakuj…”: nazwa, format (zip, tar.gz, 7z gdy jest 7-Zip), kompresja, hasło i dowiązania, archiwum w <paramref name="folder"/>.</summary>
    public static async Task PackAsync(IReadOnlyList<string> sources, string folder)
    {
        if (sources.Count == 0) return;
        if (RemotePath.IsRemote(folder))
        {
            await PackOnServerAsync(sources, folder);
            return;
        }
        var suggested = sources.Count == 1
            ? StripArchiveExtension(Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0])))
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } f ? f : L.T("Archiwum");
        if (await AskPack(suggested, sources, folder) is not { } choice) return;
        var dest = Path.Combine(choice.Folder, choice.Name + Archives.Extension(choice.Format));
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
                warnings.AddRange(await work.RunAsync(() => Archives.PackAsync(sources, dest, choice.Format, work.Progress, work.Token, choice.KeepLinks, unrestorable, work.Checkpoint, choice.Level, choice.Password)));
                return PackSize.Done(dest, before);
            }, L.T("Nie udało się spakować."), L.T("Przerwano pakowanie, niedokończone archiwum usunięto."),
            canPause: !Archives.Uses7Zip(choice.Format, choice.Password.Length > 0)); // 7-Zip to osobny program
        if (packed && Archives.PackReport(Path.GetFileName(dest), warnings, unrestorable) is { } report) App.Ops.Warn(report);
        App.Ops.RefreshAfterExternalDrop();
    }

    /// <summary>„Spakuj…” na serwerze (<see cref="RemotePack"/>): to samo okno i wiersz operacji, tylko w trzech etapach.</summary>
    static async Task PackOnServerAsync(IReadOnlyList<string> sources, string folder)
    {
        using var job = new RemotePack(sources, folder);
        var suggested = sources.Count == 1 ? StripArchiveExtension(RemotePath.Name(sources[0])) : RemotePath.Name(folder) is { Length: > 0 } f ? f : L.T("Archiwum");
        if (await AskPack(suggested, sources, folder, job) is not { } choice) return;
        var name = choice.Name + Archives.Extension(choice.Format);
        var warnings = new List<string>();
        bool packed = await App.Ops.WorkAsync(L.T("Pakowanie"), sources.Count == 1 ? $"„{RemotePath.Name(sources[0])}”" : Fmt.Count(sources.Count), name, [RemotePack.Place],
            job.Measure, work => work.RunAsync<string?>(async () => await job.RunAsync(name, choice.Format, choice.Level, choice.Password, work.Progress, warnings, work.Token)),
            L.T("Nie udało się spakować."), L.T("Przerwano pakowanie. Na serwerze nic się nie zmieniło."), canPause: false); // pobierania i wysyłania nie da się wstrzymać
        if (packed && Archives.PackReport(name, warnings, []) is { } report) App.Ops.Warn(report);
        App.Ops.RefreshAfterExternalDrop();
    }

    /// <summary>
    /// Okno „Spakuj”: nazwa archiwum, format, kompresja, hasło i dowiązania; null = anulowano. Na dysku tylko do odczytu także miejsce
    /// zapisu (domyślnie Pobrane), zanim zacznie się długie pakowanie.
    /// </summary>
    /// <param name="server">Zaznaczenie leży na serwerze: liczy je ta praca, a okno mówi, co się stanie z plikami po drodze.</param>
    static async Task<PackChoice?> AskPack(string suggested, IReadOnlyList<string> sources, string folder, RemotePack? server = null)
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
        var count = server?.CountAsync() ?? Task.Run(() => PackSize.Measure(sources, report, stop.Token));
        // Zwykle wiadomo od razu, że skrótów nie ma: wtedy okno o nich nie wspomina.
        await Task.WhenAny(count, Task.Delay(250));
        bool noLinks = server != null || count.IsCompletedSuccessfully && !count.Result.HasLinks;

        var w = new DialogWindow(L.T("Spakuj"), 540);
        w.Body.Children.Add(Look.Text(L.T("Nazwa archiwum"), muted: true));
        var name = new TextBox { Text = suggested };
        w.Body.Children.Add(name);

        // Dwie równe kolumny, każda z podpisem nad polem.
        Grid Pair(string left, Control a, string right, Control b)
        {
            var grid = new Grid { ColumnDefinitions = [new(GridLength.Star), new(new GridLength(14)), new(GridLength.Star)], RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)], RowSpacing = 6 };
            void Put(Control c, int column, int row)
            {
                Grid.SetColumn(c, column);
                Grid.SetRow(c, row);
                grid.Children.Add(c);
            }
            Put(Look.Text(left, muted: true), 0, 0);
            Put(Look.Text(right, muted: true), 2, 0);
            Put(a, 0, 1);
            Put(b, 2, 1);
            return grid;
        }
        var formats = new List<(string Label, Archives.PackFormat Format)>
        {
            ("zip", Archives.PackFormat.Zip),
            ("tar.gz", Archives.PackFormat.TarGz),
        };
        void AddSevenZip()
        {
            if (SevenZip.Available && formats.All(f => f.Format != Archives.PackFormat.SevenZip)) formats.Insert(0, ("7z (7-Zip)", Archives.PackFormat.SevenZip)); // i18n: bez tłumaczenia
        }
        AddSevenZip();
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        void ShowFormats(Archives.PackFormat selected)
        {
            combo.ItemsSource = formats.Select(f => f.Label).ToList();
            combo.SelectedIndex = Math.Max(0, formats.FindIndex(f => f.Format == selected)); // bez 7-Zip pierwszy jest zip
        }
        ShowFormats(PackDefaults.Format(App.Config));
        Archives.PackFormat Format() => formats[Math.Max(0, combo.SelectedIndex)].Format;
        var levels = PackPassword.Levels;
        var level = new ComboBox { ItemsSource = levels.Select(PackPassword.LevelLabel).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        level.SelectedIndex = levels.ToList().IndexOf(PackDefaults.Level(App.Config));
        PackLevel Level() => levels[Math.Max(0, level.SelectedIndex)];
        w.Body.Children.Add(Pair(L.T("Format"), combo, L.T("Kompresja"), level));
        var levelHint = Steady.Lines(Look.Text("", 12, muted: true), 2);
        w.Body.Children.Add(levelHint);
        bool wantLinks = App.Config.PackKeepLinks;
        var defaults = Steady.Lines(Look.Text("", 12, muted: true), 2);
        defaults.VerticalAlignment = VerticalAlignment.Center;
        Button setDefault = null!;
        void ShowDefaults()
        {
            defaults.Text = PackDefaults.Text(App.Config, Format(), Level(), wantLinks, withLinks: !noLinks);
            setDefault.IsEnabled = !PackDefaults.Are(App.Config, Format(), Level(), wantLinks);
        }
        setDefault = Look.Button(PackDefaults.ButtonLabel, () =>
        {
            PackDefaults.Set(App.Config, Format(), Level(), wantLinks);
            App.Ops.Save();
            ShowDefaults();
        }, PackDefaults.ButtonTip);
        ToolTip.SetShowOnDisabled(setDefault, true);
        setDefault.VerticalAlignment = VerticalAlignment.Center;
        setDefault.Margin = new Avalonia.Thickness(14, 0, 0, 0);
        DockPanel.SetDock(setDefault, Dock.Right);
        w.Body.Children.Add(new DockPanel { Children = { setDefault, defaults } });

        var password = new TextBox { PasswordChar = '•' };
        var repeat = new TextBox { PasswordChar = '•' };
        w.Body.Children.Add(Pair(L.T("Hasło (puste = bez hasła)"), password, L.T("Powtórz hasło"), repeat));
        var passwordHint = Steady.Lines(Look.Text("", 12, muted: true), 3);
        string typed = "", typedAgain = "";
        void ShowOptions()
        {
            levelHint.Text = PackPassword.LevelHint(Level(), Format());
            ShowDefaults();
            passwordHint.Text = PackPassword.Hint(Format());
            bool can = PackPassword.Unavailable(Format()) == null;
            if (password.IsEnabled && !can) (typed, typedAgain) = (password.Text ?? "", repeat.Text ?? "");
            bool back = !password.IsEnabled && can;
            password.IsEnabled = repeat.IsEnabled = can;
            // Szare pole jest puste: archiwum bez hasła nie może wyglądać tak, jakby je miało.
            if (!can) password.Text = repeat.Text = "";
            else if (back) (password.Text, repeat.Text) = (typed, typedAgain);
        }
        if (PackPassword.Missing is { } missing)
        {
            var install = new Notice(3);
            Pieces.MissingPackage(install, w, missing, SystemPackages.SevenZip, () =>
            {
                SevenZip.Refresh();
                if (PackPassword.Missing is { } still)
                {
                    install.Error(still);
                    return;
                }
                install.Ok(L.T($"Zainstalowano: {"7-Zip"}"));
                var selected = Format();
                AddSevenZip();
                // zip był tu tylko w zastępstwie domyślnego 7z.
                ShowFormats(selected == Archives.PackFormat.Zip ? PackDefaults.Format(App.Config) : selected);
                ShowOptions();
            });
            w.Body.Children.Add(install);
        }
        else w.Body.Children.Add(passwordHint);
        combo.SelectionChanged += (_, _) => ShowOptions();
        level.SelectionChanged += (_, _) => ShowOptions();
        ShowOptions();
        var links = Steady.Captions(new CheckBox(), PackCount.LinksLabels);
        ToolTip.SetTip(links, PackCount.LinksTip);
        var linksHint = Steady.Lines(Look.Text("", 12, muted: true), 4);
        var linksBox = new StackPanel { Children = { links, linksHint }, Margin = new Avalonia.Thickness(0, 4, 0, 0) };
        void UpdateLinks()
        {
            bool can = Archives.CanStoreLinks(Format());
            links.IsEnabled = can && counted.HasLinks;
            links.IsChecked = links.IsEnabled && wantLinks;
            links.Content = counted.LinksLabel;
            linksHint.Text = counted.LinksText(counting, can);
        }
        combo.SelectionChanged += (_, _) => UpdateLinks();
        links.IsCheckedChanged += (_, _) =>
        {
            if (!links.IsEnabled) return;
            wantLinks = links.IsChecked == true;
            ShowDefaults();
        };
        TextBox? place = null;
        if (server == null && TreeDelete.IsReadOnlyDisk(folder))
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
        var size = Steady.Lines(Look.Text("", 12, muted: true), server == null ? 2 : 3);
        size.Margin = new Avalonia.Thickness(0, 6, 0, 0);
        w.Body.Children.Add(size);
        if (!noLinks) w.Body.Children.Add(linksBox);
        long? free = null;
        string? uncounted = null;
        void ShowSize()
        {
            size.Text = uncounted ?? (server == null ? PackSize.Text(counted, counting, free) : RemotePack.SizeText(counted, counting, free));
            size.Foreground = uncounted != null || (server == null ? PackSize.MayNotFit(counted.Bytes, free) : RemotePack.MayNotFit(counted, free)) ? Look.Alert : Look.Muted;
            UpdateLinks();
        }
        showSize = ShowSize;
        async Task FreeAsync()
        {
            string Where() => place?.Text ?? folder;
            var where = Where();
            var space = await Task.Run(() => server == null ? PackSize.FreeSpace(where) : RemotePack.FreeSpace()); // dysk sieciowy bez odpowiedzi nie zatrzymuje okna
            if (where != Where()) return;
            free = space;
            ShowSize();
        }
        if (place != null) place.TextChanged += (_, _) => _ = FreeAsync();
        async Task CountAsync()
        {
            try { counted = await count; }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (server != null)
            {
                uncounted = L.F("Nie udało się przejrzeć plików na serwerze: {0}", SystemMessages.Explain(ex.Message));
            }
            counting = false;
            ShowSize();
        }
        ShowSize();
        var status = w.Status;
        Button pack = null!;
        void Check()
        {
            var text = (name.Text ?? "").Trim();
            var wrong = NameRules.File(text);
            string first = password.Text ?? "", second = repeat.Text ?? "";
            var badPassword = PackPassword.Problem(Format(), first, second);
            if (wrong != null && text.Length > 0) status.Error(wrong);
            else if (wrong != null) status.Info(wrong);
            else if (badPassword == null) status.Clear();
            else if (first != second && first.StartsWith(second, StringComparison.Ordinal)) status.Info(badPassword); // jeszcze pisze
            else status.Error(badPassword);
            pack.IsEnabled = wrong == null && badPassword == null;
        }
        PackChoice? result = null;
        async Task<bool> TakenAsync(string where, string file)
        {
            if (server == null) return Path.Exists(Path.Combine(where, file));
            pack.IsEnabled = false;
            try { return await server.ExistsAsync(file); }
            catch (Exception) { return false; } // zerwane połączenie zgłosi samo pakowanie
            finally { Check(); }
        }
        pack = w.AddButton(L.T("Spakuj"), async () =>
        {
            var n = (name.Text ?? "").Trim();
            var where = place == null ? folder : (place.Text ?? "").Trim();
            if (where.StartsWith('~')) where = KnownPaths.Profile + where[1..];
            if (place != null && (!Path.IsPathFullyQualified(where) || !Directory.Exists(where) || TreeDelete.IsReadOnlyDisk(where)))
            {
                status.Error(L.T("W tym folderze nie da się zapisać archiwum. Wybierz inny."));
                return;
            }
            var format = Format();
            if (await TakenAsync(where, n + Archives.Extension(format)))
            {
                status.Error(L.F("Plik {0} już tu jest. Wpisz inną nazwę.", n + Archives.Extension(format)));
                name.Focus();
                return;
            }
            if (!w.IsVisible) return; // zamknięte, zanim serwer odpowiedział
            result = new PackChoice(n, format, Level(), password.Text ?? "", links.IsEnabled && wantLinks, where);
            w.Close(true);
        }, primary: true);
        foreach (var box in new[] { name, password, repeat }) box.TextChanged += (_, _) => Check();
        combo.SelectionChanged += (_, _) => Check();
        Check();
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
