namespace Explorer3000.Services;

/// <summary>Jeden plik albo folder do skopiowania (ścieżki lokalne albo adresy sftp://).</summary>
public sealed record RemoteStep(string Source, string Target, bool IsDirectory, long Length, DateTime Modified, bool Exists)
{
    /// <summary>Który wybrany element (z <see cref="RemotePlan.TopSources"/>) obejmuje ten krok.</summary>
    public string Top { get; init; } = "";

    /// <summary>Plik z dysku: rozmiar i czasy przy planowaniu (zmiana z zachowaną datą też jest zmianą).</summary>
    public FileStamp? Stamp { get; init; }

    /// <summary>Prawa pliku na serwerze (tylko SFTP); 0 = nie wiadomo.</summary>
    public int Mode { get; init; }
}

public sealed record RemotePlan(List<RemoteStep> Steps, List<string> TopSources, bool IsMove)
{
    /// <summary>
    /// Czego w planie nie ma, choć jest w źródle (nieczytelny folder, dowiązanie do folderu): zgłaszane jako błąd,
    /// a przy przenoszeniu wybrany element zostaje na miejscu.
    /// </summary>
    public List<(string Top, string Message)> Problems { get; init; } = new();
    public int Conflicts => Steps.Count(s => s.Exists && !s.IsDirectory);
    public long TotalBytes => Steps.Where(s => !s.IsDirectory).Sum(s => s.Length);
}

/// <param name="Cancelled">Przerwane przez użytkownika: Done mówi, ile plików zdążyło się skopiować.</param>
/// <param name="Incomplete">Istniejące pliki, których zastępowanie przerwano - mogą być niekompletne.</param>
/// <param name="SourcesKept">Przeniesienie przerwane: oryginały zostały na miejscu.</param>
public sealed record RemoteResult(int Done, int Skipped, List<string> Errors, bool Cancelled = false, List<string>? Incomplete = null, bool SourcesKept = false)
{
    public int Files { get; init; }

    /// <summary>Błąd za błędem (np. zerwane połączenie): reszty pozycji nawet nie próbowano.</summary>
    public bool Stopped { get; init; }

    /// <summary>Zaznaczone pozycje, z których coś dotarło (jak liczy kopiowanie na dysku), do podsumowania po udanej operacji.</summary>
    public int Items { get; init; }
}

/// <summary>
/// Kopiowanie i przenoszenie z udziałem serwera: lokalnie → serwer (wysyłanie), serwer → lokalnie (pobieranie),
/// serwer → serwer (w obrębie jednego połączenia przeniesienie to zmiana nazwy, inaczej przez plik tymczasowy).
/// Data modyfikacji jest zachowywana. Przy przenoszeniu źródło znika dopiero po udanym skopiowaniu całości
/// i po sprawdzeniu, że od planowania nic w nim nie przybyło, a w celu jest każdy plik w pełnym rozmiarze.
/// </summary>
public static class RemoteTransfer
{
    public static bool Involves(IEnumerable<string> sources, string targetDir) =>
        RemotePath.IsRemote(targetDir) || sources.Any(RemotePath.IsRemote);

    const int MaxErrorsInRow = 5;

    static bool Within(string source, string dir) =>
        source.Length > dir.Length && source.StartsWith(dir, StringComparison.Ordinal) && source[dir.Length] is '/' or '\\';

    /// <summary>
    /// Koniec całej operacji: przycisk „Anuluj” albo anulowane logowanie (pytanie o hasło, klucz, certyfikat) -
    /// bez tego to samo pytanie wracałoby przy każdym następnym pliku.
    /// </summary>
    static bool Stops(OperationCanceledException ex, CancellationToken ct) => ct.IsCancellationRequested || ex is RemoteCancelledException;

    static string NameOf(string path) => RemotePath.IsRemote(path) ? RemotePath.Name(path) : Path.GetFileName(path.TrimEnd('\\', '/'));
    static string Join(string dir, string name) => RemotePath.IsRemote(dir) ? RemotePath.Combine(dir, name) : Path.Combine(dir, name);

    static string UnsafeName(string nameOrUri) =>
        L.T($"„{(RemotePath.IsRemote(nameOrUri) ? RemotePath.Name(nameOrUri) : nameOrUri)}”: tej nazwy z serwera nie można zapisać na dysku - pominięto");

