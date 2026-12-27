using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Sumy policzone przy poprzednich przeglądach: ten sam plik (ścieżka, rozmiar, data i czas zmiany wpisu) nie jest czytany drugi raz, także
/// gdy przegląd przerwano. Jeden plik, tylko dopisywany; ucięty koniec (brak prądu) jest pomijany.
/// </summary>
internal sealed class TidySums : IDisposable
{
    const string Magic = "E3K-sumy-2";
    const long MaxSize = 512L << 20;
    static string DefaultPath => Path.Combine(ConfigService.Dir, "porzadki", "sumy.bin");

    readonly Lock _lock = new();
    readonly Dictionary<string, int> _folders = new(StringComparer.Ordinal);
    BinaryWriter? _out;

    /// <summary>
    /// Czyta zapisane sumy (<paramref name="found"/> dostaje folder, nazwę, rozmiar, datę, czas zmiany wpisu i sumę) i zostawia plik otwarty do
    /// dopisywania. Kłopot z plikiem to tylko brak pamięci podręcznej, nigdy błąd przeglądu.
    /// </summary>
    public static TidySums Open(Action<string, string, long, long, long, Sum256> found, string? path = null)
    {
        path ??= DefaultPath;
        var sums = new TidySums();
        FileStream? file = null;
        try
        {
            SafeFile.CreateDirectory(Path.GetDirectoryName(path)!);
            var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 1 << 16 };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            file = new FileStream(path, options);
            long end = file.Length > MaxSize ? 0 : sums.Read(file, found);
            file.SetLength(end);
            file.Position = end;
            sums._out = new BinaryWriter(file, Encoding.UTF8);
            if (end == 0) sums._out.Write(Magic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            file?.Dispose(); // zajęty przez drugie okno Porządków albo pełny dysk
            sums._out = null;
        }
        return sums;
    }

    /// <summary>Zwraca, dokąd plik jest cały.</summary>
    long Read(FileStream file, Action<string, string, long, long, long, Sum256> found)
    {
        long good = 0;
        var names = new List<string>();
        using var r = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        try
        {
            if (r.ReadString() != Magic) return 0;
            good = file.Position;
            while (file.Position < file.Length)
            {
                int folder = r.ReadInt32();
                if (folder == names.Count)
                {
                    var name = r.ReadString();
                    names.Add(name);
                    _folders[name] = folder;
                }
                else if (folder < 0 || folder > names.Count) break;
                else
                {
                    var name = r.ReadString();
                    long size = r.ReadInt64(), ticks = r.ReadInt64(), changed = r.ReadInt64();
                    found(names[folder], name, size, ticks, changed, new Sum256(r.ReadUInt64(), r.ReadUInt64(), r.ReadUInt64(), r.ReadUInt64()));
                }
                good = file.Position;
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or FormatException or DecoderFallbackException) { }
        return good;
    }

    public void Add(string path, long size, long ticks, long changed, Sum256 sum)
    {
        lock (_lock)
        {
            if (_out == null) return;
            try
            {
                var folder = Path.GetDirectoryName(path)!;
                if (!_folders.TryGetValue(folder, out int id))
                {
                    _folders[folder] = id = _folders.Count;
                    _out.Write(id);
                    _out.Write(folder);
                }
                _out.Write(id);
                _out.Write(Path.GetFileName(path));
                _out.Write(size);
                _out.Write(ticks);
                _out.Write(changed);
                _out.Write(sum.A);
                _out.Write(sum.B);
                _out.Write(sum.C);
                _out.Write(sum.D);
            }
            catch (IOException) { Close(); }
        }
    }

    void Close()
    {
        try { _out?.Dispose(); }
        catch (IOException) { }
        _out = null;
    }

    public void Dispose()
    {
        lock (_lock) Close();
    }
}
