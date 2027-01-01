using System.Globalization;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Czego dotyczy pozycja palety. Kolejność jest też kolejnością przy równym dopasowaniu.</summary>
public enum PaletteKind { Command, Workspace, Folder, Host, Favorite, Job, CustomAction, Path }

/// <summary>Pozycja palety poleceń.</summary>
/// <param name="Kind">Rodzaj: funkcja, folder, host…</param>
/// <param name="Id">Identyfikator w obrębie rodzaju: polecenie, ścieżka, id hosta albo zadania.</param>
/// <param name="Title">Nazwa, po której się szuka.</param>
/// <param name="Detail">Drugi wiersz: ścieżka, adres, dział. Też jest przeszukiwany, ale słabiej.</param>
/// <param name="Keys">Skrót klawiszowy po prawej.</param>
/// <param name="Words">Inne słowa, po których ma się znaleźć; niewidoczne.</param>
public sealed record PaletteItem(PaletteKind Kind, string Id, string Title, string Detail = "", string Keys = "", string Words = "")
{
    /// <summary>Dlaczego teraz nic nie zrobi i co zmienić. Puste: działa. Takie pozycje są szare i zawsze na końcu.</summary>
    public string Blocked { get; init; } = "";

    /// <summary>Do zapamiętania ostatnio użytych.</summary>
    public string Key => Kind + ":" + Id;
}

/// <summary>
/// Szukanie w palecie poleceń: bez polskich znaków („zaleglosci” znajdzie „Zaległości”), każde wpisane słowo osobno, także
/// po początkach słów („noo ro” = „Nowy obszar roboczy”), skrótem z pierwszych liter („nor”) i z literówką w dłuższym słowie.
/// </summary>
public static class PaletteSearch
{
    public const int MaxRecent = 20;

    /// <summary>Małe litery bez znaków diakrytycznych; inne znaki niż litery i cyfry zostają.</summary>
    public static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            // Te litery nie rozkładają się na literę i znak.
            sb.Append(c switch { 'ł' => 'l', 'đ' => 'd', 'ø' => 'o', 'ß' => 's', 'ı' => 'i', _ => c });
        }
        return sb.ToString();
    }

    /// <summary>Znormalizowane teksty pozycji: liczone raz, przy otwarciu palety.</summary>
    public sealed class Entry
    {
        internal readonly string[] Title, Detail, Words;
        internal readonly string Whole, WholeDetail, Initials;

        public PaletteItem Item { get; }

        public Entry(PaletteItem item)
        {
            Item = item;
            Whole = Fold(item.Title);
            WholeDetail = Fold(item.Detail);
            Title = Split(Whole);
            Detail = Split(WholeDetail);
            Words = Split(Fold(item.Words));
            Initials = string.Concat(Title.Select(w => w[0]));
        }
    }

    static string[] Split(string folded)
    {
        var list = new List<string>();
        int start = -1;
        for (int i = 0; i <= folded.Length; i++)
        {
            bool word = i < folded.Length && char.IsLetterOrDigit(folded[i]);
            if (word && start < 0) start = i;
            else if (!word && start >= 0)
            {
                list.Add(folded[start..i]);
                start = -1;
            }
        }
        return list.ToArray();
    }

    /// <summary>
    /// Pasujące pozycje, najlepsze na początku. Puste pytanie: ostatnio używane (<paramref name="recent"/>), potem reszta
    /// w podanej kolejności. Pozycje, które teraz nic nie zrobią, są zawsze za wszystkimi działającymi i nie wchodzą do limitu.
    /// </summary>
    public static List<PaletteItem> Find(IReadOnlyList<Entry> entries, string query, IReadOnlyList<string>? recent = null, int max = 60)
    {
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; recent != null && i < recent.Count; i++) rank.TryAdd(recent[i], i);
        int Recent(PaletteItem item) => rank.TryGetValue(item.Key, out int i) ? i : int.MaxValue;

        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return WorkingFirst(entries.Select(e => e.Item).OrderBy(Recent)); // OrderBy jest stabilne

        return WorkingFirst(entries.Select(e => (e.Item, Score: Score(e, words)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score + (Recent(x.Item) < MaxRecent ? 5 : 0))
            .ThenBy(x => Recent(x.Item)).ThenBy(x => x.Item.Kind).ThenBy(x => x.Item.Title.Length)
            .Select(x => x.Item));

        List<PaletteItem> WorkingFirst(IEnumerable<PaletteItem> found)
        {
            var all = found.ToLookup(i => i.Blocked.Length == 0);
            return all[true].Take(max).Concat(all[false]).ToList();
        }
    }

    /// <summary>0 = nie pasuje. Każde słowo pytania musi gdzieś pasować; liczy się średnia.</summary>
    internal static int Score(Entry e, string[] words)
    {
        var whole = string.Join(' ', words);
        if (e.Whole == whole) return 200;
        if (words.Length == 1 && whole.Length >= 2 && e.Title.Length > 1 && e.Initials.StartsWith(whole, StringComparison.Ordinal)) return 85;
        int sum = 0;
        foreach (var word in words)
        {
            int best = Math.Max(Word(word, e.Title, e.Whole, 100), Math.Max(Word(word, e.Words, "", 60), Word(word, e.Detail, e.WholeDetail, 50)));
            if (best == 0) return 0;
            sum += best;
        }
        int score = sum / words.Length;
        return e.Whole.StartsWith(whole, StringComparison.Ordinal) ? score + 20 : score;
    }

    static int Word(string word, string[] targets, string whole, int full)
    {
        int best = 0;
        for (int i = 0; i < targets.Length; i++)
        {
            if (targets[i].StartsWith(word, StringComparison.Ordinal)) best = Math.Max(best, full - Math.Min(i, 5));
            else if (best < full * 6 / 10 && Typo(word, targets[i])) best = full * 5 / 10;
        }
        if (best >= full - 5) return best;
        // Środek słowa albo tekst ze znakami, na których dzielą się słowa („/var/log”, „.png”).
        bool symbols = !word.All(char.IsLetterOrDigit);
        if ((word.Length >= 3 || symbols) && (whole.Contains(word, StringComparison.Ordinal) || whole.Length == 0 && targets.Any(t => t.Contains(word, StringComparison.Ordinal))))
            best = Math.Max(best, full * 7 / 10);
        return best;
    }

    /// <summary>Literówka: słowo od 4 liter różni się o jedną zmianę, od 8 o dwie. Porównywany jest początek celu tej samej długości.</summary>
    static bool Typo(string word, string target)
    {
        int allowed = word.Length >= 8 ? 2 : word.Length >= 4 ? 1 : 0;
        if (allowed == 0 || target.Length < word.Length - allowed) return false;
        if (word[0] != target[0] && (target.Length < 2 || word[0] != target[1])) return false; // pierwsza litera rzadko jest błędna, a bez tego pasuje za dużo
        for (int len = Math.Max(1, word.Length - allowed); len <= Math.Min(target.Length, word.Length + allowed); len++)
            if (Distance(word, target.AsSpan(0, len)) <= allowed) return true;
        return false;
    }

    /// <summary>Odległość edycyjna z przestawieniem dwóch sąsiednich liter jako jedną zmianą.</summary>
    static int Distance(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    /// <summary>Zapamiętuje użytą pozycję na początku listy.</summary>
    public static void Remember(List<string> recent, PaletteItem item)
    {
        recent.Remove(item.Key);
        recent.Insert(0, item.Key);
        if (recent.Count > MaxRecent) recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
    }
}
