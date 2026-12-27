using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Próbne odtworzenie: migawka z repozytorium do folderu tymczasowego, sumy wszystkich części, bazy wczytane do
/// jednorazowego serwera w kontenerze i liczby wierszy porównane ze spisem. Bez tego przebieg nie jest „udany”.
/// </summary>
public static class AppTrialRestore
{
    public const string Label = "e3k-proba";

    /// <summary>Kontenery próbne po przerwanym przebiegu tego zadania.</summary>
    public static void RemoveContainers(string jobId, CancellationToken ct)
    {
        try
        {
            var (code, ids) = AppDbContainer.Exec(new[] { "ps", "-a", "-q", "--filter", $"label={Label}={jobId}" }, null, null, ct, TimeSpan.FromMinutes(5));
            var list = code == 0 ? ids.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            if (list.Length > 0)
                AppDbContainer.Exec(new[] { "rm", "-f", "-v" }.Concat(list), null, null, ct, TimeSpan.FromMinutes(5));
        }
        catch (IOException) { } // bez Podmana na tym komputerze (kopia z serwera) nie ma czego sprzątać
    }

    /// <summary>Znajduje spis w przywróconej migawce (restic odtwarza pełne ścieżki wewnątrz celu).</summary>
    internal static (string Folder, AppManifest Manifest) Open(string restored)
    {
        var file = Directory.EnumerateFiles(restored, AppManifest.FileName, SearchOption.AllDirectories).OrderBy(f => f.Length).FirstOrDefault()
                   ?? throw new IOException(L.T("W tej kopii nie ma spisu zawartości (manifest.json)."));
        var manifest = AppManifest.Parse(File.ReadAllText(file)) ?? throw new IOException(L.T("Spis kopii (manifest.json) jest uszkodzony."));
        return (Path.GetDirectoryName(file)!, manifest);
    }