    static async Task<bool> ExistsAsync(string path, CancellationToken ct) =>
        RemotePath.IsRemote(path) ? await Remote.ExistsAsync(path, ct).ConfigureAwait(false) : File.Exists(path) || Directory.Exists(path);

    public static async Task<RemotePlan> PlanAsync(IReadOnlyList<string> sources, string targetDir, bool isMove, CancellationToken ct)
    {
        var steps = new List<RemoteStep>();
        var problems = new List<(string Top, string Message)>();
        foreach (var src in sources)
        {
            if (RemotePath.IsRemote(src) && !RemotePath.IsRemote(targetDir) && !RemotePath.IsSafeLocalName(NameOf(src)))
            {
                problems.Add((src, UnsafeName(src)));
                continue;
            }
            var target = Join(targetDir, NameOf(src));
            if (SameOrInside(target, src)) throw new InvalidOperationException(L.T($"Nie można skopiować „{NameOf(src)}” do niego samego."));
            // Przeniesienie nie zabiera podłączonych dysków (sshfs, NAS, pendrive), tak samo jak między dyskami: usunąć ich i tak nie wolno.
            HashSet<string>? disks = null;
            if (isMove && !RemotePath.IsRemote(src))
            {
                if (MountedDisks.IsMountPoint(src))
                {
                    problems.Add((src, $"{NameOf(src)}: {new MountedInsideException(src).Message}"));
                    continue;
                }
                disks = (await Task.Run(() => MountedDisks.Inside(src, ct), ct).ConfigureAwait(false)).Select(p => p.Path).ToHashSet(PathUtil.Comparer);
            }
            await AddAsync(src, null, target, src, steps, problems, ct, disks).ConfigureAwait(false);
        }
        // Nic do skopiowania, a jest powód: pokazujemy go, zamiast „Nic do zrobienia”.
        if (steps.Count == 0 && problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems.Take(10).Select(p => p.Message)));
        return new RemotePlan(steps, sources.ToList(), isMove) { Problems = problems };
    }

    static bool SameOrInside(string target, string src)
    {
        if (RemotePath.IsRemote(target) != RemotePath.IsRemote(src)) return false;
        if (!RemotePath.IsRemote(src)) return FsEntry.IsSameOrInside(target, src);
        var a = target.TrimEnd('/');
        var b = src.TrimEnd('/');
        return a.Equals(b, StringComparison.Ordinal) || a.StartsWith(b + "/", StringComparison.Ordinal);
    }

    /// <param name="entry">Wpis z listy folderu nadrzędnego (bez osobnego pytania serwera o każdy plik).</param>
    /// <param name="target">Null = samo przeglądanie źródła (sprawdzenie przed usunięciem), bez pytań o cel.</param>
    /// <param name="disks">Dyski podłączone w środku źródła: pominięte, zostają na miejscu.</param>
    static async Task AddAsync(string src, RemoteEntry? entry, string? target, string top, List<RemoteStep> steps,
        List<(string Top, string Message)> problems, CancellationToken ct, IReadOnlySet<string>? disks = null)
    {
        if (disks?.Contains(src) == true)
        {
            problems.Add((top, L.T($"„{NameOf(src)}”: to podłączony dysk, więc jego zawartości nie przeniesiono i zostaje na miejscu")));
            return;
        }
        ct.ThrowIfCancellationRequested();
        bool exists = target != null && await ExistsAsync(target, ct).ConfigureAwait(false);
        void Add(bool dir, long length, DateTime modified, FileStamp? stamp = null, int mode = 0) =>
            steps.Add(new RemoteStep(src, target ?? "", dir, length, modified, exists) { Top = top, Stamp = stamp, Mode = mode });
        // Dowiązanie wybrane wprost kopiujemy jak to, na co wskazuje; do dowiązań do folderów w środku nie wchodzimy (pętle).
        void LinkSkipped() => problems.Add((top, L.T($"„{NameOf(src)}”: dowiązanie do folderu - jego zawartości nie skopiowano")));
        if (RemotePath.IsRemote(src))
        {
            var e = entry ?? await Remote.StatAsync(src, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma już na serwerze: {src}"));
            Add(e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.Modified, mode: e.IsLink ? 0 : e.Mode); // prawa dowiązania nic nie mówią o pliku
            if (!e.IsDirectory) return;
            if (e.IsLink && src != top)
            {
                LinkSkipped();
                return;
            }
            foreach (var child in await Remote.ListAsync(src, ct).ConfigureAwait(false))
            {
                // Nazwa z serwera (złośliwego albo z systemu z innymi zasadami) nie może wyprowadzić poza folder docelowy.
                if (target != null && !RemotePath.IsRemote(target) && !RemotePath.IsSafeLocalName(child.Name))
                {
                    problems.Add((top, UnsafeName(child.Name)));
                    continue;
                }
                await AddAsync(RemotePath.Combine(src, child.Name), child, target == null ? null : Join(target, child.Name), top, steps, problems, ct).ConfigureAwait(false);
            }
        }
        else if (WinNames.Misread(src)) problems.Add((top, WinNames.Refusal(src)));
        else if (Directory.Exists(src))
        {
            var info = new DirectoryInfo(src);
            Add(true, 0, FileDate.Local(info));
            // LinkTarget, nie atrybut ReparsePoint: pliki i foldery „w chmurze” na Windows też go mają.
            if (info.LinkTarget != null && src != top)
            {
                // Stare skróty systemowe Windows („Moja muzyka” w Dokumentach) nie mają własnej zawartości.
                if (!(OperatingSystem.IsWindows() && (info.Attributes & FileAttributes.System) != 0)) LinkSkipped();
                return;
            }
            List<FileSystemInfo> children;
            try
            {
                children = info.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 }).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                problems.Add((top, L.T($"„{NameOf(src)}”: nie można odczytać folderu: {ex.Message}")));
                return;
            }
            foreach (var child in children)
                await AddAsync(child.FullName, null, target == null ? null : Join(target, child.Name), top, steps, problems, ct, disks).ConfigureAwait(false);
        }
        else if (File.Exists(src))
        {
            // Potok, gniazdo, urządzenie: otwarcie potoku do czytania czeka bez końca na drugą stronę.
            if (UnixNative.Supported && UnixNative.Stat(src, follow: true, out var st) && st.IsSpecial)
            {
                problems.Add((top, FileCopy.SpecialFileText(src)));
                return;
            }
            var info = new FileInfo(src);
            // Dowiązanie do pliku: kopiujemy zawartość, więc rozmiar i data są z celu, nie z samego dowiązania.
            if (info.LinkTarget != null && info.ResolveLinkTarget(true) is FileInfo { Exists: true } real) info = real;
            Add(false, info.Length, FileDate.Local(info), FileStamp.Of(info.FullName));
        }
        else
        {
            throw new FileNotFoundException(L.T($"Nie ma już: {src}"));
        }
    }

    /// <summary>
    /// Przed usunięciem źródła: od planowania nic w nim nie przybyło ani się nie zmieniło, a każdy plik i folder jest
    /// w celu pod swoją nazwą i w pełnym rozmiarze. Zwraca opis pierwszej niezgodności; null = źródło można usunąć.
    /// </summary>
    /// <param name="listings">Listy folderów docelowych (jedna na folder).</param>
    /// <param name="doubled">Cele, pod które trafiło więcej niż jedno źródło (ta sama nazwa albo tylko inne litery).</param>
    static async Task<string?> WhyKeepSourceAsync(List<RemoteStep> planned, string top, Dictionary<string, List<(string Name, bool Dir, long Length)>> listings,
        HashSet<string> doubled, CancellationToken ct)
    {
        if (await WhySourceDiffersAsync(planned, top, ct).ConfigureAwait(false) is { } changed) return changed;

        foreach (var s in planned)
        {
            var found = await FindAsync(s.Target, listings, ct).ConfigureAwait(false);
            if (found is not { } f || f.Dir != s.IsDirectory || !s.IsDirectory && f.Length != s.Length)
                return L.T($"w celu nie ma całego pliku „{NameOf(s.Target)}”");
            if (!s.IsDirectory && doubled.Contains(s.Target))
                return L.T($"dwa różne pliki trafiły pod tę samą nazwę „{NameOf(s.Target)}”");
        }
        return null;
    }

    /// <summary>Czy w źródle coś przybyło albo zmieniło się od planowania; null = nie.</summary>
    static async Task<string?> WhySourceDiffersAsync(List<RemoteStep> planned, string top, CancellationToken ct)
    {
        var bySource = new Dictionary<string, RemoteStep>(StringComparer.Ordinal);
        foreach (var s in planned) bySource.TryAdd(s.Source, s);

        var now = new List<RemoteStep>();
        var problems = new List<(string Top, string Message)>();
        await AddAsync(top, null, null, top, now, problems, ct).ConfigureAwait(false);
        if (problems.Count > 0) return problems[0].Message;
        foreach (var n in now)
            if (!bySource.TryGetValue(n.Source, out var p) || p.IsDirectory != n.IsDirectory
                || !n.IsDirectory && (p.Length != n.Length || p.Modified != n.Modified || p.Stamp is { } before && n.Stamp is { } after && !before.Unchanged(after)))
                return L.T($"„{NameOf(n.Source)}” zmienił się albo pojawił w źródle w trakcie przenoszenia");
        return null;
    }

    /// <summary>
    /// Czy folder na dysku i folder na serwerze to jedno i to samo (dysk podłączony z tego serwera: WebDAV, sshfs, udział):
    /// plik-próbka utworzony na serwerze jest widoczny na dysku. Null: nie da się sprawdzić (nie można tam nic utworzyć).
    /// </summary>
    static async Task<bool?> SameFolderAsync(string localDir, string remoteDir, CancellationToken ct)
    {
        var name = ".e3k-probe-" + Guid.NewGuid().ToString("N")[..12];
        var probe = RemotePath.Combine(remoteDir, name);
        try
        {
            await Remote.UploadAsync(new MemoryStream(), probe, overwrite: false, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
        try
        {
            return File.Exists(Path.Combine(localDir, name));
        }
        finally
        {
            try { await Remote.DeleteAsync(probe, CancellationToken.None).ConfigureAwait(false); }
            catch { } // pusta próbka zostaje; odpowiedzi to nie zmienia
        }
    }

    /// <summary>Wpis pod tym adresem na liście folderu nadrzędnego; null, gdy go nie ma.</summary>
    static async Task<(bool Dir, long Length)?> FindAsync(string target, Dictionary<string, List<(string Name, bool Dir, long Length)>> listings, CancellationToken ct)
    {
        var parent = RemotePath.IsRemote(target) ? RemotePath.Parent(target) : Path.GetDirectoryName(target);
        if (parent == null) return null;
        if (!listings.TryGetValue(parent, out var list))
        {
            if (RemotePath.IsRemote(parent))
                list = (await Remote.ListAsync(parent, ct).ConfigureAwait(false)).Select(e => (e.Name, e.IsDirectory, e.Length)).ToList();
            else
                list = new DirectoryInfo(parent).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
                    .Select(i => (i.Name, i is DirectoryInfo, i is FileInfo file ? file.Length : 0)).ToList();
            listings[parent] = list;
        }
        var name = NameOf(target);
        foreach (var e in list)
            if (e.Name == name) return (e.Dir, e.Length);
        // Serwer, który nie rozróżnia wielkości liter albo inaczej zapisuje znaki z ogonkami (macOS).
        var loose = list.Where(e => string.Equals(e.Name.Normalize(), name.Normalize(), StringComparison.OrdinalIgnoreCase)).ToList();
        return loose.Count == 1 ? (loose[0].Dir, loose[0].Length) : null;
    }

    /// <param name="overwrite">Istniejące pliki: true = zastąp, false = pomiń.</param>
    /// <param name="deleteLocal">Przenoszenie z dysku lokalnego: usunięcie oryginałów (aplikacja przenosi je do Kosza).</param>
    /// <param name="ct">
    /// Przerwanie: bez wyjątku - wynik ma <see cref="RemoteResult.Cancelled"/> i mówi, co zdążyło się zrobić. Przerwany plik
    /// nie zostaje w połowie: pobierany znika razem z „.e3k-part”, wysyłany jest usuwany z serwera, jeśli to ta operacja
    /// go utworzyła (zastępowany trafia do <see cref="RemoteResult.Incomplete"/>). Przy przenoszeniu oryginały zostają.
    /// </param>
    public static async Task<RemoteResult> ExecuteAsync(RemotePlan plan, bool overwrite, IProgress<(long Bytes, long Total, string Name)>? progress,
        Func<IReadOnlyList<string>, Task>? deleteLocal, CancellationToken ct)
    {
        int done = 0, skipped = 0;
        int files = plan.Steps.Count(s => !s.IsDirectory);
        var errors = new List<string>();
        var partial = new List<string>();         // zastępowane pliki, których kopiowanie przerwano
        long bytes = 0, total = plan.TotalBytes;
        var failedTops = new HashSet<string>();   // nie udało się nic (zmiana nazwy) albo błąd za błędem: dalej nie próbujemy
        var failedDirs = new List<string>();      // folderu nie udało się utworzyć: jego zawartość pomijamy
        int streak = 0;                           // ile błędów z rzędu (np. zerwane połączenie)
        var sameFolder = new Dictionary<(string Local, string Remote), bool?>();
        var incomplete = new HashSet<string>();   // pominięte albo nieudane: przy przenoszeniu nie usuwamy źródła
        bool cancelled = false, stopped = false;
        var arrived = new HashSet<string>(StringComparer.Ordinal); // pozycje z zaznaczenia, z których coś dotarło

        // Przeniesienie w obrębie jednego połączenia: zmiana nazwy całego elementu, bez kopiowania.
        if (plan.IsMove)
        {
            var renamed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var top in plan.TopSources)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                var step = plan.Steps.FirstOrDefault(s => s.Source == top && s.Top == top);
                if (step == null || !RemotePath.IsRemote(top) || !RemotePath.IsRemote(step.Target) || step.Exists) continue;
                if (!RemotePath.TryParse(top, out var a) || !RemotePath.TryParse(step.Target, out var b) || a.Authority != b.Authority) continue;
                try
                {
                    await Remote.RenameAsync(top, step.Target, ct).ConfigureAwait(false);
                    renamed.Add(top);
                    arrived.Add(top);
                    done++;
                }
                catch (OperationCanceledException ex) when (Stops(ex, ct))
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    errors.Add($"{NameOf(top)}: {ex.Message}");
                    failedTops.Add(top);
                }
            }
            if (renamed.Count > 0)
            {
                files -= plan.Steps.Count(s => !s.IsDirectory && renamed.Contains(s.Top));
                files += renamed.Count;
                plan.Steps.RemoveAll(s => renamed.Contains(s.Top));
                plan.TopSources.RemoveAll(renamed.Contains);
                plan.Problems.RemoveAll(p => renamed.Contains(p.Top)); // zmiana nazwy przeniosła wszystko
            }
        }
        errors.AddRange(plan.Problems.Select(p => p.Message));

        using var writeOut = new WriteOut(); // przenoszenie na dysk: oryginał znika z serwera dopiero po zapisie pobranych plików
        foreach (var s in cancelled ? Enumerable.Empty<RemoteStep>() : plan.Steps)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            var top = s.Top;
            if (failedTops.Contains(top) || failedDirs.Any(d => Within(s.Source, d))) continue;
            try
            {
                if (s.IsDirectory)
                {
                    if (!s.Exists)
                    {
                        if (RemotePath.IsRemote(s.Target)) await Remote.CreateDirectoryAsync(s.Target, ct).ConfigureAwait(false);
                        else Directory.CreateDirectory(s.Target);
                        arrived.Add(top);
                    }
                    continue;
                }
                if (s.Exists && !overwrite)
                {
                    skipped++;
                    incomplete.Add(top);
                    continue;
                }
                var name = NameOf(s.Source);
                // Przeniesienie z dysku z „Zastąp”: dysk może być podłączony z tego samego serwera - wysyłanie pisałoby
                // plik w niego samego, a usunięcie oryginału skasowałoby jedyną kopię.
                if (plan.IsMove && s.Exists && !RemotePath.IsRemote(s.Source) && RemotePath.IsRemote(s.Target))
                {
                    var pair = (Local: Path.GetDirectoryName(s.Source)!, Remote: RemotePath.Parent(s.Target)!);
                    if (!sameFolder.TryGetValue(pair, out var same))
                        sameFolder[pair] = same = await SameFolderAsync(pair.Local, pair.Remote, ct).ConfigureAwait(false);
                    if (same != false)
                    {
                        errors.Add($"{name}: " + (same == true
                            ? L.T("źródło i cel to ten sam plik (albo źródło zmieniło się w trakcie) - zostaje na miejscu")
                            : L.T("nie można sprawdzić, czy cel to ten sam plik (w folderze docelowym nie da się nic utworzyć) - pominięto")));
                        incomplete.Add(top);
                        continue;
                    }
                }
                long start = bytes;
                bool confirm = plan.IsMove && !RemotePath.IsRemote(s.Target);
                if (confirm) writeOut.Watch(Path.GetDirectoryName(s.Target)!);
                var p = progress == null ? null : new Progress<ulong>(n => progress.Report((start + (long)n, total, name)));
                // Przeniesienie z serwera na istniejący plik: cel może być samym źródłem (drugie konto, inny protokół, dysk
                // podłączony z tego serwera) - wtedy usunięcie źródła skasowałoby jedyną kopię.
                await CopyFileAsync(s, p, partial, checkSource: plan.IsMove && s.Exists, ct).ConfigureAwait(false);
                if (confirm) writeOut.Wrote(s.Target);
                bytes = start + s.Length;
                progress?.Report((bytes, total, name));
                done++;
                arrived.Add(top);
                streak = 0;
            }
            catch (OperationCanceledException ex) when (Stops(ex, ct))
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                errors.Add($"{NameOf(s.Source)}: {ex.Message}");
                incomplete.Add(top);
                if (s.IsDirectory) failedDirs.Add(s.Source);
                // Pojedynczy błąd nie zatrzymuje reszty folderu; seria błędów (serwer zniknął, brak miejsca) - tak.
                if (++streak < MaxErrorsInRow) continue;
                stopped = true;
                if (failedTops.Add(top))
                    errors.Add(L.T($"{NameOf(top)}: za dużo błędów z rzędu - reszty nie kopiowano"));
            }
        }

        // Przeniesienie: tylko źródła, które w całości dotarły. Po przerwaniu nic nie usuwamy.
        bool kept = false;
        if (plan.IsMove)
        {
            var ok = plan.TopSources.Distinct().Where(t => !failedTops.Contains(t) && !incomplete.Contains(t) && plan.Problems.All(p => p.Top != t)).ToList();
            if (cancelled)
            {
                kept = ok.Count > 0;
            }
            else
            {
                try { writeOut.Flush(); }
                catch (IOException ex)
                {
                    errors.Add(ex.Message);
                    ok.Clear();
                }
                var listings = new Dictionary<string, List<(string Name, bool Dir, long Length)>>(StringComparer.Ordinal);
                var doubled = plan.Steps.Where(s => !s.IsDirectory).GroupBy(s => s.Target, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1).SelectMany(g => g.Select(s => s.Target)).ToHashSet(StringComparer.Ordinal);
                var steps = plan.Steps.ToLookup(s => s.Top, StringComparer.Ordinal);
                var local = new List<string>();
                foreach (var t in ok)
                {
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        if (await WhyKeepSourceAsync(steps[t].ToList(), t, listings, doubled, ct).ConfigureAwait(false) is { } why)
                            errors.Add(L.T($"Nie usunięto oryginału „{NameOf(t)}”: {why}"));
                        else if (RemotePath.IsRemote(t))
                            await Remote.DeleteAsync(t, ct).ConfigureAwait(false);
                        else
                            local.Add(t);
                    }
                    catch (OperationCanceledException ex) when (Stops(ex, ct))
                    {
                        // Wszystko już skopiowane: przerwanie usuwania zostawia tylko nadmiarowe oryginały.
                        cancelled = kept = true;
                        break;
                    }
                    catch (Exception ex) { errors.Add(L.T($"Nie usunięto źródła {NameOf(t)}: {ex.Message}")); }
                }
                // Sprawdzanie pozostałych elementów trwa (serwer): źródła z dysku jeszcze raz, tuż przed usunięciem.
                if (!cancelled && local.Count > 0 && ok.Count > 1)
                {
                    foreach (var t in local.ToList())
                    {
                        string? why;
                        try { why = await WhySourceDiffersAsync(steps[t].ToList(), t, CancellationToken.None).ConfigureAwait(false); }
                        catch (Exception ex) { why = ex.Message; }
                        if (why == null) continue;
                        errors.Add(L.T($"Nie usunięto oryginału „{NameOf(t)}”: {why}"));
                        local.Remove(t);
                    }
                }
                if (!cancelled && local.Count > 0 && deleteLocal != null) await deleteLocal(local).ConfigureAwait(false);
                else if (cancelled && local.Count > 0) kept = true;
            }
        }
        return new RemoteResult(done, skipped, errors, cancelled, partial, kept) { Files = files, Items = arrived.Count, Stopped = stopped };
    }

    /// <param name="partial">Tu trafia cel, którego zastępowanie przerwano (plik mógł zostać niekompletny).</param>
    static async Task CopyFileAsync(RemoteStep s, IProgress<ulong>? progress, List<string> partial, bool checkSource, CancellationToken ct)
    {
        bool srcRemote = RemotePath.IsRemote(s.Source), dstRemote = RemotePath.IsRemote(s.Target);
        if (!srcRemote && dstRemote)
        {
            await using var input = new FileStream(s.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            await UploadAsync(input, s, progress, partial, ct).ConfigureAwait(false);
            await TrySetRemoteTime(s.Target, FileDate.Utc(s.Source), ct).ConfigureAwait(false);
        }
        else if (srcRemote && !dstRemote)
        {
            // Najpierw do pliku tymczasowego obok celu: przerwane pobieranie nie zostawia połowy pliku pod właściwą nazwą.
            // Nazwa zajęta od razu (dwa pobrania tego samego naraz); cudzego „.e3k-part” nie rusza.
            string tmp;
            FileStream output;
            while (true)
            {
                tmp = FileCopy.PartName(s.Target);
                try
                {
                    output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                    break;
                }
                catch (IOException) when (FsEntry.Exists(tmp)) { } // ktoś był szybszy - następna nazwa jest losowa
            }
            bool moved = false;
            try
            {
                await using (output)
                    await Remote.DownloadAsync(s.Source, output, progress, ct).ConfigureAwait(false);
                // Bez zgody na zastąpienie nie ruszy niczego, co w międzyczasie powstało w celu.
                if (s.Exists) FileCopy.MoveOver(tmp, s.Target);
                else PathUtil.Move(tmp, s.Target);
                moved = true;
                if (checkSource) await EnsureSourceUntouchedAsync(s, ct).ConfigureAwait(false);
                File.SetLastWriteTime(s.Target, s.Modified);
            }
            finally
            {
                if (!moved && File.Exists(tmp)) File.Delete(tmp);
            }
        }
        else
        {
            // Serwer → serwer: przez plik tymczasowy na dysku (pliki mogą być duże).
            var tmp = Path.Combine(TempFiles.Cache("przesylanie"), "e3k-" + Guid.NewGuid().ToString("N")); // i18n: bez tłumaczenia (nazwa folderu)
            Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
            try
            {
                await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true))
                {
                    await Remote.DownloadAsync(s.Source, output, null, ct).ConfigureAwait(false);
                    output.Position = 0;
                    await UploadAsync(output, s, progress, partial, ct).ConfigureAwait(false);
                }
                // Przed ustawieniem daty: przywrócona data zatarłaby ślad, że zapisaliśmy do samego źródła.
                if (checkSource) await EnsureSourceUntouchedAsync(s, ct).ConfigureAwait(false);
                await TrySetRemoteTime(s.Target, s.Modified.ToUniversalTime(), ct).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(tmp);
            }
        }
    }

    /// <summary>Zapis do celu nie mógł zmienić źródła; jeśli zmienił, to ten sam plik.</summary>
    static async Task EnsureSourceUntouchedAsync(RemoteStep s, CancellationToken ct)
    {
        if (await Remote.StatAsync(s.Source, ct).ConfigureAwait(false) is not { } now || now.Modified != s.Modified || now.Length != s.Length)
            throw new IOException(L.T("źródło i cel to ten sam plik (albo źródło zmieniło się w trakcie) - zostaje na miejscu"));
    }

    /// <summary>
    /// Wysłanie pliku na serwer. SFTP, FTP i WebDAV piszą najpierw obok celu, więc nieudane niczego nie psuje.
    /// Gdy plik szedł wprost pod docelową nazwę (serwer nie daje inaczej): utworzony przez tę operację jest usuwany z serwera, a zastępowany
    /// po przerwaniu albo zerwaniu połączenia trafia do <paramref name="partial"/>.
    /// </summary>
    static async Task UploadAsync(Stream input, RemoteStep s, IProgress<ulong>? progress, List<string> partial, CancellationToken ct)
    {
        static bool Connected(string uri) => Remote.ConnectionFor(uri) is { } c && Remote.IsConnected(c);
        bool wasConnected = Connected(s.Target);
        try
        {
            // Nadpisujemy tylko to, o co użytkownik był pytany: plik, który pojawił się w międzyczasie, zostaje.
            await Remote.UploadAsync(input, s.Target, s.Exists, progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!Remote.IsUntouched(ex) && ex is not RemoteCancelledException)
        {
            bool removed = false;
            // Po zerwanym połączeniu nie łączymy się od nowa tylko po to, żeby sprzątać (mogłoby zapytać o hasło).
            bool connected = Connected(s.Target);
            if (!s.Exists && connected)
            {
                try
                {
                    // Bez tokenu: ten już jest przerwany, a sprzątanie musi się wykonać.
                    if (await Remote.ExistsAsync(s.Target, CancellationToken.None).ConfigureAwait(false))
                        await Remote.DeleteAsync(s.Target, CancellationToken.None).ConfigureAwait(false);
                    removed = true;
                }
                catch
                {
                }
            }
            if ((ex is OperationCanceledException || wasConnected && !connected) && !removed) partial.Add(s.Target);
            throw;
        }
    }

    /// <summary>Podsumowanie na pasek stanu (wspólne dla Windows i Linuksa), także po przerwaniu.</summary>
    public static string Summary(RemoteResult r, TransferKind kind, string targetName)
    {
        string s = (r.Cancelled, kind) switch
        {
            (true, TransferKind.Extract) => L.T($"Wypakowywanie przerwane: wypakowano {r.Done} z {Fmt.Count(r.Files)}"),
            (false, TransferKind.Extract) => L.T($"Wypakowano {Fmt.Count(r.Items)}"),
            (true, TransferKind.Move) => L.T($"Przenoszenie przerwane: przeniesiono {r.Done} z {Fmt.Count(r.Files)}"),
            (true, _) => L.T($"Kopiowanie przerwane: skopiowano {r.Done} z {Fmt.Count(r.Files)}"),
            (false, TransferKind.Move) => L.T($"Przeniesiono {Fmt.Count(r.Items)}"),
            _ => L.T($"Skopiowano {Fmt.Count(r.Items)}"),
        };
        if (r.Skipped > 0) s += L.T($", pominięto {r.Skipped}");
        if (r.Errors.Count > 0) s += L.T($", błędy: {r.Errors.Count}");
        s += " → " + targetName;
        if (r.SourcesKept) s += L.T(" (oryginały zostały na miejscu)");
        return s;
    }

    /// <summary>Ostrzeżenie o plikach, których zastępowanie przerwano; null, gdy takich nie ma.</summary>
    public static string? IncompleteWarning(RemoteResult r) =>
        r.Incomplete is { Count: > 0 } list
            ? L.T("Przerwano w trakcie zastępowania istniejącego pliku. Ten plik może być teraz niekompletny:\n\n") +
              string.Join("\n", list.Take(10).Select(NameOf)) + (list.Count > 10 ? L.T($"\n…i {list.Count - 10} więcej") : "")
            : null;

    static async Task TrySetRemoteTime(string uri, DateTime utc, CancellationToken ct)
    {
        try { await Remote.SetModifiedAsync(uri, utc, ct).ConfigureAwait(false); } catch { /* serwer bez SETSTAT - trudno */ }
    }
}
