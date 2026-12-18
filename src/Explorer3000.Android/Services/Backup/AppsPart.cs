using System.Globalization;
using Android.Content;
using Avalonia.Controls;
using Explorer3000.Android.Ui;
using Explorer3000.Services;
using AApp = Android.App.Application;
using AUri = Android.Net.Uri;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Aplikacje: lista wszystkich zainstalowanych pakietów (<c>aplikacje.json</c>) i - z opcją plików APK - pliki APK
/// aplikacji użytkownika w magazynie <c>&lt;root&gt;/aplikacje</c> (przyrostowo, tylko najnowsza wersja). Bez roota nie
/// ma danych aplikacji. Przywracanie instaluje brakujące albo starsze aplikacje z magazynu (okno systemu dla każdej),
/// a te bez plików APK otwiera w sklepie.
/// </summary>
sealed class AppsPart : IBackupPart
{
    public string Id => "apps";
    public string Title => L.T("Aplikacje");

    public string Description => L.T("Lista zainstalowanych aplikacji, a z plikami APK także same aplikacje (bez ich danych). Przywracanie instaluje brakujące aplikacje albo otwiera je w sklepie.");

    public string[] ExportPermissions => Array.Empty<string>(); // QUERY_ALL_PACKAGES - przy instalacji
    public string[] RestorePermissions => Array.Empty<string>();
    public string[] Files => new[] { AppsCatalog.FileName };

    const string OwnPackage = "io.github.explorer3000";

    // ---------------------------------------------------------------- kopia

    public string Export(BackupExportContext ctx)
    {
        ctx.Token.ThrowIfCancellationRequested();
        ctx.Progress(null, L.T("Aplikacje: lista zainstalowanych"));
        var apps = AppsCatalog.Installed();
        string summary = $"{apps.Count} {L.Pl(apps.Count, "aplikacja", "aplikacje", "aplikacji")}";
        if (ctx.IncludeApks)
        {
            var (uploaded, skipped, errors) = ExportApks(ctx, apps);
            summary += L.T($", APK: {uploaded} wysłanych, {skipped} bez zmian");
            if (errors.Count > 0)
            {
                if (uploaded == 0 && skipped == 0)
                    throw new IOException(L.T($"Nie udało się wysłać plików APK ({errors.Count}): {errors[0]}"));
                summary += L.T($", błędy: {errors.Count}");
            }
        }
        ctx.Progress(null, L.T("Aplikacje: zapis listy"));
        AppsCatalog.Save(Path.Combine(ctx.Dir, AppsCatalog.FileName), apps);
        return summary;
    }

    sealed record Pending(AppsEntry App, string PackageUri, string VersionUri, List<string> Versions, List<RemoteEntry> Existing);

    /// <summary>Wysyła brakujące pliki APK aplikacji użytkownika; wypełnia <see cref="AppsEntry.Apk"/>.</summary>
    static (int Uploaded, int Skipped, List<string> Errors) ExportApks(BackupExportContext ctx, List<AppsEntry> apps)
    {
        var ct = ctx.Token;
        var user = apps.Where(a => !a.System && !a.UpdatedSystem && a.LocalApks.Any(f => f.Name == "base.apk")).ToList();
        var errors = new List<string>();
        int skipped = 0, uploaded = 0;
        bool Fail(Exception ex) => ex is not OperationCanceledException && !ct.IsCancellationRequested;

        // Co już jest na serwerze (te same nazwy i rozmiary = bez zmian).
        var stored = AppsStore.Packages(ctx.AppsUri, ct);
        var todo = new List<Pending>();
        for (int i = 0; i < user.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var app = user[i];
            ctx.Progress(null, L.T($"Aplikacje: sprawdzanie {i + 1} / {user.Count}"));
            try
            {
                var packageUri = RemotePath.Combine(ctx.AppsUri, app.Package);
                var code = app.VersionCode.ToString(CultureInfo.InvariantCulture);
                var versionUri = RemotePath.Combine(packageUri, code);
                var versions = stored.Contains(app.Package)
                    ? AppsStore.Versions(packageUri, ct).Select(v => v.Name).ToList()
                    : new List<string>();
                var existing = versions.Contains(code) ? AppsStore.Files(versionUri, ct) : new List<RemoteEntry>();
                if (AppsStore.IsComplete(app, existing))
                {
                    app.Apk = app.LocalApks.Select(f => f.Name).ToList();
                    skipped++;
                    TryRemoveOthers(packageUri, versions, code, ct);
                    continue;
                }
                todo.Add(new Pending(app, packageUri, versionUri, versions, existing));
            }
            catch (Exception ex) when (Fail(ex))
            {
                errors.Add($"{app.Label}: {ex.Message}");
            }
        }

        long total = todo.Sum(t => t.App.ApkBytes), done = 0;
        for (int i = 0; i < todo.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = todo[i];
            var text = L.T($"Aplikacje: {t.App.Label} ({i + 1} / {todo.Count})");
            ctx.Progress(total > 0 ? (double)done / total : null, text);
            try
            {
                AppsStore.EnsureDir(t.PackageUri, ct);
                AppsStore.EnsureDir(t.VersionUri, ct);
                long start = done;
                AppsStore.Upload(t.App, t.VersionUri, t.Existing,
                    n => ctx.Progress(total > 0 ? (double)(start + n) / total : null, text), ct);
                t.App.Apk = t.App.LocalApks.Select(f => f.Name).ToList();
                uploaded++;
                TryRemoveOthers(t.PackageUri, t.Versions, RemotePath.Name(t.VersionUri), ct);
            }
            catch (Exception ex) when (Fail(ex))
            {
                errors.Add($"{t.App.Label}: {ex.Message}");
            }
            done += t.App.ApkBytes;
        }
        return (uploaded, skipped, errors);
    }

