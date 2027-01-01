using System.IO;
using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>Rozmiar i czasy wpisu w chwili zapamiętania - po nich widać, czy ktoś go potem zmienił.</summary>
public readonly record struct FileStamp(long Size, long Modified, long Changed)
{
    /// <summary>Znacznik samego wpisu (bez wchodzenia w dowiązanie); null, gdy go nie ma.</summary>
    public static FileStamp? Of(string path)
    {
        try
        {
            if (UnixNative.Supported)
                return UnixNative.Stat(path, follow: false, out var st) ? new FileStamp(st.Size, st.MTimeTicks, st.CTimeTicks) : null;
            var f = new FileInfo(path);
            if (!f.Exists && f.LinkTarget == null) return null;
            // Dowiązanie do folderu (Windows) nie ma „długości pliku”.
            return new FileStamp(f.LinkTarget != null && (f.Attributes & FileAttributes.Directory) != 0 ? 0 : f.Length, FileDate.Utc(f).Ticks, OperatingSystem.IsWindows() ? WinFileId.ChangeTime(path) : 0);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Czy to wciąż ta sama treść. Sama data i rozmiar nie wystarczą (np. kontener VeraCrypt zachowuje datę), więc
    /// liczy się też czas zmiany wpisu. Systemy plików bez niego (FAT, exFAT) podają w jego miejsce datę pliku.
    /// </summary>
    public bool Unchanged(FileStamp now) =>
        now.Size == Size && now.Modified == Modified && (now.Changed == Changed || now.Changed == now.Modified);
}

/// <summary>Element utworzony przez kopiowanie: Cofnij usuwa go tylko wtedy, gdy się nie zmienił.</summary>
public sealed record CreatedItem(string Path, string Source, bool IsDirectory, string? LinkTarget, FileStamp Stamp)
{
    /// <summary>Znacznik oryginału sprzed skopiowania (pliki): zmieniony oryginał = kopia zostaje.</summary>
    public FileStamp? Original { get; init; }
}

enum EntryKind
{
    File,
    Directory,
    /// <summary>Dowiązanie symboliczne na Linuksie: kopiowane jako dowiązanie (jak Dolphin i <c>cp -a</c>).</summary>
    Link,
    /// <summary>Windows: dowiązanie symboliczne do folderu - kopiowana jest zawartość, źródłem do usunięcia tylko dowiązanie.</summary>
    LinkedDirectory,
    /// <summary>Windows: junction - nie wchodzimy.</summary>
    Junction,
    /// <summary>Windows: ukryte, systemowe junctiony zgodności („Moja muzyka” w Dokumentach) - pomijane po cichu.</summary>
    Shim,
    /// <summary>Potok, gniazdo, urządzenie.</summary>
    Special,
}

/// <summary>
/// Kopia jednego elementu (plik, dowiązanie, folder z zawartością) - wspólna dla kopiowania, przenoszenia na inny
/// dysk, cofania i ponawiania. Błąd jednego elementu nie zatrzymuje reszty; każdy trafia na listę z nazwą.
/// Przy przenoszeniu źródło jest usuwane osobno (<see cref="RemoveSources"/>) i tylko to, co naprawdę skopiowano.
/// </summary>
sealed class TreeCopy
{
    /// <summary>Folder, w którym Windows trzyma pliki właśnie usunięte (przed Koszem) - kopie i archiwa go nie zabierają.</summary>
    public const string DeletedStaging = ".e3000-kosz";
    const int MaxDepth = 128;

    readonly Action<string, string, bool> _copyFile;
    readonly List<string> _errors;
    readonly CancellationToken _ct;
    readonly bool _move;
    readonly bool _fill;
    readonly bool _keepLinks;
    readonly Action<CreatedItem>? _onCreated;
    readonly HashSet<(ulong, ulong, ulong)> _ancestors = new();
    readonly List<(string Path, string Label, FileStamp? Stamp, bool IsDirectory, ulong? Volume)> _sources = new();
    HashSet<string> _mountsBefore = new();
    string _top = "";
    (ulong, ulong, ulong)? _destRoot;

    readonly Func<string, Action?>? _putAway;

    public List<CreatedItem> Created { get; } = new();
    readonly FsEntry.Written _written = new();
    /// <summary>Wszystko skopiowane (przy przenoszeniu także: nic się w trakcie nie zmieniło).</summary>
    public bool Complete { get; private set; } = true;
    /// <summary>Foldery, których dodatkowych atrybutów dysk docelowy nie przyjął (pliki liczy ten, kto je kopiuje).</summary>
    public int LostAttributes { get; private set; }
    /// <summary>Odmowy z braku uprawnień.</summary>
    public int Denied { get; private set; }

    /// <param name="move">Zbieraj, co po skopiowaniu usunąć ze źródła.</param>
    /// <param name="fill">Uzupełnij istniejący folder: to, co już jest w celu, zostaje (ponowienie częściowo cofniętej kopii).</param>
    /// <param name="putAway">Odkłada zastępowany element, gdy na jego miejsce wchodzi dowiązanie (pliki robi <paramref name="copyFile"/>).</param>
    /// <param name="keepLinks">Windows: dowiązania symboliczne kopiuj jako dowiązania (z archiwum), nie to, na co wskazują.</param>
    public TreeCopy(Action<string, string, bool> copyFile, List<string> errors, CancellationToken ct, bool move, bool fill = false,
        bool keepLinks = false, Action<CreatedItem>? onCreated = null, Func<string, Action?>? putAway = null)
    {
        _putAway = putAway;
        _onCreated = onCreated;
        _keepLinks = keepLinks;
        _copyFile = copyFile;
        _errors = errors;
        _ct = ct;
        _move = move;
        _fill = fill;
    }

    void Fail(string label, Exception ex, string? message = null)
    {
        if (ex is UnauthorizedAccessException) Denied++;
        Fail(label, message ?? ex.Message);
    }

    void Fail(string label, string message)
    {
        Complete = false;
        _errors.Add($"{label}: {message}");
    }

    public static EntryKind KindOf(FileSystemInfo info, bool keepLinks = false)
    {
        var attrs = info.Attributes;
        if ((int)attrs == -1) throw new FileNotFoundException(L.T($"Element „{info.Name}” już nie istnieje."));
        bool dir = (attrs & FileAttributes.Directory) != 0;
        if ((attrs & FileAttributes.ReparsePoint) != 0 && info.LinkTarget != null)
        {
            if (!OperatingSystem.IsWindows() || keepLinks && !WinNative.IsJunction(info.FullName)) return EntryKind.Link;
            if (!dir) return EntryKind.File;
            if (!WinNative.IsJunction(info.FullName)) return EntryKind.LinkedDirectory;
            const FileAttributes compat = FileAttributes.Hidden | FileAttributes.System;
            return (attrs & compat) == compat ? EntryKind.Shim : EntryKind.Junction;
        }
        if (dir) return EntryKind.Directory;
        if (UnixNative.Supported && UnixNative.Stat(info.FullName, follow: false, out var st) && st.IsSpecial) return EntryKind.Special;
        return EntryKind.File;
    }

    public static FileSystemInfo Info(string path) => Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);

    /// <summary>Kopiuje element wskazany przez użytkownika. Przerwanie rzuca <see cref="OperationCanceledException"/>.</summary>
    public void Run(string source, string dest, bool overwrite)
    {
        // Zanim cokolwiek się skopiuje: przeniesienie kasuje potem źródło, także w podłączonym dysku (Cofnij i Ponów
        // też idą tędy, a dysk mógł się pojawić po planie).
        if (_move)
        {
            TreeDelete.RefuseMounted(source);
            _mountsBefore = MountedDisks.Roots();
        }
        _top = source;
        _ancestors.Clear();
        for (var p = Path.GetDirectoryName(FsEntry.RealPath(source)); p != null; p = Path.GetDirectoryName(p))
            if (FileIdentity.Of(p, follow: true) is { } id) _ancestors.Add(id.Key);
        Try(Info(source), dest, Path.GetFileName(source), overwrite, removable: true, depth: 0);
    }

    void Try(FileSystemInfo info, string dest, string label, bool overwrite, bool removable, int depth)
    {
        try
        {
            var kind = KindOf(info, _keepLinks);
            // Junction wskazany wprost przez użytkownika kopiuje się jak folder (chyba że prowadzi w górę).
            if (depth == 0 && kind is EntryKind.Junction or EntryKind.Shim) kind = EntryKind.LinkedDirectory;
            if (_fill && kind is not (EntryKind.Directory or EntryKind.LinkedDirectory) && FsEntry.Exists(dest)) return;
            switch (kind)
            {
                case EntryKind.Special:
                    Fail(label, L.T("to potok, gniazdo albo urządzenie - pominięto"));
                    break;
                case EntryKind.Junction:
                    Fail(label, L.T("to junction (przekierowanie do innego folderu) - nie skopiowano jego zawartości"));
                    break;
                case EntryKind.Shim:
                    if (_move && removable) Source(info.FullName, label, null, false);
                    break;
                case EntryKind.Link:
                    CopyLink(info, dest, label, overwrite, removable);
                    break;
                case EntryKind.File:
                    CopyFile(info, dest, label, overwrite, removable);
                    break;
                default:
                    CopyDirectory((DirectoryInfo)info, dest, label, kind == EntryKind.LinkedDirectory, removable, depth);
                    break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Fail(label, ex);
        }
    }

    void Add(CreatedItem item)
    {
        Created.Add(item);
        _written.Add(item.Path);
        _onCreated?.Invoke(item);
    }

    /// <summary>Do usunięcia po skopiowaniu - razem z dyskiem, na którym teraz leży.</summary>
    void Source(string path, string label, FileStamp? stamp, bool isDirectory) =>
        _sources.Add((path, label, stamp, isDirectory, FileIdentity.Of(path, follow: false)?.Volume));

    void CopyFile(FileSystemInfo info, string dest, string label, bool overwrite, bool removable)
    {
        var before = FileStamp.Of(info.FullName);
        _copyFile(info.FullName, dest, overwrite);
        var made = FileStamp.Of(dest);
        if (made is { } stamp) Add(new CreatedItem(dest, info.FullName, false, null, stamp) { Original = before });
        if (!_move) return;
        var after = FileStamp.Of(info.FullName);
        bool plain = (info.Attributes & FileAttributes.ReparsePoint) == 0;
        if (made == null || before != after || plain && made.Value.Size != after?.Size)
            Fail(label, L.T("plik zmienił się w trakcie przenoszenia - oryginał zostaje"));
        else if (removable)
            Source(info.FullName, label, after, false);
    }

    void CopyLink(FileSystemInfo info, string dest, string label, bool overwrite, bool removable)
    {
        var target = info.LinkTarget!;
        if (!overwrite && FsEntry.Exists(dest)) throw new IOException(L.T($"Plik „{Path.GetFileName(dest)}” już istnieje."));
        var stamp = FileStamp.Of(info.FullName);
        try
        {
            if (overwrite)
            {
                // Najpierw obok, potem podmiana: cel, który nie obsługuje dowiązań, zostaje nietknięty.
                var part = FileCopy.PartName(dest);
                CreateLink(info, part, target);
                try
                {
                    FileCopy.InPlaceOf(dest, _putAway, () =>
                    {
                        if (!OperatingSystem.IsWindows()) Rename(part, dest);
                        else
                        {
                            if (FsEntry.Exists(dest)) DeleteEntry(dest);
                            if ((info.Attributes & FileAttributes.Directory) != 0) Directory.Move(part, dest);
                            else File.Move(part, dest);
                        }
                    });
                }
                finally { if (FsEntry.LinkTarget(part) != null) DeleteEntry(part); }
            }
            else CreateLink(info, dest, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(label, ex, L.T($"nie udało się utworzyć dowiązania (dysk docelowy go nie obsługuje albo brak uprawnień): {ex.Message}"));
            return;
        }
        CopyOwner.Apply(info.FullName, dest);
        UnixNative.SetLinkWriteTime(dest, FileDate.Utc(info)); // przed znacznikiem: Cofnij porównuje czas
        if (FileStamp.Of(dest) is { } made) Add(new CreatedItem(dest, info.FullName, false, target, made));
        if (_move && removable) Source(info.FullName, label, stamp, false);
    }

    /// <summary>Windows ma osobne dowiązania do plików i do folderów - kopia dostaje ten sam rodzaj.</summary>
    static void CreateLink(FileSystemInfo original, string path, string target)
    {
        if (OperatingSystem.IsWindows() && (original.Attributes & FileAttributes.Directory) != 0) Directory.CreateSymbolicLink(path, target);
        else File.CreateSymbolicLink(path, target);
    }

    void CopyDirectory(DirectoryInfo dir, string dest, string label, bool linked, bool removable, int depth)
    {
        if (depth > MaxDepth)
        {
            Fail(label, L.T("Zbyt głęboka struktura folderów."));
            return;
        }
        var id = FileIdentity.Of(dir.FullName, follow: true)?.Key;
        if (id is { } own && _ancestors.Contains(own))
        {
            Fail(label, L.T("dowiązanie prowadzi w kółko (do folderu, w którym leży) - pominięto"));
            return;
        }
        if (id != null && id == _destRoot)
        {
            Fail(label, L.T("to folder, do którego trwa kopiowanie - pominięto"));
            return;
        }
        // Dysk podłączony w trakcie przenoszenia: nic z niego nie bierzemy (a źródło zostaje w całości).
        if (_move && depth > 0 && MountedDisks.Appeared(_mountsBefore, dir.FullName) is { } appeared) throw new MountedInsideException(appeared);
        if (depth > 0 && FsEntry.LinkTarget(dest) != null) throw new IOException(L.T("w celu jest dowiązanie o tej nazwie"));

        bool created = !Directory.Exists(dest);
        UnixFileMode? mode = created ? CopyMode.ForNewFolder(dir.FullName, dest) : null;
        if (created)
        {
            // Od razu z docelowymi prawami (prywatny folder nie może być czytelny dla innych nawet w trakcie),
            // a właściciel do końca kopiowania z prawem zapisu.
            if (!OperatingSystem.IsWindows()) Directory.CreateDirectory(dest, mode!.Value | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else Directory.CreateDirectory(dest);
            CopyOwner.Apply(dir.FullName, dest);
            Add(new CreatedItem(dest, dir.FullName, true, null, default));
        }
        _destRoot ??= FileIdentity.Of(dest, follow: true)?.Key;

        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        List<FileSystemInfo> children;
        try { children = dir.EnumerateFileSystemInfos("*", options).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(label, ex);
            return;
        }

        bool added = id is { } k && _ancestors.Add(k);
        try
        {
            // Najpierw pliki, potem podfoldery.
            foreach (var child in children.OrderBy(c => c is DirectoryInfo))
            {
                _ct.ThrowIfCancellationRequested();
                if (!_move && child is DirectoryInfo && child.Name.Equals(DeletedStaging, StringComparison.OrdinalIgnoreCase)) continue;
                if (WinNames.Misread(child.FullName))
                {
                    Fail(label, WinNames.Refusal(child.FullName));
                    continue;
                }
                var to = Path.Combine(dest, child.Name);
                // „Dok” i „dok” w jednym folderze, a cel nie rozróżnia wielkości liter: oba, pod osobnymi nazwami.
                if (!_fill && _written.Occupies(to)) to = PathUtil.UniqueName(to, child is DirectoryInfo);
                Try(child, to, label + "/" + child.Name, false, removable && !linked, depth + 1);
            }
        }
        finally
        {
            if (added) _ancestors.Remove(id!.Value);
        }

        if (created)
        {
            // ACL dopiero teraz: z góry nadane przechodziłyby na zawartość.
            var attributes = UnixAttributes.Read(dir.FullName);
            bool kept = attributes.Count == 0 || UnixAttributes.WriteUser(dest, attributes);
            try { Directory.SetLastWriteTimeUtc(dest, FileDate.Utc(dir)); } catch { }
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(dest, mode!.Value); } catch { }
            }
            if (attributes.Count > 0) kept &= UnixAttributes.WriteAcl(dest, attributes);
            if (!kept) LostAttributes++;
        }
        // Dowiązanie do folderu usuwa się samo, bez zawartości; zwykły folder - dopiero, gdy będzie pusty.
        if (_move && removable) Source(dir.FullName, label, null, !linked);
    }

    /// <summary>
    /// Druga połowa przeniesienia: usuwa to, co skopiowano (nie całe drzewo - to, co doszło albo zmieniło się
    /// w trakcie, zostaje). Zwraca false, gdy coś w źródle musiało zostać.
    /// </summary>
    /// <param name="unlinked">
    /// Pliki, których inną nazwę (twarde dowiązanie) ta operacja już usunęła: samo to zmienia ich czas zmiany wpisu.
    /// </param>
    public bool RemoveSources(HashSet<(ulong, ulong, ulong)>? unlinked = null)
    {
        if (!Complete) return false;
        // Jeszcze raz tuż przed usuwaniem: dysk mógł zostać podłączony w trakcie kopiowania.
        try { TreeDelete.RefuseMounted(_top); }
        catch (MountedInsideException ex)
        {
            Fail(Path.GetFileName(_top), ex.Message);
            return false;
        }
        unlinked ??= new();
        // Kolejność zbierania: zawartość przed folderem, więc foldery są już puste, gdy na nie przychodzi pora.
        foreach (var (path, label, stamp, isDirectory, volume) in _sources)
        {
            try
            {
                var id = FileIdentity.Of(path, follow: false);
                // Pod tą samą ścieżką jest już inny dysk (podłączony nad plikiem): jego plików nie ruszamy.
                if (MountedDisks.Appeared(_mountsBefore, path) != null || volume != null && id != null && id.Value.Volume != volume)
                {
                    Fail(label, L.T("w trakcie przenoszenia podłączono tu inny dysk - nic z niego nie usunięto"));
                    continue;
                }
                if (isDirectory)
                {
                    Directory.Delete(path, recursive: false);
                    continue;
                }
                if (stamp is { } s && FileStamp.Of(path) is { } now && !s.Unchanged(now)
                    && !(id is { } known && unlinked.Contains(known.Key) && now.Size == s.Size && now.Modified == s.Modified))
                {
                    Fail(label, L.T("plik zmienił się po skopiowaniu - oryginał zostaje"));
                    continue;
                }
                DeleteEntry(path);
                if (id is { Links: > 1 } shared) unlinked.Add(shared.Key);
            }
            catch (DirectoryNotFoundException) { }
            catch (FileNotFoundException) { }
            catch (Exception ex)
            {
                Fail(label, ex, ex is IOException && isDirectory && Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()
                    ? L.T("folder źródłowy zostaje - jest w nim coś, czego nie przeniesiono")
                    : null);
            }
        }
        return Complete;
    }

    /// <summary>Usuwa plik albo samo dowiązanie (nigdy to, na co wskazuje).</summary>
    public static void DeleteEntry(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            if ((attrs & FileAttributes.Directory) != 0)
            {
                Directory.Delete(path, recursive: false);
                return;
            }
        }
        File.Delete(path);
    }

    // ---- zmiana nazwy (przeniesienie w obrębie dysku)

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    static extern int rename_([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    // Inny system plików, punkt montowania, system plików bez przenoszenia folderów (gvfs): zostaje kopiowanie.
    const int EBUSY = 16, EXDEV = 18, ENOSYS = 38, ENOTSUP = 95;

    static void Rename(string source, string dest)
    {
        if (rename_(source, dest) != 0) throw FsEntry.Refused(Marshal.GetLastPInvokeError());
    }

    /// <summary>
    /// Przenosi przez zmianę nazwy - cokolwiek to jest (dowiązanie zostaje dowiązaniem). False, gdy to jednak inny
    /// system plików albo punkt montowania i trzeba kopiować; inne błędy (np. brak praw) rzuca.
    /// </summary>
    /// <param name="putAway">Jak w <see cref="FileCopy.CopySafe"/>: odkłada zastępowany plik.</param>
    public static bool TryRename(string source, string dest, bool overwrite, Func<string, Action?>? putAway)
    {
        var back = overwrite ? putAway?.Invoke(dest) : null;
        bool moved = false;
        try { return moved = TryRename(source, dest, overwrite); }
        finally { if (!moved) back?.Invoke(); }
    }

    public static bool TryRename(string source, string dest, bool overwrite)
    {
        if (OperatingSystem.IsWindows())
        {
            if (Directory.Exists(source)) Directory.Move(source, dest);
            else if (overwrite) FileCopy.MoveOver(source, dest);
            else File.Move(source, dest);
            return true;
        }
        if (!overwrite)
        {
            int refused = FsEntry.RenameNew(source, dest);
            if (refused == 0) return true;
            if (refused == FsEntry.EEXIST) throw new IOException(L.T($"Plik „{Path.GetFileName(dest)}” już istnieje."));
            if (refused is EXDEV or EBUSY) return false;
            // System plików bez „nie zastępuj”: zwykła droga niżej. Inne odmowy są ostateczne.
            if (!FsEntry.RenameNewUnsupported(refused)) throw FsEntry.Refused(refused);
        }
        bool plainFile = FsEntry.LinkTarget(source) == null && !Directory.Exists(source);
        // Plik bez zastępowania: File.Move nie nadpisze nawet tego, co pojawiło się przed chwilą.
        if (plainFile && !overwrite)
        {
            FsEntry.MoveFileNew(source, dest);
            return true;
        }
        if (!overwrite && FsEntry.Exists(dest)) throw new IOException(L.T($"Plik „{Path.GetFileName(dest)}” już istnieje."));
        if (rename_(source, dest) == 0) return true;
        int error = Marshal.GetLastPInvokeError();
        if (error is EXDEV or EBUSY or ENOSYS or ENOTSUP) return false;
        throw FsEntry.Refused(error);
    }
}
