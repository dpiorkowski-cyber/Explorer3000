using System.Diagnostics;
using System.Text;

namespace Explorer3000.Core.Tests;

// Audyt 2026-12: szukanie błędów maszynowo. Losowy przypadek powstaje z ciągu „rzutów kostką” (Dice); ten sam
// ciąg daje zawsze ten sam przypadek, więc porażkę da się powtórzyć z ziarna, a przypadek zmniejszyć, skracając
// i zerując sam ciąg rzutów (bez osobnego kodu zmniejszania dla każdego rodzaju testu).
//
// Szybka wersja (stałe ziarna) idzie z każdym przebiegiem testów. Długie szukanie:
//   E3K_AUDIT_SECONDS=600 E3K_AUDIT_SEED=1000000 E3K_AUDIT_OUT=/sciezka dotnet test --no-build --filter ~AuditTransfer
// Powtórzenie jednego przypadku: E3K_AUDIT_SEED=123 E3K_AUDIT_RUNS=1 albo E3K_AUDIT_REPLAY=3,0,1,...

/// <summary>
/// Źródło losowych wyborów. Tryb losowy (z ziarna) zapisuje każdy rzut; tryb powtórki odczytuje zapisany ciąg
/// (po jego końcu same zera). Generatory piszemy tak, żeby 0 znaczyło „najprostsze”: zwykła nazwa, zwykły plik,
/// koniec listy - wtedy zmniejszanie ciągu rzutów zmniejsza przypadek.
/// </summary>
public sealed class Dice
{
    ulong _state;
    readonly int[]? _replay;
    int _pos;

    /// <summary>Wykonane rzuty (po normalizacji) - to jest zapis przypadku.</summary>
    public List<int> Taken { get; } = new();

    public Dice(ulong seed) => _state = seed * 0x9E3779B97F4A7C15UL + 0xD1B54A32D192ED03UL;

    public Dice(IReadOnlyList<int> replay) => _replay = replay.ToArray();

    ulong NextU64()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Liczba z zakresu 0..n-1 (dla n ≤ 1 zawsze 0, bez rzutu).</summary>
    public int Next(int n)
    {
        if (n <= 1) return 0;
        int v;
        if (_replay != null)
        {
            v = _pos < _replay.Length ? _replay[_pos] : 0;
            _pos++;
            if (v < 0) v = 0;
            if (v >= n) v %= n;
        }
        else v = (int)(NextU64() % (ulong)n);
        Taken.Add(v);
        return v;
    }

    /// <summary>Prawda z prawdopodobieństwem <paramref name="percent"/> %; rzut 0 = fałsz.</summary>
    public bool Chance(int percent) => Next(100) >= 100 - percent;

    public int Range(int min, int max) => min + Next(max - min + 1);

    public T Pick<T>(IReadOnlyList<T> items) => items[Next(items.Count)];

    public T OneOf<T>(params T[] items) => items[Next(items.Length)];

    /// <summary>
    /// Pętla „jeszcze jeden?”: po <paramref name="min"/> obowiązkowych każdy kolejny z prawdopodobieństwem
    /// <paramref name="morePercent"/> %. Lepsza od losowania liczby elementów: usunięcie z ciągu rzutów jednego
    /// elementu razem z jego „tak” nie przesuwa znaczenia pozostałych.
    /// </summary>
    public IEnumerable<int> Many(int min, int max, int morePercent = 70)
    {
        for (int i = 0; i < max; i++)
        {
            if (i >= min && !Chance(morePercent)) yield break;
            yield return i;
        }
    }

    public byte[] Bytes(int count)
    {
        var b = new byte[count];
        for (int i = 0; i < count; i++) b[i] = (byte)Next(256);
        return b;
    }
}

/// <summary>Czytelny zapis przypadku: co powstało i co wykonano. Trafia do komunikatu o porażce.</summary>
public sealed class Trace
{
    public List<string> Lines { get; } = new();

    public void Add(string line) => Lines.Add(line);

    public override string ToString() => string.Join("\n", Lines.Select(l => "  " + l));

