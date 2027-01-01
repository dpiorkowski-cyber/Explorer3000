using System.ComponentModel;

namespace Explorer3000.Services;

/// <summary>Jeden plik z okna „Pliki już istnieją”: ten kopiowany, ten na miejscu i wybór, co zrobić.</summary>
public sealed class ConflictRow : INotifyPropertyChanged
{
    /// <summary>FAT i część serwerów zapisuje datę co 2 sekundy: tyle różnicy to jeszcze ta sama data.</summary>
    static readonly TimeSpan SameDate = TimeSpan.FromSeconds(2);

    readonly Action _changed;
    ConflictChoice _choice;

    internal ConflictRow(TransferStep step, string targetDir, Action changed)
    {
        Step = step;
        _changed = changed;
        _choice = step.Choice;
        Name = PathUtil.Printable(Path.GetRelativePath(targetDir, step.Dest));
        bool sameDate = (step.SourceModified - step.DestModified).Duration() < SameDate;
        SourceNewer = !sameDate && step.SourceModified > step.DestModified;
        DestNewer = !sameDate && !SourceNewer;
        SourceDate = Fmt.When(step.SourceModified);
        DestDate = Fmt.When(step.DestModified);
        SourceSize = Fmt.Size(step.SourceSize);
        DestSize = Fmt.Size(step.DestSize) + (sameDate && step.SourceSize == step.DestSize ? L.T(" · ta sama data i rozmiar") : "");
    }

    internal TransferStep Step { get; }
    public string Name { get; }
    public string SourceDate { get; }
    public string SourceSize { get; }
    public string DestDate { get; }
    public string DestSize { get; }
    public bool SourceNewer { get; }
    public bool DestNewer { get; }
    /// <summary>Dopisek przy dacie nowszego z dwóch plików, przy drugim pusty.</summary>
    public string SourceMark => SourceNewer ? L.T(" · nowszy") : "";
    public string DestMark => DestNewer ? L.T(" · nowszy") : "";

    /// <summary>Numer na liście „Zastąp / Pomiń / Zachowaj oba”.</summary>
    public int Choice
    {
        get => (int)_choice;
        set
        {
            if (value < 0 || value == (int)_choice) return; // -1: lista wyboru traci pozycję, gdy wiersz się przewija
            _choice = (ConflictChoice)value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Choice)));
            _changed();
        }
    }

    internal ConflictChoice Chosen => _choice;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Czy stare wersje mają dokąd pójść i ile jest miejsca na dysku docelowym.</summary>
/// <param name="Limit">Ile najwyżej mieści kosz tego dysku (Windows). Większy plik system kasuje od razu.</param>
public sealed record TrashRoom(bool Exists, long Free, long Total, long? Limit = null)
{
    public static readonly TrashRoom None = new(false, 0, 0);
}

/// <summary>Treść okna „Pliki już istnieją”, wspólna dla obu systemów: tabela, przycisk i przełącznik kosza.</summary>
public sealed class ConflictTable
{
    readonly TrashRoom _room;
    readonly long _others;
    readonly bool _instant;
    readonly bool _wanted;
    bool? _own; // co użytkownik sam kliknął
    bool _many; // zmiana wszystkich naraz: jedno przeliczenie na końcu

    /// <param name="wanted">Ustawienie programu „Zastąpione pliki”.</param>
    /// <param name="others">Bajty pozostałych elementów operacji, tych bez pytania.</param>
    /// <param name="instant">Przeniesienie w obrębie dysku: nowe pliki nie zajmują dodatkowego miejsca.</param>
    public ConflictTable(IReadOnlyList<TransferStep> conflicts, int total, string targetDir, TrashRoom room, bool wanted, long others = 0, bool instant = false)
    {
        (_room, _wanted, _others, _instant) = (room, wanted, others, instant);
        Intro = TransferWords.Conflicts(conflicts.Count, total, PathUtil.DisplayName(targetDir));
        Rows = conflicts.Select(s => new ConflictRow(s, targetDir, Update)).ToList();
        Update();
    }

    public string Intro { get; }
    public IReadOnlyList<ConflictRow> Rows { get; }
    public event Action? Changed;

    /// <summary>Przycisk mówi, co zrobi: „Zastąp 1, pomiń 2”.</summary>
    public string Action { get; private set; } = "";
    /// <summary>Najdłuższy napis przycisku przy tylu plikach.</summary>
    public string LongestAction => Say(Rows.Count, Rows.Count, Rows.Count);

    public bool Keep { get; private set; }
    public bool CanKeep { get; private set; }
    public string KeepText { get; private set; } = "";
    /// <summary>Żółty: stare wersje miały trafić do kosza, ale się nie da, albo zajmą dużo.</summary>
    public bool KeepWarns { get; private set; }

