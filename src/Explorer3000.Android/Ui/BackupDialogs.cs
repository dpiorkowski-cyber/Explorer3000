using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Android.Services;
using Explorer3000.Android.Services.Backup;
using Explorer3000.Services;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Okna kopii telefonu (<see cref="PhoneBackup"/>): ustawienia (serwer i folder, części, foldery pamięci, harmonogram,
/// liczba kopii, hasło), szczegóły z uruchomieniem i przywracanie z wybranej migawki.
/// </summary>
public static class BackupDialogs
{
    static readonly int[] KeepChoices = { 3, 5, 10, 20, 30 };

    /// <summary>Dotknięcie „Kopia telefonu” na liście: ustawienia przy pierwszym razie, potem szczegóły.</summary>
    public static async Task DetailsAsync()
    {
        while (true)
        {
            var settings = PhoneBackup.Load();
            if (!settings.Configured)
            {
                if (!await EditAsync(settings)) return;
                await RunAsync();
                continue;
            }
            var connection = Remote.ConnectionFor(settings.Target);
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(Dialogs.Text(connection != null
                ? $"{PhoneServers.NameOf(App.Hosts, connection)}  {RemotePath.ServerPath(settings.Target)}" : settings.Target));
            var parts = BackupParts.All.Where(p => settings.Parts.Contains(p.Id)).Select(p => p.Title)
                .Concat(settings.Folders.Select(PhoneBackup.FolderLabel)).ToList();
            body.Children.Add(new TextBlock
            {
                Text = parts.Count > 0 ? string.Join(", ", parts) : L.T("Nic nie jest wybrane."),
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(Small(PhoneBackup.StateText(settings) + " · " + L.T($"zostaje {settings.Keep} ostatnich kopii")));
            if (PhoneBackup.LoadStatus() is { Ok: false, Errors.Count: > 0 } st)
                body.Children.Add(new TextBlock { Text = string.Join("\n", st.Errors.Take(6)), Foreground = Brushes.IndianRed, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            int r = await Dialogs.ShowAsync(L.T("Kopia telefonu"), body, new[]
            {
                new Dialogs.Choice(L.T("Zamknij")),
                new Dialogs.Choice(L.T("Wyłącz")),
                new Dialogs.Choice(L.T("Edytuj…")),
                new Dialogs.Choice(L.T("Przywróć…")),
                new Dialogs.Choice(L.T("Uruchom teraz"), true),
            });
            switch (r)
            {
                case 1:
                    if (await Dialogs.ConfirmAsync(L.T("Wyłączyć kopię telefonu?"),
                            L.T("Ustawienia kopii i zapamiętane hasło kopii znikną, kopia w tle przestanie działać. Kopie na serwerze zostają."),
                            L.T("Wyłącz")))
                    {
                        PhoneBackup.Remove();
                        return;
                    }
                    continue;
                case 2:
                    await EditAsync(settings);
                    continue;
                case 3:
                    await RestoreAsync(settings);
                    continue;
                case 4:
                    await RunAsync();
                    continue;
                default:
                    return;
            }
        }
    }

    static TextBlock Small(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

    static TextBlock Caption(string text) =>
        new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Avalonia.Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

    static CheckBox Check(string title, string? description, bool value)
    {
        var text = new StackPanel { Margin = new Avalonia.Thickness(0, 0, 14, 0) }; // nie pod paskiem przewijania
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(description)) text.Children.Add(Small(description));
        return new CheckBox { Content = text, IsChecked = value };
    }

    /// <summary>Ustawienia kopii. True - zapisano.</summary>
    public static async Task<bool> EditAsync(PhoneBackupSettings original)
    {
        bool isNew = !original.Configured;
        string target = original.Target;
        if (isNew)
        {
            var picked = await PickTargetAsync();
            if (picked == null) return false;
            target = picked;
        }
        var connection = Remote.ConnectionFor(target);
        if (connection == null)
        {
            await Dialogs.MessageAsync(L.T("Kopia telefonu"), L.T("Serwera kopii nie ma już na liście. Wybierz inny."));
            var picked = await PickTargetAsync();
            if (picked == null) return false;
            target = picked;
            connection = Remote.ConnectionFor(target)!;
        }

        var form = new StackPanel { Spacing = 4 };
        form.Children.Add(Caption(L.T($"Folder kopii na serwerze ({PhoneServers.NameOf(App.Hosts, connection)})")));
        var remote = new TextBox { Text = RemotePath.ServerPath(target) };
        form.Children.Add(remote);


        form.Children.Add(Caption(L.T("Co kopiować")));
        var partBoxes = new Dictionary<string, CheckBox>();
        CheckBox? apks = null;
        foreach (var part in BackupParts.All)
        {
            var box = Check(part.Title, part.Description, original.Parts.Contains(part.Id));
            partBoxes[part.Id] = box;
            form.Children.Add(box);
            if (part.Id == "apps")
            {
                apks = Check(L.T("Także pliki APK aplikacji"), L.T("Aplikacje zainstalowane przez Ciebie da się wtedy zainstalować z kopii bez sklepu. Same programy, bez ich danych (to wymaga roota)."), original.Apks);
                apks.Margin = new Avalonia.Thickness(28, 0, 0, 0);
                form.Children.Add(apks);
            }
        }

        form.Children.Add(Caption(L.T("Foldery pamięci (nowe i zmienione pliki, nic nie jest usuwane na serwerze)")));
        var folderBoxes = new Dictionary<string, CheckBox>();
        foreach (var f in PhoneBackup.StandardFolders.Concat(original.Folders.Except(PhoneBackup.StandardFolders)))
        {
            var box = Check(PhoneBackup.FolderLabel(f), null, original.Folders.Contains(f));
            folderBoxes[f] = box;
            form.Children.Add(box);
        }

        form.Children.Add(Caption(L.T("W tle")));
        var interval = new ComboBox
        {
            ItemsSource = PhoneBackup.Intervals.Select(PhoneBackup.IntervalText).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(PhoneBackup.Intervals, original.Interval)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        form.Children.Add(interval);
        form.Children.Add(Small(L.T("W tle tylko przez Wi-Fi i gdy bateria nie jest na wyczerpaniu. Termin wybiera Android; duża pierwsza kopia może się rozłożyć na kilka terminów.")));

        form.Children.Add(Caption(L.T("Ile kopii danych zostawić na serwerze")));
        var keep = new ComboBox
        {
            ItemsSource = KeepChoices.Select(k => k.ToString()).ToList(),
            SelectedIndex = Array.IndexOf(KeepChoices, original.Keep) is var k and >= 0 ? k : 2,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        form.Children.Add(keep);

        bool hasPassword = PhoneBackup.Password() != null;
        var pwPanel = new StackPanel { Spacing = 4 };
        pwPanel.Children.Add(Caption(L.T("Hasło kopii ustawień (szyfruje hasła serwerów; bez niego kopii nie da się odczytać)")));
        var pw1 = new TextBox { PasswordChar = '•', PlaceholderText = hasPassword ? L.T("zapisane - zostaw puste, aby nie zmieniać") : L.T("hasło") };
        var pw2 = new TextBox { PasswordChar = '•', PlaceholderText = L.T("powtórz hasło") };
        var pwWarning = new TextBlock { FontSize = 12, Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        pw1.TextChanged += (_, _) =>
        {
            var w = HostsVault.PasswordWarning(pw1.Text ?? "");
            pwWarning.Text = w;
            pwWarning.IsVisible = w != null;
        };
        pwPanel.Children.Add(pw1);
        pwPanel.Children.Add(pw2);
        pwPanel.Children.Add(pwWarning);
        form.Children.Add(pwPanel);
        var programBox = partBoxes["program"];
        pwPanel.IsVisible = programBox.IsChecked == true;
        programBox.IsCheckedChanged += (_, _) => pwPanel.IsVisible = programBox.IsChecked == true;
        if (apks != null)
        {
            var appsBox = partBoxes["apps"];
            apks.IsEnabled = appsBox.IsChecked == true;
            appsBox.IsCheckedChanged += (_, _) => apks.IsEnabled = appsBox.IsChecked == true;
        }

        string Target() => RemotePath.Format(connection, RemotePath.Normalize((remote.Text ?? "").Trim()));

        string? Validate(int button)
        {
            if (button != 2) return null;
            if (string.IsNullOrWhiteSpace(remote.Text) || RemotePath.Normalize(remote.Text.Trim()) == "/")
                return L.T("Podaj folder na serwerze (nie katalog główny).");
            if (programBox.IsChecked == true)
            {
                var p = pw1.Text ?? "";
                if (p.Length == 0 && !hasPassword) return L.T("Podaj hasło kopii ustawień.");
                if (p.Length > 0 && p != (pw2.Text ?? "")) return L.T("Hasła się różnią.");
            }
            if (!partBoxes.Values.Any(b => b.IsChecked == true) && !folderBoxes.Values.Any(b => b.IsChecked == true))
                return L.T("Wybierz co najmniej jedną rzecz do kopii.");
            return null;
        }

        int r = await Dialogs.ShowAsync(isNew ? L.T("Nowa kopia telefonu") : L.T("Kopia telefonu"), form,
            new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Inny serwer…")), new Dialogs.Choice(isNew ? L.T("Zapisz i uruchom") : L.T("Zapisz"), true) },
            Validate);
        if (r == 1)
        {
            // Inny serwer: okno od nowa z nowym folderem (pozostałe ustawienia jak przed zmianą).
            var picked = await PickTargetAsync();
            return await EditAsync(Clone(original, picked ?? target));
        }
        if (r != 2) return false;

        var settings = new PhoneBackupSettings
        {
            Target = Target(),
            Parts = partBoxes.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToList(),
            Folders = folderBoxes.Where(f => f.Value.IsChecked == true).Select(f => f.Key).ToList(),
            Apks = apks?.IsChecked == true,
            Interval = PhoneBackup.Intervals[Math.Max(0, interval.SelectedIndex)],
            Keep = KeepChoices[Math.Max(0, keep.SelectedIndex)],
        };
        if (!string.IsNullOrEmpty(pw1.Text)) PhoneBackup.SetPassword(pw1.Text);

        // Uprawnienia teraz - w tle nie ma kogo zapytać.
        var denied = new List<string>();
        foreach (var part in BackupParts.All.Where(p => settings.Parts.Contains(p.Id)))
            if (!await Permissions.RequestAsync(part.ExportPermissions))
                denied.Add(part.Title);
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && settings.Interval > 0)
            await Permissions.RequestAsync(new[] { global::Android.Manifest.Permission.PostNotifications });
        if (PhoneBackup.Save(settings) is { } error)
            await Dialogs.MessageAsync(L.T("Kopia w tle nie działa"), L.T($"Ustawienia zapisane, ale Android nie przyjął harmonogramu: {error}"));
        if (denied.Count > 0)
        {
            int c = await Dialogs.ShowAsync(L.T("Brak uprawnień"),
                Dialogs.Text(L.T($"Bez zgody te części będą pomijane: {string.Join(", ", denied)}. Zgodę można dać w ustawieniach aplikacji (Uprawnienia).")),
                new[] { new Dialogs.Choice(L.T("OK")), new Dialogs.Choice(L.T("Ustawienia aplikacji"), true) });
            if (c == 1) Permissions.OpenAppSettings();
        }
        return true;
    }

    static PhoneBackupSettings Clone(PhoneBackupSettings s, string target) => new()
    {
        Target = target,
        Parts = s.Parts.ToList(),
        Folders = s.Folders.ToList(),
        Apks = s.Apks,
        Interval = s.Interval,
        Keep = s.Keep,
    };

    /// <summary>Wybór serwera i połączenie (klucz, certyfikat, hasło potwierdza się teraz). Wynik: domyślny folder kopii albo null.</summary>
    static async Task<string?> PickTargetAsync()
    {
        var servers = PhoneServers.All(App.Hosts);
        if (servers.Count == 0)
        {
            await Dialogs.MessageAsync(L.T("Kopia telefonu"), L.T("Najpierw dodaj serwer (Ten telefon → Dodaj serwer…)."));
            return null;
        }
        int pick = await Dialogs.ChooseAsync(L.T("Serwer kopii"),
            servers.Select(c => $"{PhoneServers.NameOf(App.Hosts, c)}  ({PhoneServers.Describe(c)})").ToList());
        if (pick < 0) return null;
        var server = servers[pick];
        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(L.T($"Łączenie z {server.Host}…"), cts);
        try
        {
            var start = await Task.Run(() => Remote.StartUriAsync(server, cts.Token));
            var model = new string(DeviceName().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or ' ' ? ch : '_').ToArray()).Trim();
            return RemotePath.Combine(start, L.T($"Kopia telefonu {model}").Trim());
        }
        catch (Exception ex)
        {
            progress.Close();
            if (!cts.IsCancellationRequested) await Dialogs.MessageAsync(L.T("Nie udało się połączyć"), ex.Message);
            return null;
        }
        finally
        {
            progress.Close(); // drugie zamknięcie nic nie robi
        }
    }

    /// <summary>Nazwa telefonu z ustawień („Galaxy S21”), a gdy jej nie ma - model.</summary>
    static string DeviceName()
    {
        string? name = null;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(25))
                name = global::Android.Provider.Settings.Global.GetString(global::Android.App.Application.Context.ContentResolver,
                    global::Android.Provider.Settings.Global.DeviceName);
        }
        catch { }
        return string.IsNullOrWhiteSpace(name) ? global::Android.OS.Build.Model ?? "" : name;
    }

    /// <summary>Kopia teraz z oknem postępu i podsumowaniem.</summary>
    public static async Task RunAsync()
    {
        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(L.T("Kopia telefonu"), cts);
        PhoneBackup.Result? result;
        try
        {
            result = await Task.Run(() => PhoneBackup.Run(progress.Report, cts.Token));
        }
        finally
        {
            progress.Close();
        }
        if (result == null)
        {
            await Dialogs.MessageAsync(L.T("Kopia telefonu"), L.T("Kopia właśnie trwa (w tle). Spróbuj za chwilę."));
            return;
        }
        var lines = result.Lines.ToList();
        if (result.Errors.Count > 0) lines.Add("\n" + string.Join("\n", result.Errors.Take(8)));
        await Dialogs.MessageAsync(
            result.Cancelled ? L.T("Kopia przerwana") : result.Ok ? L.T("Kopia gotowa") : L.T("Kopia z błędami"),
            lines.Count > 0 ? string.Join("\n", lines) : L.T("Nic do skopiowania."));
    }

    /// <summary>Przywracanie: migawka, potem części.</summary>
    static async Task RestoreAsync(PhoneBackupSettings settings)
    {
        List<BackupSnapshot> snapshots;
        using (var cts = new CancellationTokenSource())
        {
            var progress = Dialogs.ShowProgress(L.T("Szukanie kopii…"), cts);
            try
            {
                snapshots = await Task.Run(() => PhoneBackup.Snapshots(settings.Target, cts.Token));
            }
            catch (Exception ex)
            {
                progress.Close();
                if (!cts.IsCancellationRequested) await Dialogs.MessageAsync(L.T("Przywracanie"), ex.Message);
                return;
            }
            progress.Close();
        }
        if (snapshots.Count == 0)
        {
            await Dialogs.MessageAsync(L.T("Przywracanie"), L.T("Na serwerze nie ma jeszcze pełnej kopii danych."));
            return;
        }
        int pick = await Dialogs.ChooseAsync(L.T("Z której kopii?"), snapshots.Select(s =>
            $"{s.Created:g}" + (s.Manifest is { } m && m.Device.Length > 0 ? $"  ·  {m.Device}" : "")).ToList());
        if (pick < 0) return;
        var snapshot = snapshots[pick];

        var available = BackupParts.All.Where(p => snapshot.Manifest == null
            || snapshot.Manifest.Parts.Any(x => x.Id == p.Id && x.Ok && x.Files.Count > 0)).ToList();
        var form = new StackPanel { Spacing = 4 };
        var boxes = available.Select(p =>
        {
            var summary = snapshot.Manifest?.Parts.FirstOrDefault(x => x.Id == p.Id)?.Summary;
            var b = Check(p.Title, summary, false);
            form.Children.Add(b);
            return (Part: p, Box: b);
        }).ToList();
        if (settings.Folders.Count > 0)
            form.Children.Add(Small(L.T($"Pliki z folderów pamięci są na serwerze w „{PhoneBackup.FilesFolder}” - skopiuj z panelu te, których potrzebujesz.")));
        if (boxes.Count == 0) form.Children.Add(Dialogs.Text(L.T("W tej kopii nie ma danych do przywrócenia.")));
        int r = await Dialogs.ShowAsync(L.T($"Przywracanie z {snapshot.Created:g}"), form,
            new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(L.T("Dalej"), true) },
            b => b == 1 && !boxes.Any(x => x.Box.IsChecked == true) ? L.T("Wybierz, co przywrócić.") : null);
        if (r != 1) return;
        var chosen = boxes.Where(x => x.Box.IsChecked == true).Select(x => x.Part).ToList();

        string dir;
        using (var cts = new CancellationTokenSource())
        {
            var progress = Dialogs.ShowProgress(L.T("Pobieranie kopii…"), cts);
            try
            {
                dir = await Task.Run(() => PhoneBackup.Download(snapshot, chosen, progress.Report, cts.Token));
            }
            catch (Exception ex)
            {
                progress.Close();
                if (!cts.IsCancellationRequested) await Dialogs.MessageAsync(L.T("Przywracanie"), ex.Message);
                return;
            }
            progress.Close();
        }

        var ctx = new BackupRestoreContext
        {
            Dir = dir,
            Root = settings.Target,
            AppsUri = RemotePath.Combine(settings.Target, PhoneBackup.AppsFolder),
            SnapshotUri = snapshot.Uri,
        };
        var results = new List<string>();
        try
        {
            foreach (var part in chosen)
            {
                if (!await Permissions.RequestAsync(part.RestorePermissions))
                {
                    results.Add($"{part.Title}: " + L.T("brak zgody na uprawnienia"));
                    continue;
                }
                try
                {
                    var summary = await part.RestoreAsync(ctx);
                    results.Add($"{part.Title}: " + (summary ?? L.T("pominięto")));
                }
                catch (Exception ex)
                {
                    results.Add($"{part.Title}: " + L.T($"błąd - {ex.Message}"));
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
        await Dialogs.MessageAsync(L.T("Przywracanie zakończone"), string.Join("\n", results));
    }
}
