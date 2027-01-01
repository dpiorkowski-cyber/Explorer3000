using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Dialogs;
using PasswordBox = System.Windows.Controls.PasswordBox;

namespace Explorer3000.Services;

/// <summary>
/// Archiwa w oknie Windows (faza 1.5): pytanie o hasło, wypakowanie z postępem, „Spakuj…”. Logika w Core
/// (<see cref="Archives"/>); tu tylko okna i karta postępu.
/// </summary>
public static class ArchiveUi
{
    static Window Owner => Application.Current.MainWindow;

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
                var archive = ex.Archive;
                var dlg = new PasswordPromptDialog(L.T("Hasło do archiwum"), ex.Message, L.T("Otwórz archiwum"), async pw =>
                {
                    Archives.SetPassword(archive, pw);
                    try
                    {
                        await Archives.VerifyPasswordAsync(archive);
                        return null;
                    }
                    catch (ArchivePasswordException) { return L.T("To nie jest hasło do tego archiwum. Sprawdź wielkość liter i spróbuj jeszcze raz."); }
                }) { Owner = Owner };
                if (dlg.ShowDialog() != true) return false;
            }
        }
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

    /// <summary>Otwiera plik z archiwum programem (wypakowanie do folderu tymczasowego). Zwraca ścieżkę albo null.</summary>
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

    /// <summary>„Wypakuj tutaj” / „Wypakuj do folderu „nazwa””: cała zawartość archiwum przez zwykłe kopiowanie (konflikty, postęp, Cofnij).</summary>
    public static async Task ExtractAllAsync(string archive, string targetDir, bool intoFolder)
    {
        if (intoFolder)
        {
            var name = StripArchiveExtension(Path.GetFileName(archive));
            targetDir = Path.Combine(targetDir, name);
            Directory.CreateDirectory(targetDir);
        }
        IReadOnlyList<string> top;
        try
        {
            top = (await Task.Run(() => Archives.ListItems(archive, showHidden: true))).Select(i => i.FullPath).ToList();
        }
        catch (ArchivePasswordException)
        {
            // Lista wymaga hasła (7z z szyfrowanymi nagłówkami): zapytaj i spróbuj jeszcze raz.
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

    /// <summary>„paczka.tar.gz” → „paczka”, „zdjęcia.zip” → „zdjęcia”.</summary>
    public static string StripArchiveExtension(string name)
    {
        foreach (var ext in new[] { ".tar.gz", ".tar.xz", ".tar.bz2" })
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return name[..^ext.Length];
        var stripped = Path.GetFileNameWithoutExtension(name);
        return stripped.Length > 0 ? stripped : name;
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
        var dlg = await PackDialog.PrepareAsync(suggested, sources, folder);
        dlg.Owner = Owner;
        if (dlg.ShowDialog() != true) return;
        // Odczyt tutaj: pakowanie idzie w tle, a kontrolki okna wolno czytać tylko z wątku okna.
        var (format, keepLinks, level, password) = (dlg.Format, dlg.KeepLinks, dlg.Level, dlg.Password);
        var dest = Path.Combine(folder, dlg.FileName + Archives.Extension(format));
        long before = 0;
        var warnings = new List<string>();
        var unrestorable = new List<string>();
        bool packed = await App.Ops.WorkAsync(L.T("Pakowanie"), sources.Count == 1 ? $"„{Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0]))}”" : Fmt.Count(sources.Count),
            Path.GetFileName(dest), [folder, folder], ct =>
            {
                var count = PackSize.Measure(sources, null, ct);
                before = count.Bytes;
                return (count.Bytes, (int)Math.Min(count.Files, int.MaxValue));
            }, async work =>
            {
                warnings.AddRange(await work.RunAsync(() => Archives.PackAsync(sources, dest, format, work.Progress, work.Token, keepLinks, unrestorable, work.Checkpoint, level, password)));
                return PackSize.Done(dest, before);
            }, L.T("Nie udało się spakować."), L.T("Przerwano pakowanie, niedokończone archiwum usunięto."),
            canPause: !Archives.Uses7Zip(format, password.Length > 0)); // 7-Zip to osobny program
        if (packed && Archives.PackReport(Path.GetFileName(dest), warnings, unrestorable) is { } report) App.Ops.Warn(report);
        App.Ops.RefreshPanes();
    }

    /// <summary>„Spakuj…” na serwerze (<see cref="RemotePack"/>): to samo okno i wiersz operacji, tylko w trzech etapach.</summary>
    static async Task PackOnServerAsync(IReadOnlyList<string> sources, string folder)
    {
        using var job = new RemotePack(sources, folder);
        var suggested = sources.Count == 1 ? StripArchiveExtension(RemotePath.Name(sources[0])) : RemotePath.Name(folder) is { Length: > 0 } f ? f : L.T("Archiwum");
        var dlg = await PackDialog.PrepareAsync(suggested, sources, folder, job);
        dlg.Owner = Owner;
        if (dlg.ShowDialog() != true) return;
        var (format, level, password) = (dlg.Format, dlg.Level, dlg.Password);
        var name = dlg.FileName + Archives.Extension(format);
        var warnings = new List<string>();
        bool packed = await App.Ops.WorkAsync(L.T("Pakowanie"), sources.Count == 1 ? $"„{RemotePath.Name(sources[0])}”" : Fmt.Count(sources.Count), name, [RemotePack.Place],
            job.Measure, work => work.RunAsync<string?>(async () => await job.RunAsync(name, format, level, password, work.Progress, warnings, work.Token)),
            L.T("Nie udało się spakować."), L.T("Przerwano pakowanie. Na serwerze nic się nie zmieniło."), canPause: false); // pobierania i wysyłania nie da się wstrzymać
        if (packed && Archives.PackReport(name, warnings, []) is { } report) App.Ops.Warn(report);
        App.Ops.RefreshPanes();
    }
}

/// <summary>Okno „Spakuj”: nazwa archiwum, format, kompresja, hasło i dowiązania. Linux: <c>ArchiveUi.AskPack</c>.</summary>
public sealed class PackDialog : DialogBase
{
    readonly TextBox _name = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly ComboBox _format = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly ComboBox _level = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _levelHint = Steady.Lines(Pieces.Text("", 12, muted: true), 2);
    readonly TextBlock _defaults = Steady.Lines(Pieces.Text("", 12, muted: true), 2);
    readonly Button _setDefault;
    readonly bool _noLinks;
    readonly PasswordBox _password = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly PasswordBox _again = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _passwordHint = Steady.Lines(Pieces.Text("", 12, muted: true), 3);
    string _typed = "", _typedAgain = "";
    readonly TextBlock _size;
    readonly CheckBox _links = Steady.Captions(new CheckBox { ToolTip = PackCount.LinksTip }, PackCount.LinksLabels);
    readonly TextBlock _linksHint = Steady.Lines(Pieces.Text("", 12, muted: true), 4);
    readonly Button _pack;
    readonly string _folder;
    readonly RemotePack? _server; // zaznaczenie leży na serwerze: liczy je ta praca, a okno mówi, co się stanie z plikami po drodze
    string? _uncounted;
    long? _free;
    PackCount _counted;
    bool _counting = true;
    bool _wantLinks = App.Config.PackKeepLinks;

    public bool KeepLinks => _links.IsEnabled && _wantLinks;
    public string FileName => _name.Text.Trim();
    public Archives.PackFormat Format => (Archives.PackFormat)((ComboBoxItem)_format.SelectedItem).Tag;
    public PackLevel Level => (PackLevel)((ComboBoxItem)_level.SelectedItem).Tag;
    public string Password => _password.Password;

    /// <summary>Okno z zaczętym liczeniem. Zwykle od razu wiadomo, że skrótów nie ma: wtedy okno o nich nie wspomina.</summary>
    public static async Task<PackDialog> PrepareAsync(string suggested, IReadOnlyList<string> sources, string folder, RemotePack? server = null)
    {
        var stop = new CancellationTokenSource();
        PackDialog? dialog = null;
        var report = new Progress<PackCount>(c =>
        {
            if (dialog is not { _counting: true }) return;
            dialog._counted = c;
            dialog.Update();
        });
        var count = server?.CountAsync() ?? Task.Run(() => PackSize.Measure(sources, report, stop.Token));
        await Task.WhenAny(count, Task.Delay(250));
        dialog = new PackDialog(suggested, folder, server, noLinks: server != null || count.IsCompletedSuccessfully && !count.Result.HasLinks);
        dialog.Closed += (_, _) => stop.Cancel();
        dialog.Loaded += async (_, _) => await dialog.CountAsync(count);
        return dialog;
    }

    PackDialog(string suggested, string folder, RemotePack? server, bool noLinks) : base(L.T("Spakuj"), 540)
    {
        _folder = folder;
        _server = server;
        _noLinks = noLinks;
        _size = Steady.Lines(new TextBlock { FontSize = 12, Margin = new Thickness(0, 12, 0, 0) }, server == null ? 2 : 3);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T("Nazwa archiwum"), secondary: true));
        _name.Text = suggested;
        body.Children.Add(_name);
        _format.Items.Add(new ComboBoxItem { Content = "zip", Tag = Archives.PackFormat.Zip });
        _format.Items.Add(new ComboBoxItem { Content = "tar.gz", Tag = Archives.PackFormat.TarGz });
        if (SevenZip.Available) AddSevenZip();
        SelectFormat(PackDefaults.Format(App.Config));
        foreach (var level in PackPassword.Levels) _level.Items.Add(new ComboBoxItem { Content = PackPassword.LevelLabel(level), Tag = level });
        _level.SelectedIndex = PackPassword.Levels.ToList().IndexOf(PackDefaults.Level(App.Config));
        body.Children.Add(Pair(L.T("Format"), _format, L.T("Kompresja"), _level));
        _levelHint.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(_levelHint);
        _setDefault = Button(PackDefaults.ButtonLabel, () =>
        {
            PackDefaults.Set(App.Config, Format, Level, _wantLinks);
            App.Ops.SaveConfig();
            Update();
        });
        _setDefault.ToolTip = PackDefaults.ButtonTip;
        ToolTipService.SetShowOnDisabled(_setDefault, true);
        _setDefault.VerticalAlignment = _defaults.VerticalAlignment = VerticalAlignment.Center;
        _setDefault.Margin = new Thickness(14, 0, 0, 0);
        DockPanel.SetDock(_setDefault, Dock.Right);
        body.Children.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { _setDefault, _defaults } });
        body.Children.Add(Pair(L.T("Hasło (puste = bez hasła)"), _password, L.T("Powtórz hasło"), _again));
        _passwordHint.Margin = new Thickness(0, 6, 0, 0);
        if (PackPassword.Missing == null) body.Children.Add(_passwordHint);
        else
        {
            var missing = new Notice(3) { Margin = new Thickness(0, 6, 0, 0) };
            missing.Warn(PackPassword.Missing, (L.T("Zainstaluj…"), () =>
            {
                new RecommendedDialog { Owner = this }.ShowDialog();
                SevenZip.Refresh();
                if (PackPassword.Missing != null) return;
                missing.Ok(L.T($"Zainstalowano: {"7-Zip"}"));
                if (_format.Items.Count < 3)
                {
                    AddSevenZip();
                    if (Format == Archives.PackFormat.Zip) SelectFormat(PackDefaults.Format(App.Config)); // zip był tu tylko w zastępstwie domyślnego 7z
                }
                Update();
                Check();
            }));
            body.Children.Add(missing);
        }
        body.Children.Add(_size);
        _links.HorizontalContentAlignment = HorizontalAlignment.Left;
        if (!noLinks) body.Children.Add(new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _links, _linksHint } });
        _links.Click += (_, _) =>
        {
            _wantLinks = _links.IsChecked == true;
            Update();
        };

        _pack = Primary(L.T("Spakuj"), () => _ = SubmitAsync());
        body.Children.Add(Buttons(_pack, Cancel()));
        _ = Status; // miejsce na powód i błąd jest od początku
        SetBody(body);
        _name.TextChanged += (_, _) => Check();
        _password.PasswordChanged += (_, _) => Check();
        _again.PasswordChanged += (_, _) => Check();
        foreach (var box in new[] { _format, _level })
            box.SelectionChanged += (_, _) =>
            {
                Update();
                Check();
            };
        Update();
        Check();
        Loaded += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
    }

    void AddSevenZip() => _format.Items.Insert(0, new ComboBoxItem { Content = "7z (7-Zip)", Tag = Archives.PackFormat.SevenZip }); // i18n: bez tłumaczenia

    void SelectFormat(Archives.PackFormat format) =>
        _format.SelectedIndex = Math.Max(0, _format.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (Archives.PackFormat)i.Tag == format)); // bez 7-Zip pierwszy jest zip

    /// <summary>Dwie równe kolumny, każda z podpisem nad polem.</summary>
    static Grid Pair(string left, UIElement a, string right, UIElement b)
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Put(UIElement c, int column, int row)
        {
            Grid.SetColumn(c, column);
            Grid.SetRow(c, row);
            grid.Children.Add(c);
        }
        Put(Label(left, secondary: true), 0, 0);
        Put(Label(right, secondary: true), 2, 0);
        Put(a, 0, 1);
        Put(b, 2, 1);
        return grid;
    }

    void Update()
    {
        _levelHint.Text = PackPassword.LevelHint(Level, Format);
        _defaults.Text = PackDefaults.Text(App.Config, Format, Level, _wantLinks, withLinks: !_noLinks);
        _setDefault.IsEnabled = !PackDefaults.Are(App.Config, Format, Level, _wantLinks);
        _passwordHint.Text = PackPassword.Hint(Format);
        bool canLock = PackPassword.Unavailable(Format) == null;
        if (_password.IsEnabled && !canLock)
        {
            // Szare pole jest puste: archiwum bez hasła nie może wyglądać tak, jakby je miało.
            (_typed, _typedAgain) = (_password.Password, _again.Password);
            _password.IsEnabled = _again.IsEnabled = false;
            _password.Password = _again.Password = "";
        }
        else if (!_password.IsEnabled && canLock)
        {
            _password.IsEnabled = _again.IsEnabled = true;
            (_password.Password, _again.Password) = (_typed, _typedAgain);
        }
        _size.Text = _uncounted ?? (_server == null ? PackSize.Text(_counted, _counting, _free) : RemotePack.SizeText(_counted, _counting, _free));
        if (_uncounted != null || (_server == null ? PackSize.MayNotFit(_counted.Bytes, _free) : RemotePack.MayNotFit(_counted, _free))) _size.Foreground = Look.Alert;
        else _size.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        bool can = Archives.CanStoreLinks(Format);
        _links.IsEnabled = can && _counted.HasLinks;
        _links.IsChecked = _links.IsEnabled && _wantLinks;
        _links.Content = _counted.LinksLabel;
        _linksHint.Text = _counted.LinksText(_counting, can);
    }

    async Task CountAsync(Task<PackCount> count)
    {
        try
        {
            _free = await Task.Run(() => _server == null ? PackSize.FreeSpace(_folder) : RemotePack.FreeSpace()); // dysk sieciowy bez odpowiedzi nie zatrzymuje okna
            Update();
            _counted = await count;
            _counting = false;
            Update();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (_server != null)
        {
            _uncounted = L.F("Nie udało się przejrzeć plików na serwerze: {0}", SystemMessages.Explain(ex.Message));
            _counting = false;
            Update();
        }
    }

    void Check()
    {
        var wrong = NameRules.File(FileName);
        string first = _password.Password, second = _again.Password;
        var badPassword = PackPassword.Problem(Format, first, second);
        if (wrong != null && FileName.Length > 0) Status.Error(wrong);
        else if (wrong != null) Status.Info(wrong);
        else if (badPassword == null) Status.Clear();
        else if (first != second && first.StartsWith(second, StringComparison.Ordinal)) Status.Info(badPassword); // jeszcze pisze
        else Status.Error(badPassword);
        _pack.IsEnabled = wrong == null && badPassword == null;
    }

    async Task<bool> TakenAsync(string file)
    {
        if (_server == null) return Path.Exists(Path.Combine(_folder, file));
        _pack.IsEnabled = false;
        try { return await _server.ExistsAsync(file); }
        catch (Exception) { return false; } // zerwane połączenie zgłosi samo pakowanie
        finally { Check(); }
    }

    async Task SubmitAsync()
    {
        var file = FileName + Archives.Extension(Format);
        bool taken = await TakenAsync(file);
        if (!IsVisible) return; // zamknięte, zanim serwer odpowiedział
        if (taken)
        {
            Status.Error(L.F("Plik {0} już tu jest. Wpisz inną nazwę.", file));
            _name.Focus();
            return;
        }
        DialogResult = true;
    }
}
