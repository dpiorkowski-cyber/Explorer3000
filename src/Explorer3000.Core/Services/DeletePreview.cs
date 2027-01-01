using System.ComponentModel;

namespace Explorer3000.Services;

/// <summary>Jeden element z pytania o trwałe usunięcie. Rozmiar dochodzi, gdy okno już stoi.</summary>
public sealed class DeleteRow(string path, string name, string? reason = null) : INotifyPropertyChanged
{
    internal enum Kind { Unknown, File, Folder, Link, Gone }

    internal Kind What { get; private set; }
    internal long? Bytes { get; private set; }
    /// <summary>Części folderu nie dało się odczytać: rozmiar to „co najmniej”.</summary>
    internal bool Partial { get; private set; }
    internal bool Known { get; private set; }

    public string Path { get; } = path;
    public string Name { get; } = PathUtil.Printable(name);
    /// <summary>Dlaczego ten element nie trafił do kosza.</summary>
    public string Reason { get; } = reason ?? "";
    public bool IsFolder => What == Kind.Folder;
    public string SizeText { get; private set; } = L.T("liczę…");

    internal void Is(Kind kind, long? bytes)
    {
        What = kind;
        if (kind != Kind.Folder || bytes != null) Set(bytes, 0, partial: false);
        else Notify();
    }

    public void Set(long? bytes, int files, bool partial)
    {
        (Bytes, Partial, Known) = (bytes, partial, true);
        SizeText = What switch
        {
            Kind.Link => L.T("samo dowiązanie"),
            Kind.Gone => L.T("już go nie ma"),
            Kind.Folder when bytes == null => L.T("cały folder"),
            Kind.Folder when partial => L.T($"ponad {Fmt.Size(bytes.Value)}"),
            Kind.Folder => $"{files:N0} {L.Pl(files, "plik", "pliki", "plików")}, {Fmt.Size(bytes.Value)}",
            _ => bytes is { } b ? Fmt.Size(b) : L.T("nie wiadomo"),
        };
        Notify();
    }

    void Notify()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFolder)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public enum DeleteAnswer { Cancel, Trash, Forever }

/// <summary>
/// Co zniknie po trwałym usunięciu: nazwy od razu, rozmiary liczone w tle. Usunąć można bez czekania na wynik,
/// a nagłówek mówi tylko to, co już wiadomo.
/// </summary>
public sealed class DeletePreview
{
    /// <summary>Tyle okno czeka na rozmiary plików, żeby po otwarciu nie mignęło „liczę…”.</summary>
    public static readonly TimeSpan FirstLook = TimeSpan.FromMilliseconds(250);

    readonly Func<DeletePreview, Action<Action>, CancellationToken, Task> _measure;
    readonly TaskCompletionSource _listed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool _finished;

    public IReadOnlyList<DeleteRow> Rows { get; }
    /// <summary>Opróżnianie kosza: pytanie dotyczy wszystkiego, nie zaznaczonych elementów.</summary>
    public bool WholeTrash { get; init; }
    /// <summary>Znane są już rodzaje elementów i rozmiary plików; zostały foldery.</summary>
    public Task Listed => _listed.Task;
    public event Action? Changed;

    DeletePreview(IReadOnlyList<DeleteRow> rows, Func<DeletePreview, Action<Action>, CancellationToken, Task> measure) => (Rows, _measure) = (rows, measure);

    /// <param name="reasons">Dlaczego element nie trafił do kosza, w kolejności ścieżek.</param>
    public static DeletePreview Of(IReadOnlyList<string> paths, IReadOnlyList<string>? reasons = null) =>
        new(paths.Select((p, i) => new DeleteRow(p, Path.GetFileName(p) is { Length: > 0 } name ? name : p, reasons?[i])).ToList(), MeasureLocalAsync);

    /// <summary>Elementy kosza: nazwa sprzed usunięcia, a rozmiar z miejsca w koszu.</summary>
    public static DeletePreview OfTrash(IEnumerable<(string Path, string Name)> items, bool whole = false) =>
        new(items.Select(t => new DeleteRow(t.Path, t.Name)).ToList(), MeasureLocalAsync) { WholeTrash = whole };

    /// <summary>Na serwerze: rozmiary plików z listy folderu. Folderów nie liczymy, bo trzeba by przejść cały serwer.</summary>
    public static DeletePreview OfRemote(IReadOnlyList<string> uris) =>
        new(uris.Select(u => new DeleteRow(u, RemotePath.Name(u))).ToList(), MeasureRemoteAsync);