    /// <summary>Nazwa w cudzysłowie, znaki niewidoczne i spoza ASCII jako \uXXXX - da się wkleić do testu w C#.</summary>
    public static string Q(string? s)
    {
        if (s == null) return "null";
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ' || c > '~') sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        if (s.Length > 60 && s.Distinct().Count() <= 3) return $"\"{Q(s[..8]).Trim('"')}…\"(dł. {s.Length} zn., {Encoding.UTF8.GetByteCount(s)} B)";
        return sb.Append('"').ToString();
    }
}

/// <summary>Złamany niezmiennik. <see cref="Id"/> = krótka stała nazwa niezmiennika (po niej zmniejszanie
/// rozpoznaje „ten sam błąd”, a długie szukanie liczy różne błędy).</summary>
public sealed class AuditFailure(string id, string message) : Exception($"[{id}] {message}")
{
    public string Id { get; } = id;
}

/// <summary>
/// Znane, jeszcze nienaprawione znaleziska: generator omija ich wyzwalacze, żeby szukanie szło dalej i szybkie
/// testy były zielone. Każde ma osobny test „AuditFinding…”, który dziś pada. Po naprawie usuń wpis stąd -
/// szybkie testy zaczną sprawdzać także ten przypadek. E3K_AUDIT_ALL=1 wyłącza omijanie (wszystko naraz).
/// </summary>
public static class AuditKnown
{
    static readonly HashSet<string> Open = new(StringComparer.Ordinal);
    static readonly bool All = Environment.GetEnvironmentVariable("E3K_AUDIT_ALL") == "1";

    /// <summary>Rejestruje znane znalezisko (wołane ze statycznych konstruktorów klas Audit…Tests).</summary>
    public static void Register(params string[] ids)
    {
        lock (Open) foreach (var id in ids) Open.Add(id);
    }

    /// <summary>Czy znalezisko jest nadal otwarte (generator ma omijać jego wyzwalacz).</summary>
    public static bool IsOpen(string id)
    {
        if (All) return false;
        lock (Open) return Open.Contains(id);
    }
}

public static class Fuzz
{
    static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    /// <summary>Tryb długiego szukania (ustawione E3K_AUDIT_SECONDS).</summary>
    public static bool LongMode => Env("E3K_AUDIT_SECONDS") != null;

    /// <summary>
    /// Uruchamia <paramref name="body"/> na kolejnych ziarnach. Domyślnie <paramref name="fastSeeds"/> stałych
    /// ziaren (szybka wersja w repo). Zmienne środowiskowe: E3K_AUDIT_SEED (pierwsze ziarno), E3K_AUDIT_RUNS
    /// (liczba ziaren), E3K_AUDIT_SECONDS (szukaj przez tyle sekund, nie przerywaj na pierwszej porażce, różne
    /// błędy zapisuj do E3K_AUDIT_OUT), E3K_AUDIT_REPLAY (ciąg rzutów po przecinku).
    /// </summary>
    public static void Run(string area, int fastSeeds, Action<Dice, Trace> body)
    {
        if (Env("E3K_AUDIT_REPLAY") is { } replay)
        {
            var choices = replay.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
            var trace = new Trace();
            try { body(new Dice(choices), trace); }
            catch (Exception ex) { throw new Xunit.Sdk.XunitException(Describe(area, null, choices, trace, ex, 0)); }
            return;
        }

        ulong first = Env("E3K_AUDIT_SEED") is { } s ? ulong.Parse(s) : StableSeed(area);
        double seconds = Env("E3K_AUDIT_SECONDS") is { } sec ? double.Parse(sec, System.Globalization.CultureInfo.InvariantCulture) : 0;
        long runs = Env("E3K_AUDIT_RUNS") is { } r ? long.Parse(r) : seconds > 0 ? long.MaxValue : fastSeeds;
        string? outDir = Env("E3K_AUDIT_OUT");
        if (outDir != null) Directory.CreateDirectory(outDir);

        var sw = Stopwatch.StartNew();
        var seen = new Dictionary<string, int>();
        var reports = new List<string>();
        long done = 0;
        for (long i = 0; i < runs; i++)
        {
            if (seconds > 0 && sw.Elapsed.TotalSeconds >= seconds) break;
            ulong seed = first + (ulong)i;
            var dice = new Dice(seed);
            var trace = new Trace();
            done++;
            try
            {
                body(dice, trace);
            }
            catch (Exception ex)
            {
                var key = KeyOf(ex);
                seen[key] = seen.GetValueOrDefault(key) + 1;
                if (seen[key] > 1) continue; // ten sam niezmiennik już zgłoszony w tym przebiegu
                var (choices, minTrace, minEx, tries) = Shrink(dice.Taken, key, body, trace, ex);
                var text = Describe(area, seed, choices, minTrace, minEx, tries);
                reports.Add(text);
                if (outDir != null)
                    File.WriteAllText(Path.Combine(outDir, $"{area}-{Safe(key)}-{seed}.txt"), text + "\n\n--- pierwotny przypadek (przed zmniejszeniem) ---\n" + trace + "\n" + ex);
                if (seconds <= 0) break; // szybka wersja: pierwsza porażka wystarczy
            }
            if (outDir != null && (done % 200 == 0)) WriteStats(outDir, area, first, done, sw, seen);
        }
        if (outDir != null) WriteStats(outDir, area, first, done, sw, seen);
        if (reports.Count > 0)
            throw new Xunit.Sdk.XunitException(string.Join("\n\n==========\n\n", reports)
                + (seen.Count > 0 ? "\n\nliczba porażek według niezmiennika: " + string.Join(", ", seen.Select(kv => $"{kv.Key}×{kv.Value}")) : ""));
    }