    /// <summary>Starsze wersje pakietu z magazynu; błąd nie psuje kopii (usunie je następna).</summary>
    static void TryRemoveOthers(string packageUri, List<string> versions, string keep, CancellationToken ct)
    {
        try { AppsStore.RemoveOtherVersions(packageUri, versions, keep, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { }
    }

    // ---------------------------------------------------------------- przywracanie

    /// <summary>Aplikacja do zainstalowania z magazynu.</summary>
    sealed record Candidate(AppsEntry App, AppsStore.Stored Stored)
    {
        public string Text => Stored.VersionCode == App.VersionCode && !string.IsNullOrEmpty(App.VersionName)
            ? $"{App.Label} ({App.VersionName})"
            : $"{App.Label} ({Stored.VersionCode})";
    }

    public async Task<string?> RestoreAsync(BackupRestoreContext ctx)
    {
        var file = Path.Combine(ctx.Dir, AppsCatalog.FileName);
        if (!File.Exists(file)) return L.T("W kopii nie ma listy aplikacji.");
        var backup = AppsCatalog.Load(file);

        // Magazyn APK na serwerze: najnowsza wersja każdego pakietu z kopii.
        Dictionary<string, AppsStore.Stored> stored;
        using (var cts = new CancellationTokenSource())
        {
            var progress = Dialogs.ShowProgress(L.T("Aplikacje"), cts);
            progress.Report(null, L.T("Sprawdzanie plików APK na serwerze…"));
            try
            {
                stored = await Task.Run(() => ListStore(ctx.AppsUri, backup, progress, cts.Token));
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception) when (cts.IsCancellationRequested)
            {
                return null;
            }
            finally
            {
                progress.Close();
            }
        }

        var install = new List<Candidate>();
        var store = new List<AppsEntry>();
        foreach (var app in backup)
        {
            if (app.Package == OwnPackage) continue; // instalacja samego programu przerwałaby przywracanie
            var installed = AppsCatalog.InstalledVersion(app.Package);
            if (stored.TryGetValue(app.Package, out var s))
            {
                if (installed == null || installed < s.VersionCode) install.Add(new Candidate(app, s));
            }
            else if (installed == null && !app.System && !app.UpdatedSystem)
                store.Add(app);
        }
        if (install.Count == 0 && store.Count == 0) return L.T("Wszystkie aplikacje z kopii są zainstalowane.");

        // Wybór (sklep w osobnym oknie, po nim wraca wybór).
        List<Candidate> chosen;
        while (true)
        {
            var (result, selected) = await ChooseAsync(install, store);
            if (result == Choice.Cancel) return null;
            if (result == Choice.Store)
            {
                await StoreAsync(store);
                if (install.Count == 0) return null;
                continue;
            }
            chosen = selected;
            break;
        }
        if (chosen.Count == 0) return null;

        if (!await EnsureInstallAllowedAsync()) return L.T("Brak zgody na instalowanie aplikacji - nic nie zainstalowano.");
        return await InstallAsync(chosen);
    }

    static Dictionary<string, AppsStore.Stored> ListStore(string appsUri, List<AppsEntry> backup, Dialogs.Progress progress,
        CancellationToken ct)
    {
        var result = new Dictionary<string, AppsStore.Stored>(StringComparer.Ordinal);
        var packages = AppsStore.Packages(appsUri, ct);
        var wanted = backup.Where(a => packages.Contains(a.Package)).ToList();
        for (int i = 0; i < wanted.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report((double)i / wanted.Count, wanted[i].Label);
            if (AppsStore.Latest(appsUri, wanted[i].Package, ct) is { } s) result[s.Package] = s;
        }
        return result;
    }

    enum Choice { Cancel, Store, Install }

    /// <summary>Lista z polami wyboru (zaznaczone wszystkie). Przyciski: Anuluj, [Otwórz w sklepie…], Zainstaluj.</summary>
    static async Task<(Choice, List<Candidate>)> ChooseAsync(List<Candidate> install, List<AppsEntry> store)
    {
        var body = new StackPanel { Spacing = 10 };
        var boxes = new List<(CheckBox Box, Candidate App)>();
        if (install.Count > 0)
        {
            body.Children.Add(Dialogs.Text(L.T("Aplikacje z kopii, których brakuje w telefonie albo są w starszej wersji. Każdą trzeba potwierdzić w oknie systemu.")));
            var list = new StackPanel { Spacing = 2 };
            foreach (var c in install.OrderBy(c => c.App.Label, StringComparer.CurrentCultureIgnoreCase))
            {
                // TextBlock, nie napis: „_” w napisie to znacznik klawisza skrótu.
                var box = new CheckBox { Content = new TextBlock { Text = c.Text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, IsChecked = true };
                boxes.Add((box, c));
                list.Children.Add(box);
            }
            body.Children.Add(new ScrollViewer { Content = list, MaxHeight = ListHeight() });
        }
        else
        {
            body.Children.Add(Dialogs.Text(L.T("Na serwerze nie ma plików APK aplikacji, których brakuje.")));
        }
        if (store.Count > 0)
            body.Children.Add(Dialogs.Text(L.T($"Bez plików APK w kopii: {store.Count} - można je zainstalować ze sklepu.")));

        var buttons = new List<Dialogs.Choice> { new(L.T("Anuluj")) };
        int storeIndex = -1, installIndex = -1;
        if (store.Count > 0)
        {
            storeIndex = buttons.Count;
            buttons.Add(new(L.T("Otwórz w sklepie…"), install.Count == 0));
        }
        if (install.Count > 0)
        {
            installIndex = buttons.Count;
            buttons.Add(new(L.T("Zainstaluj"), true));
        }
        int r = await Dialogs.ShowAsync(L.T("Przywróć aplikacje"), body, buttons,
            i => i == installIndex && !boxes.Any(b => b.Box.IsChecked == true) ? L.T("Zaznacz co najmniej jedną aplikację.") : null);
        if (r == storeIndex) return (Choice.Store, new());
        if (r == installIndex) return (Choice.Install, boxes.Where(b => b.Box.IsChecked == true).Select(b => b.App).ToList());
        return (Choice.Cancel, new());
    }

    /// <summary>Wysokość listy: ok. 60% ekranu, żeby przyciski okna były widoczne.</summary>
    static double ListHeight()
    {
        var m = AApp.Context.Resources?.DisplayMetrics;
        return m == null || m.Density <= 0 ? 360 : Math.Max(160, m.HeightPixels / m.Density * 0.6 - 120);
    }

    /// <summary>Lista aplikacji bez APK: dotknięcie otwiera stronę w sklepie; okno wraca, aż użytkownik je zamknie.</summary>
    static async Task StoreAsync(List<AppsEntry> store)
    {
        var sorted = store.OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        while (true)
        {
            int i = await Dialogs.ChooseAsync(L.T("Otwórz w sklepie"), sorted.Select(a => a.Label).ToList());
            if (i < 0) return;
            OpenInStore(sorted[i].Package);
        }
    }

    static void OpenInStore(string package)
    {
        var context = AApp.Context;
        foreach (var url in new[] { "market://details?id=" + package, "https://play.google.com/store/apps/details?id=" + package })
        {
            try
            {
                var intent = new Intent(Intent.ActionView, AUri.Parse(url));
                intent.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(intent);
                return;
            }
            catch (ActivityNotFoundException) { }
        }
    }

    /// <summary>
    /// Zgoda „Instalowanie nieznanych aplikacji” (Android 8+): wyjaśnienie, ustawienia i ponowne sprawdzenie po powrocie
    /// do programu.
    /// </summary>
    static async Task<bool> EnsureInstallAllowedAsync()
    {
        if (ApkInstaller.CanInstall) return true;
        if (!await Dialogs.ConfirmAsync(L.T("Zgoda na instalowanie"),
                L.T("Do instalacji aplikacji z kopii program potrzebuje zgody „Zezwalaj z tego źródła”. Po dotknięciu przycisku włącz ją i wróć do programu."),
                L.T("Otwórz ustawienia")))
            return false;
        var back = new TaskCompletionSource();
        void OnResumed() => back.TrySetResult();
        App.Resumed += OnResumed;
        try
        {
            ApkInstaller.OpenInstallSettings();
            await back.Task;
        }
        finally
        {
            App.Resumed -= OnResumed;
        }
        return ApkInstaller.CanInstall;
    }

    /// <summary>Po kolei: pobranie plików APK do pamięci podręcznej, instalacja (okno systemu), usunięcie plików.</summary>
    static async Task<string> InstallAsync(List<Candidate> chosen)
    {
        int installed = 0, failed = 0;
        string? firstError = null;
        var cacheRoot = Path.Combine(AApp.Context.CacheDir!.AbsolutePath, "kopia-apk");
        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(L.T("Instalowanie aplikacji"), cts);
        using var installer = new ApkInstaller();
        int i = 0;
        try
        {
            for (; i < chosen.Count; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var c = chosen[i];
                var label = c.App.Label;
                var head = $"{label} ({i + 1} / {chosen.Count})";
                var dir = Path.Combine(cacheRoot, c.App.Package);
                try
                {
                    // base.apk pierwszy (dla porządku w sesji).
                    var files = c.Stored.Files.OrderBy(f => f.Name == "base.apk" ? 0 : 1).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
                    long total = files.Sum(f => f.Length), done = 0;
                    Directory.CreateDirectory(dir);
                    var local = new List<string>();
                    foreach (var f in files)
                    {
                        var path = Path.Combine(dir, f.Name);
                        long start = done;
                        await AppsStore.DownloadAsync(RemotePath.Combine(c.Stored.Uri, f.Name), path,
                            n => progress.Report(total > 0 ? (double)(start + n) / total : null, L.T($"Pobieranie: {head}")), cts.Token);
                        done = start + f.Length;
                        local.Add(path);
                    }
                    progress.Report(null, L.T($"Instalowanie: {head}"));
                    var result = await installer.InstallAsync(c.App.Package, local, cts.Token);
                    if (result.Success) installed++;
                    else
                    {
                        failed++;
                        firstError ??= $"{label}: {Describe(result)}";
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !cts.IsCancellationRequested)
                {
                    failed++;
                    firstError ??= $"{label}: {ex.Message}";
                }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            // przerwane: podsumowanie tego, co zdążyło się zainstalować
        }
        finally
        {
            progress.Close();
            try { Directory.Delete(cacheRoot, true); } catch { }
        }
        int skipped = chosen.Count - installed - failed;
        var summary = L.T($"Zainstalowano: {installed}, nieudane: {failed}, pominięte: {skipped}");
        if (firstError != null) summary += "\n" + firstError;
        return summary;
    }

    /// <summary>Przyczyna nieudanej instalacji po polsku (komunikat systemu w nawiasie).</summary>
    static string Describe(ApkInstaller.Result r)
    {
        var text = r.Status switch
        {
            global::Android.Content.PM.PackageInstallStatus.FailureAborted => L.T("anulowano"),
            global::Android.Content.PM.PackageInstallStatus.FailureBlocked => L.T("zablokowane przez system"),
            global::Android.Content.PM.PackageInstallStatus.FailureConflict => L.T("konflikt z zainstalowaną wersją (inny podpis?)"),
            global::Android.Content.PM.PackageInstallStatus.FailureIncompatible => L.T("niezgodna z tym telefonem"),
            global::Android.Content.PM.PackageInstallStatus.FailureInvalid => L.T("uszkodzone pliki APK"),
            global::Android.Content.PM.PackageInstallStatus.FailureStorage => L.T("brak miejsca"),
            _ => L.T("błąd instalacji"),
        };
        return string.IsNullOrEmpty(r.Message) ? text : $"{text} ({r.Message})";
    }
}
