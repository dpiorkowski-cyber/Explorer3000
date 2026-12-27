using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Dialogs;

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
                var dlg = new PasswordPromptDialog(L.T("Hasło do archiwum"), ex.Message, async pw =>
                {
                    Archives.SetPassword(archive, pw);
                    try
                    {
                        await Archives.VerifyPasswordAsync(archive);
                        return null;
                    }
                    catch (ArchivePasswordException) { return L.T("Złe hasło."); }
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

    /// <summary>„Spakuj…”: nazwa, format (zip, tar.gz, 7z gdy jest 7-Zip) i dowiązania, archiwum w <paramref name="folder"/>.</summary>
    public static async Task PackAsync(IReadOnlyList<string> sources, string folder)
    {
        if (sources.Count == 0) return;
        var suggested = sources.Count == 1
            ? StripArchiveExtension(Path.GetFileName(Path.TrimEndingDirectorySeparator(sources[0])))
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } f ? f : L.T("Archiwum");
        var dlg = new PackDialog(suggested, sources, folder) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        // Odczyt tutaj: pakowanie idzie w tle, a kontrolki okna wolno czytać tylko z wątku okna.
        var (format, keepLinks) = (dlg.Format, dlg.KeepLinks);
        var dest = Path.Combine(folder, dlg.FileName + Archives.Extension(format));
        if (File.Exists(dest))
        {
            App.Ops.Warn(L.T($"Plik {Path.GetFileName(dest)} już istnieje - wybierz inną nazwę."));
            return;
        }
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
                warnings.AddRange(await work.RunAsync(() => Archives.PackAsync(sources, dest, format, work.Progress, work.Token, keepLinks, unrestorable, work.Checkpoint)));
                return PackSize.Done(dest, before);
            }, L.T("Nie udało się spakować."), L.T("Przerwano pakowanie, niedokończone archiwum usunięto."),
            canPause: format != Archives.PackFormat.SevenZip); // 7-Zip to osobny program
        if (packed && Archives.PackReport(Path.GetFileName(dest), warnings, unrestorable) is { } report) App.Ops.Warn(report);
        App.Ops.RefreshPanes();
    }
}

/// <summary>Okno „Spakuj”: nazwa archiwum, format i dowiązania.</summary>
public sealed class PackDialog : DialogBase
{
    readonly TextBox _name = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly ComboBox _format = new() { Margin = new Thickness(0, 6, 0, 0), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _error;
    readonly TextBlock _size, _linksHint;
    readonly CancellationTokenSource _stop = new();
    long? _free;
    PackCount _counted;
    bool _counting = true;
    readonly CheckBox _links = new() { ToolTip = PackCount.LinksTip };
    readonly StackPanel _linksBox = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    bool _wantLinks = App.Config.PackKeepLinks;

    public bool KeepLinks => _counted.HasLinks && _links.IsEnabled && _wantLinks;
    public string FileName => _name.Text.Trim();
    public Archives.PackFormat Format => (Archives.PackFormat)((ComboBoxItem)_format.SelectedItem).Tag;

    public PackDialog(string suggested, IReadOnlyList<string> sources, string folder) : base(L.T("Spakuj"), 460)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T("Nazwa archiwum")));
        _name.Text = suggested;
        body.Children.Add(_name);
        var formatLabel = Label(L.T("Format"));
        formatLabel.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(formatLabel);
        _format.Items.Add(new ComboBoxItem { Content = "zip", Tag = Archives.PackFormat.Zip });
        _format.Items.Add(new ComboBoxItem { Content = "tar.gz", Tag = Archives.PackFormat.TarGz });
        if (SevenZip.Available) _format.Items.Add(new ComboBoxItem { Content = "7z (7-Zip)", Tag = Archives.PackFormat.SevenZip }); // i18n: bez tłumaczenia
        var last = App.Config.LastPackFormat;
        _format.SelectedIndex = Math.Clamp(_format.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (int)(Archives.PackFormat)i.Tag == last), 0, _format.Items.Count - 1);
        body.Children.Add(_format);
        if (!SevenZip.Available)
            body.Children.Add(Label(L.T("Format 7z jest dostępny po zainstalowaniu 7-Zip (7-zip.org)."), secondary: true, size: 12));
        _format.SelectionChanged += (_, _) => Update();
        _links.Click += (_, _) => _wantLinks = _links.IsChecked == true;
        // Dwa wiersze od początku, żeby okno nie zmieniało rozmiaru w czasie liczenia.
        _size = Label("", secondary: true, size: 12);
        _size.TextWrapping = TextWrapping.Wrap;
        _size.MinHeight = 34;
        _size.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_size);
        _linksHint = Label("", secondary: true, size: 12);
        _linksHint.TextWrapping = TextWrapping.Wrap;
        _linksHint.MinHeight = 66; // teksty różnej długości, jeden rozmiar okna
        _linksBox.Children.Add(_links);
        _linksBox.Children.Add(_linksHint);
        body.Children.Add(_linksBox);
        Reserve(_linksBox);
        Update();
        Loaded += async (_, _) => await CountAsync(sources, folder);
        Closed += (_, _) => _stop.Cancel();
        _error = Label("", size: 13);
        _error.Foreground = Look.Error;
        _error.Visibility = Visibility.Collapsed;
        body.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = L.T("Spakuj"), MinWidth = 100, IsDefault = true };
        ok.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        ok.Click += (_, _) => Submit();
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);
        SetBody(body);
        Loaded += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };
    }

    void Update()
    {
        _size.Text = PackSize.Text(_counted, _counting, _free);
        bool can = Archives.CanStoreLinks(Format);
        _links.IsEnabled = can;
        _links.IsChecked = can && _wantLinks;
        _links.Content = _counted.LinksLabel;
        _linksHint.Text = can ? _counted.LinksHint : Archives.LinksUnavailableText;
        _linksBox.Visibility = _counted.HasLinks ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task CountAsync(IReadOnlyList<string> sources, string folder)
    {
        var report = new Progress<PackCount>(c =>
        {
            if (!_counting) return;
            _counted = c;
            Update();
        });
        try
        {
            _free = await Task.Run(() => PackSize.FreeSpace(folder));
            _counted = await Task.Run(() => PackSize.Measure(sources, report, _stop.Token));
            _counting = false;
            Update();
        }
        catch (OperationCanceledException) { }
    }

    void Submit()
    {
        var name = FileName;
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            _error.Text = L.T("Nieprawidłowa nazwa pliku.");
            _error.Visibility = Visibility.Visible;
            return;
        }
        App.Config.LastPackFormat = (int)Format;
        App.Config.PackKeepLinks = _wantLinks;
        App.Ops.SaveConfig();
        DialogResult = true;
    }
}
