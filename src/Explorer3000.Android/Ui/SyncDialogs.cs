using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Android.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Android.Ui;

/// <summary>
/// Okna synchronizacji folderu telefonu z serwerem: nowe zadanie (wybór serwera, połączenie - przy okazji potwierdzenie
/// klucza i zapamiętanie hasła, bez których praca w tle się nie uda), edycja, szczegóły, uruchomienie z postępem.
/// Jedna para: lewa strona = folder w telefonie, prawa = folder na serwerze (jak „źródło → cel” na desktopie).
/// </summary>
public static class SyncDialogs
{
    static readonly SyncMode[] Modes = { SyncMode.Update, SyncMode.Mirror, SyncMode.Merge, SyncMode.TwoWay };

    static string ModeText(SyncMode m) => m switch
    {
        SyncMode.Update => L.T("Kopia na serwer - nic nie jest usuwane"),
        SyncMode.Mirror => L.T("Lustrzana - serwer jak telefon"),
        SyncMode.Merge => L.T("Scalanie - brakujące pliki w obie strony"),
        _ => L.T("Obustronna - zmiany i usunięcia w obie strony"),
    };

    static string ModeHelp(SyncMode m) => m switch
    {
        SyncMode.Update => L.T("Nowe i zmienione pliki z telefonu trafiają na serwer. Nic nie jest usuwane - dobre dla zdjęć."),
        SyncMode.Mirror => L.T("Folder na serwerze staje się kopią folderu z telefonu: plik usunięty w telefonie znika też z serwera (do kosza synchronizacji na serwerze)."),
        SyncMode.Merge => L.T("Obie strony dostają pliki, których im brakuje; przy różnicy wygrywa nowszy. Nic nie jest usuwane."),
        _ => L.T("Zmiany i usunięcia z każdej strony trafiają na drugą. Usunięte i zastąpione pliki trafiają do kosza synchronizacji."),
    };

    /// <summary>Nowe zadanie dla folderu telefonu: wybór serwera, połączenie, okno zadania.</summary>
    public static async Task NewAsync(string folder)
    {
        var servers = PhoneServers.All(App.Hosts);
        if (servers.Count == 0)
        {
            await Dialogs.MessageAsync(L.T("Synchronizuj z serwerem"), L.T("Najpierw dodaj serwer (Ten telefon → Dodaj serwer…)."));
            return;
        }
        int pick = await Dialogs.ChooseAsync(L.T("Synchronizuj z serwerem"),
            servers.Select(c => App.Hosts.Database.Hosts.FirstOrDefault(h => PhoneServers.Of(h).Any(x => x.Connection.Id == c.Id)) is { } h
                && !string.IsNullOrWhiteSpace(h.Name) ? $"{h.Name}  ({PhoneServers.Describe(c)})" : PhoneServers.Describe(c)).ToList());
        if (pick < 0) return;
        var server = servers[pick];

        // Połączenie teraz: klucz serwera, certyfikat i hasło potwierdza się w oknie - w tle nie ma kogo zapytać.
        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(L.T($"Łączenie z {server.Host}…"), cts);
        string start;
        try
        {
            start = await Task.Run(() => Remote.StartUriAsync(server, cts.Token));
        }
        catch (Exception ex)
        {
            progress.Close();
            if (!cts.IsCancellationRequested) await Dialogs.MessageAsync(L.T("Nie udało się połączyć"), ex.Message);
            return;
        }
        progress.Close();

        var job = new SyncJob
        {
            Name = SyncRunner.FolderName(folder),
            Mode = SyncMode.Update,
            Excludes = PhoneSync.DefaultExcludes(),
        };
        job.Pairs.Add(new SyncPair { Left = folder, Right = RemotePath.Combine(start, SyncRunner.FolderName(folder)) });
        job.Schedules.Add(new SyncSchedule { Kind = SyncScheduleKind.Interval, IntervalMinutes = 360 });
        if (await EditAsync(job, isNew: true)) await RunAsync(job);
    }