    /// <summary>Pytanie na górze okna. Zmienia się, gdy dochodzą rozmiary, i zawsze mieści się w jednej linii.</summary>
    public string Headline
    {
        get
        {
            var one = Rows.Count == 1 ? Rows[0] : null;
            if (!WholeTrash && one != null)
                return one.What switch
                {
                    DeleteRow.Kind.Folder => L.T("Usunąć trwale ten folder i wszystko, co w nim jest?"),
                    DeleteRow.Kind.Link => L.T("Usunąć trwale to dowiązanie? To, na co wskazuje, zostanie."),
                    DeleteRow.Kind.File => L.T("Usunąć trwale ten plik?"),
                    _ => L.T("Usunąć trwale ten element?"),
                };
            string what = WholeTrash ? L.T($"Opróżnić kosz? Zniknie {Fmt.Count(Rows.Count)}") : L.T($"Usunąć trwale {Fmt.Count(Rows.Count)}");
            string end = WholeTrash ? "." : "?";
            long sum = Rows.Sum(r => r.Bytes ?? 0);
            bool all = _finished && Rows.All(r => r.What is DeleteRow.Kind.Link or DeleteRow.Kind.Gone || r is { Bytes: not null, Partial: false });
            if (all) return what + L.T($", razem {Fmt.Size(sum)}") + end;
            return sum > 0 ? what + L.T($", razem ponad {Fmt.Size(sum)}") + end : what + end;
        }
    }

    /// <param name="ui">Wykonuje akcję na wątku okna.</param>
    public async Task MeasureAsync(Action<Action> ui, CancellationToken ct)
    {
        try
        {
            await _measure(this, ui, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }
        finally { _listed.TrySetResult(); }
        ui(() =>
        {
            _finished = true;
            Changed?.Invoke();
        });
    }

    static Task MeasureLocalAsync(DeletePreview p, Action<Action> ui, CancellationToken ct) => Task.Run(async () =>
    {
        var folders = new List<DeleteRow>();
        // Partiami: tysiące plików to tysiące osobnych przerysowań okna.
        foreach (var part in p.Rows.Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            var found = part.Select(r => (Row: r, Found: Look(r.Path))).ToList();
            folders.AddRange(found.Where(f => f.Found.Kind == DeleteRow.Kind.Folder).Select(f => f.Row));
            ui(() =>
            {
                foreach (var (row, f) in found) row.Is(f.Kind, f.Bytes);
                p.Changed?.Invoke();
            });
        }
        ui(() => p._listed.TrySetResult());
        foreach (var row in folders)
        {
            var node = await DiskUsageScanner.MeasureAsync(row.Path, ct, keepFiles: false, threads: 2).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var (size, files, partial) = (node.Size, node.Files, !node.IsComplete || node.DeniedInside > 0);
            ui(() =>
            {
                row.Set(size, files, partial);
                p.Changed?.Invoke();
            });
        }
    }, ct);

    static (DeleteRow.Kind Kind, long? Bytes) Look(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if ((int)file.Attributes == -1) return (DeleteRow.Kind.Gone, null);
            if (file.LinkTarget != null) return (DeleteRow.Kind.Link, null);
            return (file.Attributes & FileAttributes.Directory) != 0 ? (DeleteRow.Kind.Folder, null) : (DeleteRow.Kind.File, file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (DeleteRow.Kind.Unknown, null);
        }
    }

    static async Task MeasureRemoteAsync(DeletePreview p, Action<Action> ui, CancellationToken ct)
    {
        foreach (var folder in p.Rows.GroupBy(r => RemotePath.Parent(r.Path)).ToList())
        {
            var found = new Dictionary<string, RemoteEntry>();
            try
            {
                if (folder.Key != null)
                    foreach (var e in await Remote.ListAsync(folder.Key, ct).ConfigureAwait(false)) found[e.Name] = e;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { } // bez rozmiarów pytanie dalej ma sens
            ui(() =>
            {
                foreach (var row in folder)
                {
                    var e = found.GetValueOrDefault(RemotePath.Name(row.Path));
                    if (e is { IsDirectory: true, IsLink: false })
                    {
                        row.Is(DeleteRow.Kind.Folder, null);
                        row.Set(null, 0, partial: false);
                    }
                    else row.Is(e == null ? DeleteRow.Kind.Unknown : e.IsLink ? DeleteRow.Kind.Link : DeleteRow.Kind.File, e is { IsLink: false } ? e.Length : null);
                }
                p.Changed?.Invoke();
            });
        }
    }
}
