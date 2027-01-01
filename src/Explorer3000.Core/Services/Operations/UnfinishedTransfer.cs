namespace Explorer3000.Services;

/// <summary>
/// Operacja, której program nie dokończył (awaria, zamknięcie, brak prądu), odczytana z <see cref="TransferJournal"/>.
/// Można ją dokończyć (<see cref="Plan"/>), cofnąć (<see cref="Steps"/>) albo zostawić tak, jak jest (<see cref="Forget"/>).
/// </summary>
public sealed class UnfinishedTransfer
{
    /// <summary>
    /// Po wyłączeniu komputera nie ufamy temu, co powstało tuż przed nim: rozmiar i data pliku bywają już zapisane,
    /// a treść jeszcze nie. Te pliki porównujemy z oryginałem.
    /// </summary>
    const long DoubtSeconds = 300;

    readonly TransferJournal.Header _header;
    readonly List<TransferDone> _completed = new();
    /// <summary>Elementy, które powstały, choć ich krok się nie skończył (albo źródło zostało). Wątpliwe: do porównania.</summary>
    readonly List<(CreatedItem Item, bool Doubtful)> _items = new();
    readonly (TransferJournal.PartFile File, long Synced)? _part;

    public string FilePath { get; }
    /// <summary>Doszła do końca, ale z błędami.</summary>
    public bool Ended { get; }
    public IReadOnlyList<string> Errors { get; }
    public string Title => _header.Title;
    public bool IsMove => _header.IsMove;
    public string TargetDir => _header.TargetDir;
    public DateTime Started => _header.Started.ToLocalTime();
    public IReadOnlyList<string> Sources => _header.Sources;
    /// <summary>
    /// Zostały pliki do zastąpienia, których stare wersje miały pójść do kosza. Administrator działa bez kosza użytkownika,
    /// więc przed oddaniem mu reszty trzeba o tym powiedzieć.
    /// </summary>
    public bool WouldLoseReplaced => _header.KeepReplaced
        && _header.Choices.Any(c => c.Value == ConflictChoice.Replace && FsEntry.Exists(c.Key) && !_completed.Any(s => PathUtil.SamePath(s.Dest, c.Key)));

    /// <summary>Ile plików i folderów już powstało albo zostało przeniesionych.</summary>
    public int ItemsDone { get; }

