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

    /// <summary>
    /// Elementy z archiwum → folder tymczasowy (z kartą postępu). Zwraca ścieżki wypakowanych elementów (w tej samej
    /// kolejności) i folder do usunięcia po użyciu; null = anulowano albo błąd (komunikat już pokazany).
    /// </summary>
    public static async Task<(List<string> Paths, string Temp)?> ExtractToTempAsync(IReadOnlyList<string> sources)
    {
        var temp = Path.Combine(Archives.TempRoot, "kopia-" + Guid.NewGuid().ToString("N")[..8]);
        using var card = App.Ops.StartProgress(L.T("Wypakowywanie z archiwum"), delayMs: 400);
        var skipped = new List<string>();
        try
        {
            bool done = await WithPasswordAsync(async () =>
            {
                skipped.Clear(); // ponowienie po haśle zaczyna od nowa
                // Każde archiwum osobno (zaznaczenie z jednego panelu jest zwykle z jednego archiwum).
                foreach (var group in sources.GroupBy(s => Archives.TrySplit(s, out var a, out _) ? a : "", PathUtil.Comparer))
                {
                    var progress = new Progress<(long Bytes, long Total, string Name)>(p =>
                        card.Report(p.Name, p.Total > 0 ? (double)p.Bytes / p.Total : null));
                    skipped.AddRange(await Archives.ExtractAsync(group.ToList(), temp, progress, card.Token));
                }
            });
            if (!done)
            {
                TryDelete(temp);
                return null;
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(temp);
            App.Ops.Status(L.T("Anulowano"));
            return null;
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            App.Ops.Warn(L.T($"Nie udało się wypakować:\n{ex.Message}"));
            return null;
        }
        if (Archives.SkippedLinksText(skipped) is { } text) App.Ops.Warn(text);
        // Wskazane dowiązanie, którego nie utworzono, nie ma czego kopiować (mówi o nim komunikat wyżej).
        var paths = sources.Select(s => Path.Combine(temp, Path.GetFileName(Path.TrimEndingDirectorySeparator(s))))
            .Where(p => skipped.Count == 0 || Path.Exists(p) || new FileInfo(p).LinkTarget != null).ToList();
        return (paths, temp);
    }

    public static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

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
        var dlg = new PackDialog(suggested) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        var dest = Path.Combine(folder, dlg.FileName + Archives.Extension(dlg.Format));
        if (File.Exists(dest))
        {
            App.Ops.Warn(L.T($"Plik {Path.GetFileName(dest)} już istnieje - wybierz inną nazwę."));
            return;
        }
        using var card = App.Ops.StartProgress(L.T($"Pakowanie → {Path.GetFileName(dest)}"), delayMs: 300);
        try
        {
            var progress = new Progress<(long Bytes, long Total, string Name)>(p =>
                card.Report(p.Name, p.Total > 0 ? (double)p.Bytes / p.Total : null));
            var unrestorable = new List<string>();
            var warnings = await Archives.PackAsync(sources, dest, dlg.Format, progress, card.Token, dlg.KeepLinks, unrestorable);
            App.Ops.Status(L.T($"Utworzono {Path.GetFileName(dest)}"));
            if (Archives.PackReport(Path.GetFileName(dest), warnings, unrestorable) is { } report) App.Ops.Warn(report);
        }
        catch (OperationCanceledException)
        {
            App.Ops.Status(L.T("Anulowano"));
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się spakować:\n{ex.Message}"));
        }
        App.Ops.RefreshPanes();
    }
}

/// <summary>Okno „Spakuj”: nazwa archiwum, format i dowiązania.</summary>
public sealed class PackDialog : DialogBase
{
    readonly TextBox _name = new() { Margin = new Thickness(0, 6, 0, 0) };
    readonly ComboBox _format = new() { Margin = new Thickness(0, 6, 0, 0), MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _error;
    readonly CheckBox _links = new() { Content = L.T("Dowiązania symboliczne zapisuj jako dowiązania"), Margin = new Thickness(0, 12, 0, 0) };
    bool _wantLinks = App.Config.PackKeepLinks;

    public bool KeepLinks => _links.IsEnabled && _wantLinks;
    public string FileName => _name.Text.Trim();
    public Archives.PackFormat Format => (Archives.PackFormat)((ComboBoxItem)_format.SelectedItem).Tag;

    public PackDialog(string suggested) : base(L.T("Spakuj"), 460)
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
        body.Children.Add(_links);
        var linksHint = Label(Archives.LinksUnavailableText, secondary: true, size: 12);
        body.Children.Add(linksHint);
        void UpdateLinks()
        {
            bool can = Archives.CanStoreLinks(Format);
            _links.IsEnabled = can;
            _links.IsChecked = can && _wantLinks;
            linksHint.Visibility = can ? Visibility.Collapsed : Visibility.Visible;
        }
        UpdateLinks();
        _format.SelectionChanged += (_, _) => UpdateLinks();
        _links.Click += (_, _) => _wantLinks = _links.IsChecked == true;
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
