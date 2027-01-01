using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// „Spakuj…” na serwerze. SFTP, FTP i WebDAV nie umieją pakować, więc pliki trafiają na chwilę na ten komputer, tu powstaje
/// archiwum i wraca na serwer, do tego samego folderu. Przerwanie albo błąd niczego nie zostawia: ani na serwerze, ani na dysku.
/// </summary>
public sealed class RemotePack(IReadOnlyList<string> sources, string folder) : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly string _work = Path.Combine(Place, "e3k-" + Guid.NewGuid().ToString("N"));
    Task<RemotePlan>? _plan;

    /// <summary>Folder na tym komputerze, w którym powstaje archiwum: liczy się wolne miejsce na jego dysku.</summary>
    public static string Place => TempFiles.Cache("pakowanie"); // i18n: bez tłumaczenia (nazwa folderu)

    /// <summary>Wolne miejsce na ten folder. Za pierwszym razem jeszcze go nie ma, więc liczy się dysk, na którym powstanie.</summary>
    public static long? FreeSpace() => FreeSpace(Place);

    internal static long? FreeSpace(string place)
    {
        var dir = place;
        while (!Directory.Exists(dir) && Path.GetDirectoryName(dir) is { Length: > 0 } up) dir = up;
        return PackSize.FreeSpace(dir);
    }

    string Files => Path.Combine(_work, "pliki"); // i18n: bez tłumaczenia (nazwa folderu)

    /// <summary>Jedno przejrzenie serwera na całą pracę: okno pokazuje z niego rozmiar, a potem z niego idzie pobieranie.</summary>
    Task<RemotePlan> PlanAsync() => _plan ??= Task.Run(async () =>
    {
        var all = new RemotePlan([], [.. sources], false);
        foreach (var group in Local().GroupBy(l => l.Folder, l => l.Source))
        {
            var plan = await RemoteTransfer.PlanAsync([.. group], group.Key, false, _stop.Token).ConfigureAwait(false);
            all.Steps.AddRange(plan.Steps);
            all.Problems.AddRange(plan.Problems);
        }
        return all;
    });

    /// <summary>
    /// Dokąd trafia każdy zaznaczony element. Drugi o tej samej nazwie (z innego folderu, np. z wyników szukania) ma osobny
    /// folder, a w archiwum nazwę „nazwa (2)”, jak przy pakowaniu z dysku.
    /// </summary>
    List<(string Source, string Folder)> Local()
    {
        var seen = new Dictionary<string, int>(PathUtil.Comparer);
        return sources.Distinct(StringComparer.Ordinal).Select(source =>
        {
            var name = RemotePath.Name(source);
            int nr = seen[name] = seen.GetValueOrDefault(name) + 1;
            return (source, Path.Combine(Files, nr.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }).ToList();
    }

    /// <summary>Ile jest do spakowania. Skrótów nie wylicza: do archiwum idą pliki, do których prowadzą.</summary>
    public async Task<PackCount> CountAsync()
    {
        var (bytes, files) = Size(await PlanAsync().ConfigureAwait(false));
        return new PackCount(files, bytes, 0);
    }

    /// <summary>To samo dla kolejki operacji, która liczy w tle i czeka na wynik.</summary>
    public (long Bytes, int Items) Measure(CancellationToken ct) => Size(PlanAsync().WaitAsync(ct).GetAwaiter().GetResult());

    static (long Bytes, int Items) Size(RemotePlan plan) => (plan.TotalBytes, plan.Steps.Count(s => !s.IsDirectory));

    /// <summary>Czy plik o tej nazwie jest już w tym folderze serwera.</summary>
    public Task<bool> ExistsAsync(string name) => Remote.ExistsAsync(RemotePath.Combine(folder, name), _stop.Token);

    /// <summary>Na czas pracy potrzebne są pobrane pliki i archiwum obok nich, w najgorszym razie równie duże.</summary>
    public static bool MayNotFit(PackCount count, long? free) => free is { } f && count.Bytes * 2 > f;

    /// <summary>Okno „Spakuj”: ile tego jest i co się stanie z plikami po drodze.</summary>
    public static string SizeText(PackCount count, bool counting, long? free)
    {
        var size = counting ? L.T("Liczę rozmiar…") : L.F("Zaznaczono {0} (plików: {1}).", Fmt.Size(count.Bytes), count.Files);
        var text = size + " " + L.T("Program pobierze pliki na ten komputer, spakuje je i wyśle archiwum do tego folderu na serwerze.");
        return MayNotFit(count, free) ? text + " " + L.F("Może zabraknąć miejsca na tym komputerze: wolne {0}.", Fmt.Size(free!.Value)) : text;
    }

    /// <summary>Pobiera, pakuje i wysyła. Zwraca podsumowanie, a do <paramref name="warnings"/> trafia to, czego w archiwum nie ma.</summary>
    /// <param name="name">Nazwa archiwum z rozszerzeniem.</param>
    public async Task<string> RunAsync(string name, Archives.PackFormat format, PackLevel level, string? password,
        IProgress<SyncProgress>? progress, List<string> warnings, CancellationToken ct)
    {
        var plan = await PlanAsync().WaitAsync(ct).ConfigureAwait(false);
        if (await Remote.ExistsAsync(RemotePath.Combine(folder, name), ct).ConfigureAwait(false)) throw Taken(name);
        var size = new PackCount(0, plan.TotalBytes, 0);
        if (FreeSpace() is { } free && MayNotFit(size, free))
            throw new IOException(L.F("Na tym komputerze brakuje miejsca na pliki z serwera: potrzeba do {0}, a wolne jest {1}. Zwolnij miejsce albo spakuj mniej plików naraz.", Fmt.Size(plan.TotalBytes * 2), Fmt.Size(free)));
        try
        {
            CreatePrivate(_work);
            var targets = Local();
            foreach (var place in targets.Select(t => t.Folder).Distinct()) Directory.CreateDirectory(place);

            var download = new Stage(progress, n => L.F("Etap 1 z 3, pobieram z serwera: {0}", n));
            var got = await RemoteTransfer.ExecuteAsync(plan, overwrite: false, download, null, ct).ConfigureAwait(false);
            download.End();
            if (got.Cancelled) throw new OperationCanceledException();
            // Pojedynczy nieczytelny plik nie zatrzymuje reszty, jak przy pakowaniu z dysku. Zerwane połączenie tak.
            if (got.Stopped || got.Done == 0 && got.Errors.Count > 0) throw new IOException(string.Join("\n", got.Errors.Take(5)));
            warnings.AddRange(got.Errors);
            RestoreModes(plan);

            var pack = new Stage(progress, n => L.F("Etap 2 z 3, pakuję: {0}", n));
            var archive = Path.Combine(_work, name);
            // Czego nie udało się pobrać, tego na dysku nie ma.
            var local = targets.Select(t => Path.Combine(t.Folder, RemotePath.Name(t.Source))).Where(FsEntry.Exists).ToList();
            var left = await Archives.PackAsync(local, archive, format, pack, ct, level: level, password: password).ConfigureAwait(false);
            pack.End();
            warnings.AddRange(left.Select(w => w.Replace(Files + Path.DirectorySeparatorChar, "")));
            var summary = PackSize.Done(archive, plan.TotalBytes);

            var upload = new Stage(progress, n => L.F("Etap 3 z 3, wysyłam na serwer: {0}", n));
            var back = await RemoteTransfer.PlanAsync([archive], folder, false, ct).ConfigureAwait(false);
            if (back.Conflicts > 0) throw Taken(name);
            var sent = await RemoteTransfer.ExecuteAsync(back, overwrite: false, upload, null, ct).ConfigureAwait(false);
            upload.End();
            if (sent.Cancelled) throw new OperationCanceledException();
            if (sent.Errors.Count > 0) throw new IOException(string.Join("\n", sent.Errors));
            return summary;
        }
        finally { Clean(); }
    }

    static IOException Taken(string name) => new(L.F("Plik {0} już jest na serwerze w tym folderze. Spakuj jeszcze raz i wpisz inną nazwę.", name));

    /// <summary>Pliki z serwera mogą być prywatne: na czas pakowania widzi je tylko właściciel.</summary>
    static void CreatePrivate(string dir)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
        else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Prawa i daty folderów z serwera: archiwum ma je zapisać takie, jakie były (np. skrypt dalej daje się uruchomić).</summary>
    static void RestoreModes(RemotePlan plan)
    {
        foreach (var s in Enumerable.Reverse(plan.Steps)) // od środka: zmiana w folderze zmienia jego datę
        {
            try
            {
                if (!FsEntry.Exists(s.Target)) continue;
                if (!OperatingSystem.IsWindows() && s.Mode > 0)
                {
                    var own = s.IsDirectory ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    File.SetUnixFileMode(s.Target, (UnixFileMode)(s.Mode & 0x1FF) | own);
                }
                if (s.IsDirectory) Directory.SetLastWriteTime(s.Target, s.Modified);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { } // bez nich archiwum też jest pełne
        }
    }

    void Clean()
    {
        try { if (Directory.Exists(_work)) TreeDelete.DeleteForced(_work); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // resztę sprząta TempFiles.CleanUp
    }

    public void Dispose()
    {
        _stop.Cancel();
        Clean();
    }

    /// <summary>Postęp jednego etapu. Spóźnione zgłoszenia poprzedniego nie cofają paska następnego.</summary>
    sealed class Stage(IProgress<SyncProgress>? to, Func<string, string> text) : IProgress<(long Bytes, long Total, string Name)>, IProgress<SyncProgress>
    {
        volatile bool _ended;

        public void End() => _ended = true;

        public void Report((long Bytes, long Total, string Name) p)
        {
            if (!_ended) to?.Report(new SyncProgress(p.Bytes, p.Total, 0, 0, text(p.Name)));
        }

        public void Report(SyncProgress p)
        {
            if (!_ended) to?.Report(new SyncProgress(p.BytesDone, p.BytesTotal, 0, 0, text(Path.GetFileName(p.Current))));
        }
    }
}
