using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Okno raportu dla LLM bez okna - wspólne dla Linuksa i Windows: dane z analizy zebrane raz, układanie tekstu po zmianie
/// opcji (wygrywa ostatnia), szukanie duplikatów na życzenie. Metody wołać z wątku okna; praca idzie w tle.
/// </summary>
public sealed class DiskReportSession(DiskUsageScanner scanner, DiskNode root) : IDisposable
{
    readonly CancellationTokenSource _closed = new();
    readonly SemaphoreSlim _one = new(1, 1);
    DiskReport? _report;
    int _version;
    CancellationTokenSource? _search;

    public DiskNode Root => root;

    /// <summary>Znalezione duplikaty; null = nie szukano albo przerwano.</summary>
    public IReadOnlyList<DuplicateGroup>? Duplicates { get; private set; }
    /// <summary>Trwające szukanie duplikatów (postęp do pokazania w oknie).</summary>
    public DuplicateFinder? Finder { get; private set; }

    /// <summary>Proponowana nazwa pliku - bez nazwy folderu, bo ta też może być prywatna.</summary>
    public static string FileName(DateTime now) => L.T($"zajetosc-{now:yyyy-MM-dd}.md");

    /// <summary>Tekst raportu; null, gdy w międzyczasie poproszono o nowszy albo okno zamknięto.</summary>
    public async Task<string?> RenderAsync(DiskReportSettings settings, bool duplicates)
    {
        int version = ++_version;
        var options = new DiskReportOptions
        {
            MaxChars = settings.MaxChars,
            TreeDepth = settings.TreeDepth,
            Anonymize = settings.Anonymize,
            Duplicates = duplicates ? Duplicates : null,
        };
        var ct = _closed.Token;
        try
        {
            await _one.WaitAsync(ct);
            try
            {
                if (version != _version) return null;
                var text = await Task.Run(() =>
                {
                    // Usunięcie albo ponowne skanowanie w oknie analizy zmienia to samo drzewo - dane zbieramy wtedy od nowa.
                    if (_report is not { IsCurrent: true }) _report = DiskReport.Analyze(root, DiskReportContext.Current(scanner, root), ct);
                    return _report.Render(options);
                }, ct);
                return version == _version ? text : null;
            }
            finally { _one.Release(); }
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>Szuka duplikatów od <see cref="DiskReport.DuplicateMinSize"/>; false = przerwano.</summary>
    public async Task<bool> FindDuplicatesAsync()
    {
        StopDuplicates();
        var search = _search = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        var finder = Finder = new DuplicateFinder(new[] { root.FullPath }, new DuplicateOptions { MinSize = DiskReport.DuplicateMinSize });
        try
        {
            var groups = await finder.RunAsync(search.Token);
            if (search.IsCancellationRequested) return false;
            Duplicates = groups;
            return true;
        }
        finally
        {
            if (ReferenceEquals(Finder, finder)) Finder = null;
        }
    }

    public void StopDuplicates()
    {
        _search?.Cancel();
        _search = null;
    }

    /// <summary>Postęp szukania duplikatów jako tekst do okna - z przypomnieniem, że podgląd ich jeszcze nie ma.</summary>
    public string ProgressText
    {
        get
        {
            if (Finder?.Progress is not { } p) return "";
            var stage = p.Stage switch
            {
                DuplicateStage.Listing => L.T($"Szukam plików… {p.Files:N0} · {p.Elapsed:m\\:ss}"),
                DuplicateStage.Prefix => L.T($"Porównuję początki plików o tym samym rozmiarze… {p.Hashed:N0} z {p.Candidates:N0} · {p.Elapsed:m\\:ss}"),
                _ => L.T($"Liczę SHA-256 całych plików… {Fmt.Size(p.BytesHashed)} z {Fmt.Size(p.BytesToHash)} · {p.Elapsed:m\\:ss}"),
            };
            return stage + " · " + L.T("raport jeszcze bez duplikatów (odznaczenie przerywa)");
        }
    }

    // ---------------------------------------------------------------- teksty wspólne dla obu okien

    public static string Intro => L.T("Tekst do wklejenia w Claude albo inny model językowy (LLM), który na jego podstawie zaproponuje porządki. Program nigdzie go nie wysyła. Raport zawiera nazwy plików i folderów, ale nie ich treść - obejrzyj go przed wklejeniem albo włącz anonimizację nazw.");
    public static string LimitText(int chars) => L.T($"{chars / 1000} tys. znaków");
    public static string DepthText(int depth) => $"{depth} {L.Pl(depth, "poziom", "poziomy", "poziomów")}";
    public static string LengthText(string report) => $"{report.Length:N0} {L.Pl(report.Length, "znak", "znaki", "znaków")}";

    public void Dispose()
    {
        // Bez Dispose na źródłach: praca w tle może jeszcze pytać o ich tokeny.
        _version++;
        _closed.Cancel();
    }
}