    /// <summary>„Dla wszystkich”.</summary>
    public void SetAll(ConflictChoice choice) => SetAll(_ => choice);

    /// <summary>„Dla wszystkich: Zastąp tylko starsze”.</summary>
    public void ReplaceOlder() => SetAll(r => r.SourceNewer ? ConflictChoice.Replace : ConflictChoice.Skip);

    void SetAll(Func<ConflictRow, ConflictChoice> pick)
    {
        _many = true;
        foreach (var r in Rows) r.Choice = (int)pick(r);
        _many = false;
        Update();
    }

    /// <summary>Kliknięcie przełącznika: od tej chwili program sam go nie zmienia.</summary>
    public void SetKeep(bool keep)
    {
        _own = keep;
        Update();
    }

    /// <summary>Zapisuje wybory w planie.</summary>
    public void Apply(TransferPlan plan)
    {
        foreach (var r in Rows) r.Step.Choice = r.Chosen;
        plan.KeepReplaced = Keep;
    }

    void Update()
    {
        if (_many) return;
        int replace = 0, skip = 0, both = 0;
        long old = 0, incoming = _others;
        foreach (var r in Rows)
        {
            if (r.Chosen != ConflictChoice.Skip && !_instant) incoming += r.Step.SourceSize;
            switch (r.Chosen)
            {
                case ConflictChoice.Replace:
                    replace++;
                    old += r.Step.DestSize;
                    break;
                case ConflictChoice.Skip: skip++; break;
                default: both++; break;
            }
        }
        Action = Say(replace, skip, both);
        long left = _room.Free - incoming;
        // Mały dysk zapychają duże pliki; kilka dokumentów nie robi różnicy nawet na pełnym.
        bool tight = left < _room.Total / 10 && old > left / 100;
        bool over = _room.Limit is { } limit && old > limit;
        CanKeep = replace > 0 && _room.Exists && left >= 0 && !over;
        Keep = CanKeep && (_own ?? _wanted && !tight);
        KeepWarns = CanKeep ? tight && (Keep || _own == null && _wanted) : replace > 0 && _wanted; // chciał je zachować, a przepadną
        KeepText = replace == 0 ? L.T("Żaden plik nie będzie zastąpiony.")
            : !_room.Exists ? L.T("W tym miejscu nie ma kosza. Stare wersje przepadną.")
            : left < 0 ? L.T($"Nie ma na nie miejsca: nowe pliki zajmą {Fmt.Size(incoming)}, a wolne jest {Fmt.Size(_room.Free)}. Stare wersje przepadną.")
            : over ? L.T($"Kosz tego dysku mieści {Fmt.Size(_room.Limit ?? 0)}, a stare wersje mają {Fmt.Size(old)}. Przepadną.")
            : Keep && tight ? L.T($"Zajmą {Fmt.Size(old)}, a wolnego zostanie {Fmt.Size(left)}. Ctrl+Z je przywróci.")
            : Keep ? L.T($"Zajmą {Fmt.Size(old)} z {Fmt.Size(_room.Free)} wolnych. Ctrl+Z je przywróci.")
            : KeepWarns ? L.T($"Zajęłyby {Fmt.Size(old)}, a wolnego zostałoby {Fmt.Size(left)}, dlatego wyłączone. Możesz włączyć.")
            : L.T($"Stare wersje przepadną. W koszu zajęłyby {Fmt.Size(old)} z {Fmt.Size(_room.Free)} wolnych.");
        Changed?.Invoke();
    }

    static string Say(int replace, int skip, int both)
    {
        var parts = new List<string>();
        if (replace > 0) parts.Add(L.T($"zastąp {replace:N0}"));
        if (skip > 0) parts.Add(L.T($"pomiń {skip:N0}"));
        if (both > 0) parts.Add(L.T($"zachowaj oba {both:N0}"));
        var text = string.Join(", ", parts);
        return text.Length == 0 ? "" : char.ToUpper(text[0]) + text[1..];
    }

    /// <summary>
    /// Ile miejsca zajmą pozostałe elementy operacji. Liczenie dużych folderów trwa, a okno ma się pokazać od razu:
    /// po upływie <paramref name="patience"/> wystarcza to, co wiadomo o samych konfliktach.
    /// </summary>
    public static async Task<long> OthersAsync(TransferPlan plan, IReadOnlyList<TransferStep> conflicts, TimeSpan patience, CancellationToken ct)
    {
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(ct);
        enough.CancelAfter(patience);
        try
        {
            var all = await Task.Run(() => Transfer.Measure(plan, enough.Token), CancellationToken.None).ConfigureAwait(false);
            return Math.Max(0, all.Bytes - conflicts.Where(s => s.Choice != ConflictChoice.Skip).Sum(s => s.SourceSize));
        }
        catch (OperationCanceledException) { return 0; }
    }
}