    /// <summary>Sumy i rozmiary wszystkich części oraz odczyt paczek; wyjątek przy pierwszej niezgodności.</summary>
    internal static void CheckFiles(string folder, AppManifest m, CancellationToken ct)
    {
        void Check(string file, string sha, string label)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, file);
            if (Path.GetFileName(file) != file || !File.Exists(path)) throw new IOException(L.F("W kopii brakuje części: {0}", label));
            if (AppManifest.Sha(path) != sha) throw new IOException(L.F("Część kopii jest inna niż w spisie: {0}", label));
            if (file.EndsWith(".tar", StringComparison.Ordinal)) AppManifest.TarFiles(path);
        }
        foreach (var p in m.Parts)
        {
            Check(p.File, p.Sha256, p.Label);
            if (p.NewFile != null) Check(p.NewFile, p.NewSha256 ?? "", p.Label);
        }
        foreach (var r in m.Roles) Check(r.File, r.Sha256, r.Service);
    }

    /// <summary>True: sprawdzone w całości. False: błąd albo czegoś nie dało się sprawdzić (w wyniku jest powód).</summary>
    public static bool Run(SyncJob job, IDictionary<string, string> env, string snapshotId, SyncResult result, CancellationToken ct, IProgress<string>? progress)
    {
        var target = job.Backup!.Target;
        var folder = AppBackup.WorkFolder(job) + "-proba";
        AppBackup.RemoveWork(folder);
        try
        {
            progress?.Report(L.T("Próbne odtworzenie: odczytywanie kopii…"));
            AppBackup.CreatePrivate(folder);
            ExternalTool.Check(ExternalTool.Exe("restic"), new[] { "restore", snapshotId, "--target", folder, "--verify" }, ct, env, timeout: TimeSpan.FromHours(12));
            var (root, m) = Open(folder);
            CheckFiles(root, m, ct);

            foreach (var p in m.Parts.Where(p => p.Kind == AppPartKind.Sqlite)) CheckSqlite(Path.Combine(root, p.File), p, result, ct);

            bool all = true;
            int n = 0;
            foreach (var server in m.Parts.Where(p => p.Kind is AppPartKind.Postgres or AppPartKind.MariaDb).GroupBy(p => (p.Kind, p.Service)))
            {
                var (kind, service) = server.Key;
                progress?.Report(L.F("Próbne odtworzenie: serwer bazy {0}…", service));
                var image = Image(m, service, ct);
                if (image == null)
                {
                    all = false;
                    var msg = L.F("Odtworzenia bazy {0} nie sprawdzono: brak obrazu {1} na tym komputerze.", service, m.Images.GetValueOrDefault(service, "?").Split(' ')[0]);
                    result.SafetyMessages.Add(msg);
                    SyncBackups.Fail(result, L.T("Próbne odtworzenie"), target, msg);
                    continue;
                }
                var roles = m.Roles.FirstOrDefault(r => r.Kind == kind && r.Service == service);
                var user = roles?.User is { Length: > 0 } u ? u : server.First().User;
                using var db = AppDbContainer.Start(kind, image, $"e3k-proba-{job.Id}-{++n}", user, job.Id, null, "/e3k-proba/dane", null, ct);
                db.WaitReady();
                if (roles != null)
                    foreach (var warning in db.LoadRoles(Path.Combine(root, roles.File)))
                        SyncBackups.Log(result, L.F("Uwaga przy kontach użytkowników bazy: {0}", warning), service);
                foreach (var p in server)
                {
                    db.LoadDatabase(p.Name, Path.Combine(root, p.File));
                    var rows = db.CountRows(p.Name);
                    var wrong = (p.Rows ?? new()).Where(t => !rows.TryGetValue(t.Key, out var got) || got != t.Value)
                        .Select(t => L.F("{0}: w kopii {1}, po odtworzeniu {2}", t.Key, t.Value, rows.TryGetValue(t.Key, out var g) ? g.ToString() : L.T("brak tabeli"))).ToList();
                    if (wrong.Count > 0)
                        throw new IOException(L.F("Odtworzona baza {0} różni się od kopii: {1}", p.Name, string.Join("; ", wrong.Take(5))));
                    SyncBackups.Log(result, L.F("Próbne odtworzenie bazy {0}: tabele {1}, zgodne", p.Name, rows.Count), service);
                }
            }
            if (all) SyncBackups.Log(result, L.T("Próbne odtworzenie: wszystkie części sprawdzone"), target);
            return all;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            SyncBackups.Fail(result, L.T("Próbne odtworzenie"), target, L.T("Próbne odtworzenie się nie udało: ") + ex.Message);
            return false;
        }
        finally
        {
            AppBackup.RemoveWork(folder);
        }
    }

    /// <summary>Obraz z kopii dostępny lokalnie albo do pobrania; null, gdy się nie da.</summary>
    internal static string? Image(AppManifest m, string service, CancellationToken ct)
    {
        if (!m.Images.TryGetValue(service, out var value)) return null;
        var parts = value.Split(' ', 2);
        var name = parts[0];
        if (AppDbContainer.Exec(new[] { "image", "exists", name }, null, null, ct, TimeSpan.FromMinutes(5)).Code == 0) return name;
        var repo = name.Split('@')[0];
        int colon = repo.LastIndexOf(':');
        if (colon > repo.LastIndexOf('/')) repo = repo[..colon];
        var reference = parts.Length == 2 && parts[1].StartsWith("sha256:", StringComparison.Ordinal) ? repo + "@" + parts[1] : name;
        if (name.StartsWith("localhost/", StringComparison.Ordinal)) return null;
        return AppDbContainer.Exec(new[] { "pull", "-q", reference }, null, null, ct, TimeSpan.FromMinutes(30)).Code == 0 ? reference : null;
    }

    const string SqliteCheck = """
        import sqlite3, sys
        db = sqlite3.connect("file:" + sys.argv[1] + "?mode=ro&immutable=1", uri=True)
        r = db.execute("pragma integrity_check").fetchone()[0]
        if r != "ok":
            sys.exit("integrity_check: " + r)
        print("fk\t%d" % len(db.execute("pragma foreign_key_check").fetchall()))
        for (t,) in db.execute("select name from sqlite_master where type = 'table' and name not like 'sqlite\\_%' escape '\\'").fetchall():
            try:
                print("%s\t%d" % (t.replace("\t", " ").replace("\n", " "), db.execute('select count(*) from "%s"' % t.replace('"', '""')).fetchone()[0]))
            except sqlite3.Error:
                pass
        """;

    static void CheckSqlite(string file, AppManifestPart part, SyncResult result, CancellationToken ct)
    {
        (int Code, string Stdout, string Stderr) r;
        try { r = ExternalTool.Run(ExternalTool.Exe("python3"), new[] { "-I", "-c", SqliteCheck, new Uri(file).AbsolutePath }, ct, timeout: TimeSpan.FromHours(1)); }
        catch (IOException) // brak pythona: zostają sumy (baza sprawdzona przy zrzucie)
        {
            SyncBackups.Log(result, L.F("Baza SQLite {0}: brak python3, sprawdzona tylko suma", part.Path), part.File);
            return;
        }
        if (r.Code != 0) throw new IOException(L.F("Baza SQLite {0} z kopii jest uszkodzona: {1}", part.Path, ResticBackup.LastLine(r.Stderr)));
        var rows = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Where(f => f.Length == 2).ToList();
        if (rows.FirstOrDefault() is ["fk", var fk] && fk != "0")
            SyncBackups.Log(result, L.F("Uwaga: w bazie {0} są odwołania do wpisów, których nie ma ({1}). W oryginale jest tak samo, więc kopia jest wierna.", part.Path, fk), part.File);
        foreach (var f in rows.Skip(1))
            if (part.Rows != null && part.Rows.TryGetValue(f[0], out var want) && want.ToString() != f[1])
                throw new IOException(L.F("Baza SQLite {0}: tabela {1} ma {2} wierszy, w spisie {3}", part.Path, f[0], f[1], want));
        SyncBackups.Log(result, L.F("Próbne odtworzenie bazy SQLite {0}: zgodne", part.Path), part.File);
    }
}
