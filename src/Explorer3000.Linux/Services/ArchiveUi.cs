using Avalonia.Controls;
using Avalonia.Media;
using Explorer3000.Linux.Ui;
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
            targetDir = Path.Combine(targetDir, StripArchiveExtension(Path.GetFileName(archive)));
            Directory.CreateDirectory(targetDir);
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

    static bool IsEmptyDir(string dir)
    {
        try { return Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }

    /// <summary>
    /// <c>tar -xf archiwum -C cel</c> z kartą postępu (przerwanie zatrzymuje tar). GNU tar sam pomija ścieżki
    /// bezwzględne i z <c>..</c>; właściciel plików = bieżący użytkownik.
    /// </summary>
    static async Task SystemTarAsync(string archive, string targetDir)
    {
        using var card = App.Ops.StartProgress(L.T("Wypakowywanie z archiwum"), delayMs: 400);
        card.Report(Path.GetFileName(archive), null);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("tar")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
            };
            foreach (var a in new[] { "-x", "--no-same-owner", "-f", archive, "-C", targetDir }) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            try { await p.WaitForExitAsync(card.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(); } catch { }
                App.Ops.Status(L.T("Anulowano"));
                return;
            }
            await stdout;
            var err = (await stderr).Trim();
            if (p.ExitCode != 0)
            {
                var detail = err.Length > 0 ? err : "tar: " + p.ExitCode;
                App.Ops.Warn(L.T($"Nie udało się wypakować:\n{detail}"));
            }
            else
                App.Ops.Status(L.T($"Wypakowano do: {targetDir}"));
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się wypakować:\n{ex.Message}"));
        }
    }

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
        if (await AskPack(suggested) is not { } choice) return;
        var dest = Path.Combine(folder, choice.Name + Archives.Extension(choice.Format));
        if (File.Exists(dest))
        {
            App.Ops.Warn(L.T($"Plik {Path.GetFileName(dest)} już istnieje - wybierz inną nazwę."));
            return;
        }
        using (var card = App.Ops.StartProgress(L.T($"Pakowanie → {Path.GetFileName(dest)}"), delayMs: 300))
        {
            try
            {
                var progress = new Progress<(long Bytes, long Total, string Name)>(p =>
                    card.Report(p.Name, p.Total > 0 ? (double)p.Bytes / p.Total : null));
                var unrestorable = new List<string>();
                var warnings = await Archives.PackAsync(sources, dest, choice.Format, progress, card.Token, choice.KeepLinks, unrestorable);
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
        }
        App.Ops.RefreshAfterExternalDrop();
    }

    /// <summary>Okno „Spakuj”: nazwa archiwum, format i dowiązania; null = anulowano.</summary>
    static async Task<(string Name, Archives.PackFormat Format, bool KeepLinks)?> AskPack(string suggested)
    {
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
        var links = new CheckBox { Content = L.T("Dowiązania symboliczne zapisuj jako dowiązania"), Margin = new Avalonia.Thickness(0, 4, 0, 0) };
        w.Body.Children.Add(links);
        var linksHint = Look.Text(Archives.LinksUnavailableText, 12, muted: true);
        w.Body.Children.Add(linksHint);
        bool wantLinks = App.Config.PackKeepLinks;
        void UpdateLinks()
        {
            bool can = Archives.CanStoreLinks(formats[Math.Max(0, combo.SelectedIndex)].Format);
            links.IsEnabled = can;
            links.IsChecked = can && wantLinks;
            linksHint.IsVisible = !can;
        }
        UpdateLinks();
        combo.SelectionChanged += (_, _) => UpdateLinks();
        links.IsCheckedChanged += (_, _) =>
        {
            if (links.IsEnabled) wantLinks = links.IsChecked == true;
        };
        var error = new TextBlock { Foreground = Look.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        w.Body.Children.Add(error);
        (string, Archives.PackFormat, bool)? result = null;
        w.AddButton(L.T("Spakuj"), () =>
        {
            var n = (name.Text ?? "").Trim();
            if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error.Text = L.T("Nieprawidłowa nazwa pliku.");
                error.IsVisible = true;
                return;
            }
            var format = formats[Math.Max(0, combo.SelectedIndex)].Format;
            App.Config.LastPackFormat = (int)format;
            App.Config.PackKeepLinks = wantLinks;
            App.Ops.Save();
            result = (n, format, links.IsEnabled && wantLinks);
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
        await w.ShowOverAsync(Owner);
        return result;
    }
}