    internal UnfinishedTransfer(string path, List<TransferJournal.Line> lines, bool otherBoot)
    {
        FilePath = path;
        _header = lines[0].Header!;
        long doubtFrom = otherBoot ? lines[^1].At - DoubtSeconds : long.MaxValue;
        var open = new OpenItems(_header);
        var errors = new List<string>();
        int failed = lines.FindLastIndex(l => l.WriteFailed);
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            bool doubtful = line.At >= doubtFrom || i < failed;
            if (line.Item is { } item) open.Add(item, doubtful);
            else if (line.Step is { } step)
            {
                // Przeniesienie, po którym źródło już zniknęło, jest skończone na pewno: nie ma z czym porównać. Kopię
                // z wątpliwą treścią i krok z błędami bierzemy jeszcze raz, element po elemencie.
                var own = open.Take(step);
                if (step.SourceKept || step.Incomplete || !_header.IsMove && own.Any(o => o.Doubtful)) _items.AddRange(own);
                else _completed.Add(step with { Created = own.Select(o => o.Item).ToList() });
            }
            else if (line.Part != null) _part = (line.Part, 0);
            else if (line.Synced > 0 && _part != null) _part = (_part.Value.File, line.Synced);
            else if (line.Error != null) errors.Add(line.Error);
            Ended |= line.End;
        }
        _items.AddRange(open.Rest());
        // Dalszy ciąg przejął element z poprzedniego razu do skończonego kroku: drugi raz byłby cofany i liczony podwójnie.
        var finished = _completed.SelectMany(s => s.Created).Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
        _items.RemoveAll(i => finished.Contains(i.Item.Path));
        // Przeniesienie między dyskami przerwane w trakcie usuwania oryginałów: te, których już nie ma, są przeniesione.
        if (_header.IsMove)
        {
            foreach (var (item, _) in _items.Where(i => !i.Item.IsDirectory && !FsEntry.Exists(i.Item.Source)))
                _completed.Add(new TransferDone(item.Source, item.Path, false, Replaced(item)) { Created = [item] });
            _items.RemoveAll(i => !i.Item.IsDirectory && !FsEntry.Exists(i.Item.Source));
        }
        Errors = errors;
        ItemsDone = _items.Count + _completed.Sum(s => Math.Max(1, s.Created.Count));
    }

    /// <summary>
    /// Elementy, których krok jeszcze się nie skończył. Przy kopiowaniu do kroku należy wszystko od poprzedniego kroku.
    /// Przy przenoszeniu kilka skopiowanych elementów czeka naraz na usunięcie oryginałów, więc liczy się ścieżka źródła.
    /// </summary>
    sealed class OpenItems(TransferJournal.Header header)
    {
        readonly SortedDictionary<int, (CreatedItem Item, bool Doubtful)> _all = new(); // w kolejności powstawania
        readonly Dictionary<string, int> _files = new(StringComparer.Ordinal);
        int _next;

        public void Add(CreatedItem item, bool doubtful)
        {
            // Skopiowany drugi raz, bo oryginał się zmienił: liczy się nowszy.
            if (header.IsMove && !item.IsDirectory && _files.Remove(item.Source, out var older)) _all.Remove(older);
            if (!item.IsDirectory) _files[item.Source] = _next;
            _all[_next++] = (item, doubtful);
        }

        public List<(CreatedItem Item, bool Doubtful)> Take(TransferDone step)
        {
            if (!header.IsMove || step.Incomplete && step.Source == header.TargetDir) return Rest();
            if (!step.IsDirectory) return _files.Remove(step.Source, out var file) && _all.Remove(file, out var one) ? [one] : [];
            var own = _all.Where(i => PathUtil.IsSameOrInside(i.Value.Item.Source, step.Source)).ToList();
            foreach (var (number, (item, _)) in own)
            {
                _all.Remove(number);
                if (!item.IsDirectory) _files.Remove(item.Source);
            }
            return own.Select(i => i.Value).ToList();
        }

        public List<(CreatedItem Item, bool Doubtful)> Rest()
        {
            var rest = _all.Values.ToList();
            _all.Clear();
            _files.Clear();
            return rest;
        }
    }

    /// <summary>Dzienniki, których nie trzyma żaden działający program, od najstarszego. Skończone i nieczytelne znikają.</summary>
    public static List<UnfinishedTransfer> Find()
    {
        var found = new List<UnfinishedTransfer>();
        if (!Directory.Exists(TransferJournal.Folder)) return found;
        foreach (var path in Directory.GetFiles(TransferJournal.Folder, "*.jsonl").Order(StringComparer.Ordinal))
        {
            if (Load(path) is not { } unfinished) continue;
            if (unfinished.Ended) unfinished.Forget();
            else found.Add(unfinished);
        }
        return found;
    }

    /// <summary>Null: zajęty przez działający program, nieczytelny albo pusty (ten od razu znika).</summary>
    public static UnfinishedTransfer? Load(string path)
    {
        try
        {
            List<TransferJournal.Line> lines;
            using (var file = TransferJournal.Open(path, FileMode.Open)) lines = TransferJournal.Read(file);
            if (lines.Count > 0 && lines[0].Header is { Version: 1 } header)
                return new UnfinishedTransfer(path, lines, header.Boot != TransferJournal.BootId());
            if (lines.Count == 0) TransferJournal.TryDelete(path); // program padł, zanim zapisał, co ma robić
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Co zostało do zrobienia. Pliki, które już są w celu, nie kopiują się drugi raz, a duży plik idzie dalej od miejsca
    /// przerwania, jeśli oryginał się nie zmienił. Konflikty, o które użytkownik był już pytany, mają jego odpowiedź;
    /// nowe mają <see cref="TransferStep.IsDecided"/> równe false.
    /// </summary>
    public TransferPlan Plan(CancellationToken ct)
    {
        if (!Directory.Exists(TargetDir)) throw new DirectoryNotFoundException(L.T($"Folder docelowy „{TargetDir}” jest niedostępny. Podłącz dysk i spróbuj ponownie."));
        var finished = _completed.Select(s => s.Source).ToHashSet(StringComparer.Ordinal);
        // Zniknęły ze źródła, bo zostały przeniesione: to nie jest „już nie istnieje”.
        var moved = finished.Concat(_completed.SelectMany(s => s.RemovedFolders.Select(f => f.Path))).ToHashSet(StringComparer.Ordinal);
        var sources = Sources.Where(s => IsMove ? PathUtil.Exists(s) || !moved.Any(m => PathUtil.IsSameOrInside(m, s)) : !finished.Contains(s)).ToList();
        var plan = Transfer.Plan(sources, TargetDir, IsMove, ct, leaveMounted: _header.LeaveMounted);

        var made = new Dictionary<string, (CreatedItem Item, bool Doubtful)>(StringComparer.Ordinal);
        foreach (var i in _items.Where(i => !i.Item.IsDirectory)) made[i.Item.Source] = i;
        if (!IsMove) plan.Steps.RemoveAll(s => finished.Contains(s.Source));
        foreach (var step in plan.Steps)
        {
            if (step.Refusal != null || step.IsDirectory) continue;
            if (made.TryGetValue(step.Source, out var ours) && FileStamp.Of(ours.Item.Path) is { } now && Transfer.Unchanged(ours.Item, now))
            {
                step.Already = ours.Item;
                step.Verify = ours.Doubtful;
                step.Replaced = Replaced(ours.Item);
            }
            else if (!step.IsConflict) continue;
            else if (_header.Choices.TryGetValue(step.Dest, out var choice)) step.Choice = choice;
            else if (SameSizeAndDate(step))
            {
                // Skopiowany, ale program padł, zanim to zapisał.
                step.Already = new CreatedItem(step.Dest, step.Source, false, FsEntry.LinkTarget(step.Dest), FileStamp.Of(step.Dest) ?? default) { Original = FileStamp.Of(step.Source) };
                step.Verify = true;
            }
            else step.IsDecided = false;
        }
        // Foldery, które powstały, ale nie dostały jeszcze praw i dat oryginału (nadaje się je na końcu).
        var known = plan.NewDirs.Select(d => d.Dest).ToHashSet(StringComparer.Ordinal);
        foreach (var (item, _) in _items.Where(i => i.Item.IsDirectory && Directory.Exists(i.Item.Path) && Directory.Exists(i.Item.Source)))
            if (known.Add(item.Path)) plan.NewDirs.Add((item.Source, item.Path));
        plan.IsResumed = true;
        plan.KeepReplaced = _header.KeepReplaced;
        return plan;
    }

    /// <summary>W miejscu tego elementu był inny, który użytkownik kazał zastąpić: cofnięcie nie może usunąć samej kopii.</summary>
    bool Replaced(CreatedItem item) => _header.Choices.TryGetValue(item.Path, out var choice) && choice == ConflictChoice.Replace;

    static bool SameSizeAndDate(TransferStep s) => s.SourceSize == s.DestSize && s.SourceModified == s.DestModified
        && (FsEntry.LinkTarget(s.Source) == null) == (FsEntry.LinkTarget(s.Dest) == null);

    /// <summary>Nowy dziennik na dalszy ciąg: zna wszystko, co zrobiono do tej pory. Stary znika.</summary>
    public TransferJournal? Continue(TransferPlan plan) => Continue(plan, TransferJournal.Create);

    internal TransferJournal? Continue(TransferPlan plan, Func<TransferJournal.Header, TransferJournal?> create)
    {
        var choices = new Dictionary<string, ConflictChoice>(_header.Choices);
        foreach (var s in plan.Steps.Where(s => s.IsConflict && s.Already == null)) choices[s.Dest] = s.Choice;
        var journal = create(_header with { Choices = choices, Boot = TransferJournal.BootId(), KeepReplaced = plan.KeepReplaced });
        if (journal == null) return null;
        foreach (var step in _completed)
        {
            foreach (var item in step.Created) journal.Item(item);
            journal.Step(step);
        }
        foreach (var (item, _) in _items) journal.Item(item);
        if (_items.Count > 0) journal.Step(new TransferDone(TargetDir, TargetDir, true, false) { Incomplete = true });
        if (_part is { } part)
        {
            journal.Resumable = part;
            journal.Part(part.File.Source, part.File.Dest, part.File.Path);
        }
        if (FilePath.Length > 0) TransferJournal.TryDelete(FilePath);
        return journal;
    }

    /// <summary>To, co już zrobiono, w postaci dla Ctrl+Z (<see cref="Transfer.Undo"/>). Po dokończeniu dochodzi reszta.</summary>
    public List<TransferDone> Steps(bool withUnfinished)
    {
        var steps = _completed.ToList();
        var items = _items.Select(i => i.Item).Where(i => !Replaced(i)).ToList();
        if (withUnfinished && items.Count > 0)
            steps.Add(new TransferDone(items[0].Source, items[0].Path, items[0].IsDirectory, false) { Created = items, SourceKept = IsMove });
        return steps;
    }

    /// <summary>To samo po dalszym ciągu <paramref name="now"/>, także przerwanym, zanim doszedł do wszystkich plików z poprzedniego razu.</summary>
    public List<TransferDone> StepsWith(TransferResult now)
    {
        var steps = _completed.ToList();
        var again = now.Completed.SelectMany(s => s.Created.Select(i => i.Path).Concat(s.CreatedFolders.Select(f => f.Path))).ToHashSet(StringComparer.Ordinal);
        var left = !now.Cancelled ? [] : _items.Select(i => i.Item).Where(i => !again.Contains(i.Path) && !Replaced(i)).ToList();
        if (left.Count > 0) steps.Add(new TransferDone(left[0].Source, left[0].Path, left[0].IsDirectory, false) { Created = left, SourceKept = IsMove });
        steps.AddRange(now.Completed);
        return steps;
    }

    /// <summary>Zostaje tak, jak jest: znika dziennik i niedokończony plik tymczasowy.</summary>
    public void Forget()
    {
        if (_part?.File.Path is { } part && part.EndsWith(FileCopy.PartSuffix, StringComparison.Ordinal)) TransferJournal.TryDelete(part);
        TransferJournal.TryDelete(FilePath);
    }
}
