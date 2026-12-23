using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace Explorer3000.Services;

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
        public System.Windows.Threading.DispatcherTimer? Debounce;
    }

    static readonly Dictionary<string, Session> Sessions = new(StringComparer.OrdinalIgnoreCase);

    public static string TempRoot => Path.Combine(Path.GetTempPath(), "Explorer3000", "zdalne");

    static string LocalFor(string uri)
    {
        // Osobny podfolder na każdy folder zdalny: ta sama nazwa z dwóch serwerów się nie zderzy.
        var parent = RemotePath.Parent(uri) ?? uri;
        var local = Path.Combine(TempRoot, Hash(parent), RemotePath.LocalName(uri));
        // Inny plik pod tą samą ścieżką kopii (na Windows „a.txt” i „A.txt” to jedno): osobny folder, żeby zmiany
        // nie poszły do tamtego pliku na serwerze.
        return Sessions.TryGetValue(local, out var s) && s.Uri != uri ? Path.Combine(TempRoot, Hash(uri), RemotePath.LocalName(uri)) : local;
    }

    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();

    static bool Modified(Session s)
    {
        try
        {
            var fi = new FileInfo(s.Local);
            return fi.Exists && (fi.LastWriteTimeUtc != s.SyncedWrite || fi.Length != s.SyncedLength);
        }
        catch
        {
            return false;
        }
    }

    public static async Task OpenAsync(string uri)
    {
        if (await DownloadAsync(uri) is not { } local) return;
        try
        {
            Process.Start(new ProcessStartInfo(local) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(local)! });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można otworzyć pliku:\n{ex.Message}"));
        }
    }

    /// <summary>
    /// Kopia pliku z serwera w folderze tymczasowym (z pytaniem przy dużym pliku) albo null, gdy przerwano lub się nie udało.
    /// Kopia z niewysłanymi zmianami zostaje, nie jest nadpisywana.
    /// </summary>
    public static async Task<string?> DownloadAsync(string uri)
    {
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
            if (total > 0 && RemoteOpenGuard.NotEnoughSpace(TempRoot, name, total) is { } noSpace)
            {
                App.Ops.Warn(noSpace);
                return null;
            }
            if (total >= RemoteOpenGuard.AskAbove && MessageBox.Show(Application.Current.MainWindow, RemoteOpenGuard.Question(TempRoot, name, total),
                    L.T("Otwieranie pliku z serwera"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return null;
            // Karta z „Przerwij” tylko przy dłuższym pobieraniu (małe pliki otwierają się bez niej).
            using var card = App.Ops.StartProgress(L.T($"Pobieranie {name} do folderu tymczasowego"), delayMs: 700);
            try
            {
                App.Ops.Status(L.T($"Pobieranie {name} do {Path.GetDirectoryName(local)}…"));
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                var progress = new Progress<ulong>(n => card.Report(total > 0 ? L.T($"{Fmt.Size((long)n)} z {Fmt.Size(total)}") : Fmt.Size((long)n),
                    total > 0 ? (double)n / total : null));
                await using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    await Remote.DownloadAsync(uri, fs, progress, card.Token);
                RemoteStamp.ReplaceCopy(session?.Watcher, part, local);
                var fi = new FileInfo(local);
                if (session == null)
                {
                    session = new Session { Uri = uri, Local = local, Watcher = Watch(local) };
                    Sessions[local] = session;
                }
                session.SyncedWrite = fi.LastWriteTimeUtc;
                session.SyncedLength = fi.Length;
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
                App.Ops.Warn(L.T($"Nie udało się pobrać pliku:\n{ex.Message}"));
                return null;
            }
            finally
            {
                // Przerwane albo nieudane pobieranie nie zostawia połowy pliku.
                try { if (File.Exists(part)) File.Delete(part); } catch { }
            }
        }
        return local;
    }

    static FileSystemWatcher Watch(string local)
    {
        // Edytory zapisują różnie: wprost, przez plik tymczasowy i zmianę nazwy, albo usuwając i tworząc od nowa.
        var w = new FileSystemWatcher(Path.GetDirectoryName(local)!, Path.GetFileName(local))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        void Changed(object? _, FileSystemEventArgs __) => Application.Current?.Dispatcher.InvokeAsync(() => Schedule(local));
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
            s.Debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            s.Debounce.Tick += (_, _) =>
            {
                s.Debounce.Stop();
                _ = AskUpload(s);
            };
        }
        s.Debounce.Stop();
        s.Debounce.Start();
    }

    static async Task AskUpload(Session s)
    {
        if (s.Asking || !Modified(s)) return;
        var state = State(s.Local);
        if (state == s.Declined) return;
        s.Asking = true;
        try
        {
            var (name, where, copy) = (PathUtil.Printable(Path.GetFileName(s.Local)), PathUtil.Printable(s.Uri), PathUtil.Printable(s.Local));
            var text = L.T($"Plik {name} otwarty z serwera został zmieniony.\n\nWysłać go z powrotem?\n{where}");
            var answer = AskOnTop(text);
            if (answer == MessageBoxResult.Yes && await RemoteStamp.ChangedAsync(s.Uri, s.Server))
                answer = AskOnTop(L.T($"Plik {name} zmienił się na serwerze od czasu pobrania.\n\nZastąpić go Twoją wersją? Zmiany z serwera przepadną.\n{where}\n\nKopia z Twoimi zmianami: {copy}"), MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                s.Declined = state;
                return;
            }
            var fi = new FileInfo(s.Local);
            var write = fi.LastWriteTimeUtc;
            var length = fi.Length;
            App.Ops.Status(L.T($"Wysyłanie {fi.Name}…"));
            using var busy = App.Ops.Busy(); // zamknięcie programu w trakcie wysyłania pyta
            await using (var fs = new FileStream(s.Local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                await Remote.UploadAsync(fs, s.Uri, overwrite: true, null);
            s.SyncedWrite = write;
            s.SyncedLength = length;
            try { s.Server = RemoteStamp.Of(await Remote.StatAsync(s.Uri)); }
            catch { s.Server = null; }
            App.Ops.Status(L.T($"Wysłano {fi.Name} na serwer"));
        }
        catch (Exception ex)
        {
            App.Ops.Status("");
            App.Ops.Warn(L.T($"Nie udało się wysłać pliku na serwer:\n{ex.Message}\n\nKopia z Twoimi zmianami: {s.Local}"));
        }
        finally
        {
            s.Asking = false;
        }
        // Zmiany zapisane w trakcie pytania: zapytaj jeszcze raz.
        if (Modified(s) && State(s.Local) != s.Declined) Schedule(s.Local);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>
    /// Pytanie widoczne nad edytorem, w którym zapisano plik (aplikacja jest wtedy w tle): niewidoczny właściciel
    /// „zawsze na wierzchu” na środku ekranu, którego okno pytania dziedziczy.
    /// </summary>
    static MessageBoxResult AskOnTop(string text, MessageBoxResult byDefault = MessageBoxResult.Yes)
    {
        var host = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            Width = 1,
            Height = 1,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowActivated = true,
        };
        try
        {
            host.Show();
            var handle = new System.Windows.Interop.WindowInteropHelper(host).Handle;
            SetForegroundWindow(handle);
            host.Activate();
            return MessageBox.Show(host, text, L.T("Plik z serwera"), MessageBoxButton.YesNo, MessageBoxImage.Question, byDefault);
        }
        finally
        {
            host.Close();
        }
    }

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
}