    static void WriteStats(string outDir, string area, ulong first, long done, Stopwatch sw, Dictionary<string, int> seen)
    {
        try
        {
            File.WriteAllText(Path.Combine(outDir, $"{area}-{first}.stats"),
                $"obszar={area} pierwsze_ziarno={first} przebiegi={done} sekundy={sw.Elapsed.TotalSeconds:F0} porażki={string.Join(",", seen.Select(kv => $"{kv.Key}×{kv.Value}"))}\n");
        }
        catch { }
    }

    static string Safe(string key) => new(key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').Take(60).ToArray());

    /// <summary>Stałe ziarno z nazwy obszaru (FNV-1a; string.GetHashCode zmienia się między procesami).</summary>
    public static ulong StableSeed(string area)
    {
        ulong h = 14695981039346656037UL;
        foreach (var c in area)
        {
            h ^= c;
            h *= 1099511628211UL;
        }
        return h % 1_000_000_000UL;
    }

    static string KeyOf(Exception ex) => ex switch
    {
        AuditFailure f => f.Id,
        Xunit.Sdk.XunitException => "assert:" + FirstLine(ex.Message),
        _ => "wyjątek:" + ex.GetType().Name + "@" + (ex.TargetSite?.DeclaringType?.Name ?? "?") + "." + (ex.TargetSite?.Name ?? "?"),
    };

    static string FirstLine(string s) => s.Split('\n')[0].Trim() is var l && l.Length > 80 ? l[..80] : s.Split('\n')[0].Trim();

    /// <summary>Zmniejsza ciąg rzutów, dopóki przypadek pada na tym samym niezmienniku.</summary>
    static (int[] Choices, Trace Trace, Exception Ex, int Tries) Shrink(List<int> start, string key, Action<Dice, Trace> body, Trace trace, Exception ex)
    {
        int maxTries = Env("E3K_AUDIT_SHRINK") is { } m ? int.Parse(m) : 600;
        var limit = TimeSpan.FromSeconds(Env("E3K_AUDIT_SHRINK_SECONDS") is { } t ? double.Parse(t, System.Globalization.CultureInfo.InvariantCulture) : 45);
        var sw = Stopwatch.StartNew();
        var cur = start.ToList();
        var best = (Trace: trace, Ex: ex);
        int tries = 0;

        bool Try(List<int> cand)
        {
            if (tries >= maxTries || sw.Elapsed > limit) return false;
            tries++;
            var d = new Dice(cand);
            var tr = new Trace();
            try
            {
                body(d, tr);
                return false;
            }
            catch (Exception e)
            {
                if (KeyOf(e) != key) return false;
                // Przyjmujemy tylko ciąg krótszy albo leksykograficznie mniejszy (inaczej pętla bez końca).
                var taken = d.Taken;
                if (!Smaller(taken, cur)) return false;
                cur = taken.ToList();
                best = (tr, e);
                return true;
            }
        }

        bool progress = true;
        while (progress && tries < maxTries && sw.Elapsed <= limit)
        {
            progress = false;
            // 1. Usuwanie kawałków (od dużych do pojedynczych rzutów), od końca.
            for (int size = Math.Max(1, cur.Count / 2); size >= 1; size /= 2)
            {
                for (int i = cur.Count - size; i >= 0; i -= Math.Max(1, size / 2))
                {
                    if (i + size > cur.Count) continue;
                    var cand = cur.ToList();
                    cand.RemoveRange(i, size);
                    if (Try(cand)) progress = true;
                }
            }
            // 2. Zerowanie i zmniejszanie pojedynczych rzutów (połowienie przedziału: najmniejsza wartość, która nadal pada).
            for (int i = 0; i < cur.Count; i++)
            {
                if (cur[i] == 0) continue;
                var zero = cur.ToList();
                zero[i] = 0;
                if (Try(zero)) { progress = true; continue; }
                int lo = 0; // nie pada (albo pada inaczej)
                while (i < cur.Count && lo + 1 < cur[i])
                {
                    int mid = lo + (cur[i] - lo) / 2;
                    var cand = cur.ToList();
                    cand[i] = mid;
                    if (Try(cand)) progress = true;
                    else lo = mid;
                }
            }
        }
        return (cur.ToArray(), best.Trace, best.Ex, tries);
    }

    static bool Smaller(List<int> a, List<int> b)
    {
        if (a.Count != b.Count) return a.Count < b.Count;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return a[i] < b[i];
        return false;
    }

    static string Describe(string area, ulong? seed, int[] choices, Trace trace, Exception ex, int tries)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"AUDYT {area}: {(ex is AuditFailure f ? "złamany niezmiennik " + f.Id : "wyjątek " + ex.GetType().Name)}");
        if (seed != null) sb.AppendLine($"ziarno: {seed}   (powtórka: E3K_AUDIT_SEED={seed} E3K_AUDIT_RUNS=1)");
        sb.AppendLine($"najmniejszy przypadek po {tries} próbach zmniejszania: E3K_AUDIT_REPLAY={string.Join(",", choices)}");
        sb.AppendLine("ślad:");
        sb.AppendLine(trace.ToString());
        sb.AppendLine("błąd: " + (ex is AuditFailure ? ex.Message : ex.ToString()));
        return sb.ToString();
    }

    /// <summary>
    /// Wykonuje <paramref name="action"/> w osobnym wątku z limitem czasu. Przekroczenie = niezmiennik
    /// „zawieszenie” (wątek zostaje w tle; <paramref name="onHang"/> może go odblokować, np. zamykając FIFO).
    /// </summary>
    public static T Guarded<T>(string what, Func<T> action, double seconds = 10, Action? onHang = null)
    {
        T result = default!;
        Exception? error = null;
        var th = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception e) { error = e; }
        }) { IsBackground = true, Name = "audyt:" + what };
        th.Start();
        if (!th.Join(TimeSpan.FromSeconds(seconds)))
        {
            try { onHang?.Invoke(); } catch { }
            th.Join(TimeSpan.FromSeconds(2));
            throw new AuditFailure("zawieszenie", $"{what}: brak końca po {seconds} s");
        }
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    public static void Guarded(string what, Action action, double seconds = 10, Action? onHang = null) =>
        Guarded<object?>(what, () => { action(); return null; }, seconds, onHang);

    /// <summary>Asercja niezmiennika z nazwą.</summary>
    public static void Check(bool ok, string id, string message)
    {
        if (!ok) throw new AuditFailure(id, message);
    }

    public static void Check(bool ok, string id, Func<string> message)
    {
        if (!ok) throw new AuditFailure(id, message());
    }
}