    /// <summary>Okno zadania (nazwa, folder na serwerze, rodzaj, praca w tle). True - zapisano.</summary>
    public static async Task<bool> EditAsync(SyncJob original, bool isNew = false)
    {
        var job = Copy(original);
        var pair = job.Pairs[0];
        var connection = Remote.ConnectionFor(pair.Right);

        var name = new TextBox { Text = job.Name };
        var remote = new TextBox { Text = RemotePath.ServerPath(pair.Right) };
        var mode = new ComboBox
        {
            ItemsSource = Modes.Select(ModeText).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(Modes, job.Mode)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var help = new TextBlock { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        mode.SelectionChanged += (_, _) => help.Text = ModeHelp(Modes[Math.Max(0, mode.SelectedIndex)]);
        help.Text = ModeHelp(job.Mode);
        var interval = new ComboBox
        {
            ItemsSource = PhoneSync.Intervals.Select(m => m == 0 ? L.T("Tylko ręcznie") : SyncSchedule.IntervalLabel(m)).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(PhoneSync.Intervals, PhoneSync.Interval(job))),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var form = new StackPanel { Spacing = 6 };
        TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Avalonia.Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        form.Children.Add(Caption(L.T("Nazwa")));
        form.Children.Add(name);
        form.Children.Add(Caption(L.T("Folder w telefonie")));
        form.Children.Add(new TextBlock { Text = pair.Left, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(Caption(connection != null ? L.T($"Folder na serwerze ({PhoneServers.Describe(connection)})") : L.T("Folder na serwerze")));
        form.Children.Add(remote);
        form.Children.Add(Caption(L.T("Rodzaj")));
        form.Children.Add(mode);
        form.Children.Add(help);
        form.Children.Add(Caption(L.T("W tle")));
        form.Children.Add(interval);
        form.Children.Add(new TextBlock
        {
            Text = L.T("W tle tylko przez Wi-Fi (sieć bez limitu danych). Termin wybiera Android - może go przesunąć, gdy oszczędza baterię."),
            FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
        });

        string Right() => connection != null ? RemotePath.Format(connection, RemotePath.Normalize((remote.Text ?? "").Trim())) : pair.Right;

        string? Validate(int _)
        {
            if (string.IsNullOrWhiteSpace(name.Text)) return L.T("Podaj nazwę zadania.");
            if (string.IsNullOrWhiteSpace(remote.Text) || RemotePath.Normalize(remote.Text.Trim()) == "/")
                return L.T("Podaj folder na serwerze (nie katalog główny).");
            return SyncRunner.PairsError(new[] { new SyncPair { Left = pair.Left, Right = Right() } }, L.T("Nieprawidłowy folder na serwerze."));
        }

        int r = await Dialogs.ShowAsync(isNew ? L.T("Nowa synchronizacja") : L.T("Synchronizacja"), form,
            new[] { new Dialogs.Choice(L.T("Anuluj")), new Dialogs.Choice(isNew ? L.T("Zapisz i uruchom") : L.T("Zapisz"), true) }, Validate);
        if (r != 1) return false;

        job.Name = name.Text!.Trim();
        job.Mode = Modes[Math.Max(0, mode.SelectedIndex)];
        pair.Right = Right();
        int minutes = PhoneSync.Intervals[Math.Max(0, interval.SelectedIndex)];
        job.Schedules.RemoveAll(s => s.Kind == SyncScheduleKind.Interval);
        if (minutes > 0) job.Schedules.Add(new SyncSchedule { Kind = SyncScheduleKind.Interval, IntervalMinutes = minutes });
        if (PhoneSync.Save(job) is { } error)
            await Dialogs.MessageAsync(L.T("Synchronizacja w tle nie działa"), L.T($"Zadanie zapisane, ale Android nie przyjął harmonogramu: {error}"));
        return true;
    }

    /// <summary>Dotknięcie zadania na liście: szczegóły i czynności.</summary>
    public static async Task DetailsAsync(SyncJob job)
    {
        while (true)
        {
            var pair = job.Pairs.FirstOrDefault() ?? new SyncPair();
            var connection = Remote.ConnectionFor(pair.Right);
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(Dialogs.Text(pair.Left));
            body.Children.Add(Dialogs.Text(SyncRunner.PairArrow(job.Mode) + " " + (connection != null
                ? $"{PhoneServers.Describe(connection)}  {RemotePath.ServerPath(pair.Right)}" : pair.Right)));
            body.Children.Add(new TextBlock { Text = ModeText(job.Mode), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = PhoneSync.StateText(job), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            int r = await Dialogs.ShowAsync(job.Name, body, new[]
            {
                new Dialogs.Choice(L.T("Zamknij")),
                new Dialogs.Choice(L.T("Usuń")),
                new Dialogs.Choice(L.T("Edytuj…")),
                new Dialogs.Choice(L.T("Uruchom teraz"), true),
            });
            switch (r)
            {
                case 1:
                    if (await Dialogs.ConfirmAsync(L.T("Usunąć synchronizację?"),
                            L.T($"„{job.Name}” zniknie z listy i przestanie działać w tle. Pliki w telefonie i na serwerze zostają."), L.T("Usuń")))
                    {
                        PhoneSync.Remove(job);
                        return;
                    }
                    continue;
                case 2:
                    await EditAsync(job);
                    job = PhoneSync.Find(job.Id) ?? job;
                    continue;
                case 3:
                    await RunAsync(job);
                    continue;
                default:
                    return;
            }
        }
    }

    /// <summary>Uruchomienie z oknem postępu i podsumowaniem.</summary>
    public static async Task RunAsync(SyncJob job)
    {
        using var cts = new CancellationTokenSource();
        var progress = Dialogs.ShowProgress(job.Name, cts);
        SyncResult? result;
        try
        {
            result = await Task.Run(() => PhoneSync.Run(job, progress.Report, cts.Token));
        }
        finally
        {
            progress.Close();
        }
        if (result == null)
        {
            await Dialogs.MessageAsync(job.Name, L.T("Ta synchronizacja właśnie trwa (w tle). Spróbuj za chwilę."));
            return;
        }
        FilePane.RaiseFilesChanged();
        var text = result.Summary();
        if (result.Errors.Count > 0)
            text += "\n\n" + string.Join("\n", result.Errors.Take(5)) + (result.Errors.Count > 5 ? "\n…" : "");
        await Dialogs.MessageAsync(result.Ok ? L.T("Synchronizacja zakończona") : L.T("Synchronizacja z błędami"), text);
    }

    static SyncJob Copy(SyncJob j) => new()
    {
        Id = j.Id,
        Name = j.Name,
        Mode = j.Mode,
        Pairs = j.Pairs.Select(p => new SyncPair { Left = p.Left, Right = p.Right, LeftTarget = p.LeftTarget, RightTarget = p.RightTarget }).ToList(),
        Excludes = j.Excludes.ToList(),
        Includes = j.Includes.ToList(),
        Schedules = j.Schedules.Select(s => new SyncSchedule { Kind = s.Kind, Time = s.Time, Day = s.Day, IntervalMinutes = s.IntervalMinutes }).ToList(),
        Group = j.Group,
        IgnoreHourShift = j.IgnoreHourShift,
        Versioning = j.Versioning,
        VersioningFolder = j.VersioningFolder,
        VersionKeepDays = j.VersionKeepDays,
        VersionGfs = j.VersionGfs,
        VersionKeepDaily = j.VersionKeepDaily,
        VersionKeepWeekly = j.VersionKeepWeekly,
        VersionKeepMonthly = j.VersionKeepMonthly,
        VersionMaxMB = j.VersionMaxMB,
        MaxDeletePercent = j.MaxDeletePercent,
        MarkTargets = j.MarkTargets,
        StaleAfterDays = j.StaleAfterDays,
        Verify = j.Verify,
        RunOnTargetMount = j.RunOnTargetMount,
        Before = j.Before, // polecenia przed / po (desktop) - telefon ich nie uruchamia, ale nie gubi
        After = j.After,
        Sensitive = j.Sensitive,
        RcloneTpsLimit = j.RcloneTpsLimit,
        RcloneCheckers = j.RcloneCheckers,
        Kind = j.Kind, // kopie z komputera (btrfs, libvirt, restic) - telefon ich nie uruchamia, ale nie gubi
        Backup = j.Backup,
        SnapshotSource = j.SnapshotSource,
    };
}
