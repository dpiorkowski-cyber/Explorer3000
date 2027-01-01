using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Otwieranie plików z serwera: kopia w folderze tymczasowym, otwarta zwykłym programem. Po zapisaniu zmian
/// w kopii aplikacja pyta, czy wysłać plik z powrotem na serwer (nic nie wysyła sama).
/// </summary>
public static class RemoteFiles
{
    sealed class Session
    {
        public required string Uri;
        public required string Local;
        public required FileSystemWatcher Watcher;
        public DateTime SyncedWrite; // czas zapisu kopii po pobraniu albo ostatnim wysłaniu
        public long SyncedLength;
        public RemoteStamp? Server; // plik na serwerze w chwili pobrania albo ostatniego wysłania
        public (DateTime, long) Declined; // stan kopii, dla którego odpowiedziano „Nie” - nie pytaj znowu o to samo
        public bool Asking;
        public DispatcherTimer? Debounce;
    }

    static readonly Dictionary<string, Session> Sessions = new(StringComparer.Ordinal);

    static string LocalFor(string uri) =>
        Sessions.Values.FirstOrDefault(s => s.Uri == uri)?.Local ?? RemoteCopies.PlaceFor(uri, Sessions.ContainsKey);

    static (DateTime, long) State(string local)
    {
        try
        {
            var fi = new FileInfo(local);
            return fi.Exists ? (fi.LastWriteTimeUtc, fi.Length) : default;
        }
        catch
        {
            return default;
        }
    }

    static bool Modified(Session s)
    {
        var (write, length) = State(s.Local);
        return write != default && (write != s.SyncedWrite || length != s.SyncedLength);
    }

    public static async Task OpenAsync(string uri)
    {
        if (await DownloadAsync(uri) is not { } local) return;
        await OpenWith.OpenAsync(local);
    }

