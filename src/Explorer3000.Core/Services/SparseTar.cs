using System.Formats.Tar;
using System.Globalization;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Plik rzadki z archiwum tar (GNU tar --sparse, format pax, zapis 0.1 i 1.0): w archiwum są tylko kawałki z danymi i mapa,
/// gdzie leżą. .NET, SharpCompress i 7-Zip oddałyby same kawałki sklejone w jeden, za krótki plik.
/// </summary>
sealed class SparseTar
{
    internal const string Prefix = "GNU.sparse.";

    /// <summary>Prawdziwa nazwa (nagłówek ma zastępczą, „GNUSparseFile.N/…”).</summary>
    public string Name { get; }

    /// <summary>Pełny rozmiar pliku, razem z pustymi miejscami.</summary>
    public long Size { get; }

    readonly TarEntry _entry;
    readonly string? _map;

    SparseTar(TarEntry entry, string name, long size, string? map) => (_entry, Name, Size, _map) = (entry, name, size, map);

    /// <summary>Null, gdy to zwykły wpis. <see cref="InvalidDataException"/> przy zapisie, którego nie znamy albo jest uszkodzony.</summary>
    public static SparseTar? Of(TarEntry e)
    {
        if (e is not PaxTarEntry pax || !pax.ExtendedAttributes.Keys.Any(k => k.StartsWith(Prefix, StringComparison.Ordinal))) return null;
        string? Get(string key) => pax.ExtendedAttributes.GetValueOrDefault(Prefix + key);
        var name = Get("name") ?? e.Name;
        // 1.0: mapa na początku danych. 0.1: w nagłówku. Starszy 0.0 powtarza te same klucze i nie dochodzi aż tutaj.
        bool inData = Get("major") == "1" && Get("minor") == "0";
        var map = inData ? null : Get("map") ?? throw new InvalidDataException(name);
        return new SparseTar(e, name, Number(Get("realsize") ?? Get("size"), name), map);
    }

    /// <summary>Kawałki z danymi, po kolei, i strumień, z którego się je czyta jeden po drugim. Ważne do następnego wpisu.</summary>
    public (Stream Data, IReadOnlyList<(long Offset, long Length)> Parts) Open()
    {
        var data = _entry.DataStream ?? Stream.Null;
        var numbers = _map != null ? _map.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => Number(n, Name)).ToList() : ReadMap(data);
        if (numbers.Count % 2 != 0) throw Damaged();
        var parts = new List<(long, long)>();
        long end = 0;
        for (int i = 0; i < numbers.Count; i += 2)
        {
            var (offset, length) = (numbers[i], numbers[i + 1]);
            if (offset < end || length > Size - offset) throw Damaged(); // kawałki nachodzące albo poza plikiem
            end = offset + length;
            if (length > 0) parts.Add((offset, length));
        }
        return (data, parts);
    }

    /// <summary>Zapis 1.0: liczba kawałków i ich miejsca, każda liczba w swoim wierszu, dopełnione do bloku 512 B.</summary>
    List<long> ReadMap(Stream data)
    {
        var numbers = new List<long>();
        var line = new StringBuilder();
        var block = new byte[512];
        long expected = -1;
        while (expected < 0 || numbers.Count < expected)
        {
            data.ReadExactly(block);
            foreach (var b in block)
            {
                if (b != '\n')
                {
                    if (line.Length > 20) throw Damaged();
                    line.Append((char)b);
                    continue;
                }
                var n = Number(line.ToString(), Name);
                line.Clear();
                if (expected < 0)
                {
                    if (n > _entry.Length) throw Damaged(); // mapa dłuższa niż dane: uszkodzona albo złośliwa
                    expected = n * 2;
                }
                else numbers.Add(n);
                if (numbers.Count == expected) break; // reszta bloku to dopełnienie
            }
        }
        return numbers;
    }

    InvalidDataException Damaged() => new(L.T($"{Name}: uszkodzona mapa pliku rzadkiego"));

    static long Number(string? text, string name) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new InvalidDataException(name);
}