    /// <summary>
    /// Kopia pliku z serwera w folderze tymczasowym (z pytaniem przy dużym pliku) albo null, gdy przerwano lub się nie udało.
    /// Kopia z niewysłanymi zmianami zostaje, nie jest nadpisywana.
    /// </summary>
    public static async Task<string?> DownloadAsync(string uri)
    {
        var unsent = RemoteCopies.Unsent(uri, Sessions.ContainsKey);
        var local = LocalFor(uri);
        Sessions.TryGetValue(local, out var session);
        // Kopia z niewysłanymi zmianami: otwórz ją, nie nadpisuj świeżo pobraną.
        if (session == null || !Modified(session))
        {
            var name = RemotePath.Name(uri);
            var part = Path.Combine(Path.GetDirectoryName(local)!, ".e3k-" + Guid.NewGuid().ToString("N")[..8] + ".e3k-part"); // obok; nie wydłuża nazwy
            // Rozmiar przed pobraniem: duży plik dopiero po pytaniu (i gdy na dysku jest miejsce).
            RemoteEntry? entry = null;
            try { entry = await Remote.StatAsync(uri); } catch { }
            long total = entry?.Length ?? 0;
            if (total > 0 && RemoteOpenGuard.NotEnoughSpace(RemoteCopies.Root, name, total) is { } noSpace)
            {
                App.Ops.Warn(noSpace);
                return null;
            }
            if (total >= RemoteOpenGuard.AskAbove && !await Dialogs.Confirm(App.Ops.Owner, L.T("Otwieranie pliku z serwera"),
                    RemoteOpenGuard.Question(RemoteCopies.Root, name, total), L.T("Pobierz i otwórz"), L.T("Anuluj")))
                return null;
            // Karta z „Przerwij” tylko przy dłuższym pobieraniu (małe pliki otwierają się bez niej).
            string? failure = null;
            using var card = App.Ops.StartProgress(L.T($"Pobieranie {name} do folderu tymczasowego"), delayMs: 700);
            try
            {
                var dir = Path.GetDirectoryName(local)!;
                App.Ops.Status(L.T($"Pobieranie {name} do {dir}…"));
                // Kopie z serwera tylko dla właściciela (zapasowe miejsce, /tmp, jest wspólne). Folder założony przez kogoś innego: błąd,
                // zamiast zostawić mu pliki do czytania i podmieniania.
                const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                if (!OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(RemoteCopies.Root, owner);
                    File.SetUnixFileMode(RemoteCopies.Root, owner);
                }
                Directory.CreateDirectory(dir);
                var progress = new Progress<ulong>(n => card.Report(total > 0 ? L.T($"{Fmt.Size((long)n)} z {Fmt.Size(total)}") : Fmt.Size((long)n),
                    total > 0 ? (double)n / total : null));
                await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    await Remote.DownloadAsync(uri, fs, progress, card.Token);
                RemoteStamp.ReplaceCopy(session?.Watcher, part, local);
                if (session == null)
                {
                    session = new Session { Uri = uri, Local = local, Watcher = Watch(local) };
                    Sessions[local] = session;
                }
                (session.SyncedWrite, session.SyncedLength) = State(local);
                RemoteCopies.NoteSynced(local, session.SyncedWrite, session.SyncedLength);
                session.Server = RemoteStamp.Of(entry);
                session.Watcher.EnableRaisingEvents = true;
                App.Ops.Status("");
            }
            catch (OperationCanceledException)
            {
                App.Ops.Status(card.Token.IsCancellationRequested ? L.T($"Przerwano pobieranie {name}") : "");
                return null;
            }
            catch (Exception ex)
            {
                App.Ops.Status("");
                failure = ex.Message;
            }
            finally
            {
                // Przerwane albo nieudane pobieranie nie zostawia połowy pliku.
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
            if (failure != null)
            {
                card.Dispose();
                return await Dialogs.Retry(App.Ops.Owner, L.T("Plik z serwera"), L.T($"Nie udało się pobrać pliku {PathUtil.Printable(name)}:\n{failure}")) ? await DownloadAsync(uri) : null;
            }
        }
        // Po ponownym uruchomieniu programu: tamta kopia zostaje, a tu otwiera się świeża z serwera.
        if (unsent != null)
            App.Ops.Warn(L.T($"Poprzednia kopia tego pliku ma zmiany, których nie wysłano na serwer. Zostaje tutaj:\n{PathUtil.Printable(unsent)}\n\nTeraz otwieram plik taki, jaki jest na serwerze."));
        return local;
    }

    static FileSystemWatcher Watch(string local)
    {
        // Edytory zapisują różnie: wprost, przez plik tymczasowy i zmianę nazwy, albo usuwając i tworząc od nowa.
        var w = new FileSystemWatcher(Path.GetDirectoryName(local)!, Path.GetFileName(local))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        void Changed(object? _, FileSystemEventArgs __) => Dispatcher.UIThread.Post(() => Schedule(local));
        w.Changed += Changed;
        w.Created += Changed;
        w.Renamed += (s, e) => Changed(s, e);
        return w;
    }

    static void Schedule(string local)
    {
        if (!Sessions.TryGetValue(local, out var s)) return;
        if (s.Debounce == null)
        {
            s.Debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            s.Debounce.Tick += (_, _) =>
            {
                s.Debounce.Stop();
                _ = AskUpload(s);
            };
        }
        s.Debounce.Stop();
        s.Debounce.Start();
    }

    /// <summary>Pytanie nad edytorem, w którym zapisano plik (aplikacja jest wtedy w tle).</summary>
    static async Task<bool> AskOnTop(string text, string confirm, bool risky = false)
    {
        var w = new DialogWindow(L.T("Plik z serwera"), 480) { Topmost = true, WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen };
        w.Body.Children.Add(new Avalonia.Controls.TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        bool yes = false;
        // Pytanie wyskakuje nad edytorem, w którym ktoś pisze: przy zastąpieniu cudzych zmian Enter znaczy „Nie wysyłaj”.
        w.AddButton(confirm, () => { yes = true; w.Close(true); }, primary: !risky);
        w.AddButton(L.T("Nie wysyłaj"), () => w.Close(false), primary: risky);
        w.Opened += (_, _) => w.Activate();
        await w.ShowOverAsync(App.Ops.Owner);
        return yes;
    }

    static async Task AskUpload(Session s)
    {
        if (s.Asking || !Modified(s)) return;
        var state = State(s.Local);
        if (state == s.Declined) return;
        s.Asking = true;
        string? failure = null;
        try
        {
            var name = PathUtil.Printable(Path.GetFileName(s.Local));
            var (where, copy) = (PathUtil.Printable(s.Uri), PathUtil.Printable(s.Local)); // do pytań
            if (!await AskOnTop(L.T($"Plik {name} otwarty z serwera został zmieniony.\n\nWysłać go z powrotem?\n{where}"), L.T("Wyślij"))
                || await RemoteStamp.ChangedAsync(s.Uri, s.Server)
                   && !await AskOnTop(L.T($"Plik {name} zmienił się na serwerze od czasu pobrania.\n\nZastąpić go Twoją wersją? Zmiany z serwera przepadną.\n{where}\n\nKopia z Twoimi zmianami: {copy}"), L.T("Zastąp"), risky: true))
            {
                s.Declined = state;
                return;
            }
            App.Ops.Status(L.T($"Wysyłanie {name}…"));
            using var busy = App.Ops.Busy(); // zamknięcie programu w trakcie wysyłania pyta
            await using (var fs = new FileStream(s.Local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                await Remote.UploadAsync(fs, s.Uri, overwrite: true, null);
            (s.SyncedWrite, s.SyncedLength) = state;
            RemoteCopies.NoteSynced(s.Local, s.SyncedWrite, s.SyncedLength);
            try { s.Server = RemoteStamp.Of(await Remote.StatAsync(s.Uri)); }
            catch { s.Server = null; }
            App.Ops.Status(L.T($"Wysłano {name} na serwer"));
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            failure = ex.Message;
        }
        finally
        {
            s.Asking = false;
        }
        if (failure != null)
        {
            if (await Dialogs.Retry(App.Ops.Owner, L.T("Plik z serwera"), L.T($"Nie udało się wysłać pliku na serwer:\n{failure}\n\nKopia z Twoimi zmianami zostaje na dysku: {PathUtil.Printable(s.Local)}"))) await AskUpload(s);
            return;
        }
        // Zmiany zapisane w trakcie pytania: zapytaj jeszcze raz.
        if (Modified(s) && State(s.Local) != s.Declined) Schedule(s.Local);
    }
}
