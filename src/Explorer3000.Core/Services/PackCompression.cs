using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace Explorer3000.Services;

/// <summary>Stopień kompresji z okna „Spakuj”. Wartości są w ustawieniach: nowe dopisuj na końcu.</summary>
public enum PackLevel { Normal, Fast, Small }

/// <summary>
/// Filmy, zdjęcia i archiwa są już skompresowane: drugi raz nic nie zmaleją, a ściskanie trwa wielokrotnie dłużej niż
/// odczyt z dysku. Do archiwum idą bez kompresji. Decyduje próbka treści, nie nazwa pliku.
/// </summary>
static class PackCompression
{
    const int Sample = 64 << 10;
    /// <summary>Próbka musi zmaleć przynajmniej o tyle, żeby kompresja miała sens.</summary>
    const double WorthIt = 0.95;
    /// <summary>Od tego rozmiaru warto zajrzeć w kilka miejsc: obraz dysku albo film może mieć nietypowy początek.</summary>
    const long Large = 16 << 20;

    public static CompressionLevel ToZlib(PackLevel level) => level switch
    {
        PackLevel.Fast => CompressionLevel.Fastest,
        PackLevel.Small => CompressionLevel.SmallestSize,
        _ => CompressionLevel.Optimal,
    };

    /// <summary>Po sprawdzeniu strumień stoi tam, gdzie stał.</summary>
    /// <param name="wanted">Stopień dla treści, która się zmniejsza.</param>
    public static CompressionLevel LevelFor(Stream source, CompressionLevel wanted = CompressionLevel.Optimal)
    {
        long length = source.Length, start = source.Position;
        if (length < 2 * Sample) return wanted; // mały i tak pójdzie w chwilę
        // Przy mniejszych tuż za początkiem (nagłówek, miniatura w zdjęciu), bez skakania po dysku talerzowym.
        long[] places = length < Large ? [Math.Min(length / 2, 3 * Sample)] : [length / 4, length / 2, length / 4 * 3];
        var buffer = new byte[Sample];
        try
        {
            foreach (var place in places)
            {
                source.Position = place;
                int n = source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                if (n == 0 || Shrinks(buffer.AsSpan(0, n))) return wanted;
            }
            return CompressionLevel.NoCompression;
        }
        finally { source.Position = start; }
    }

    static bool Shrinks(ReadOnlySpan<byte> data)
    {
        using var packed = new MemoryStream(data.Length + 1024);
        using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(data);
        return packed.Length < data.Length * WorthIt;
    }
}

/// <summary>
/// Kawałki archiwum ściskane na kilku rdzeniach naraz, a zapisywane po kolei. Każdy kawałek kończy się na pełnym bajcie,
/// więc razem tworzą jeden zwykły strumień deflate, taki sam, jaki zapisuje <c>pigz</c>. Dane, czynności i odczyt idą
/// z jednego wątku.
/// </summary>
sealed class PackQueue
{
    public const int Block = 1 << 20;

    /// <summary>Ściśnięty kawałek i suma kontrolna jego treści przed ściśnięciem.</summary>
    public readonly record struct Piece(ArraySegment<byte> Data, uint Crc, int Raw);

    static readonly byte[] EmptyEnd = [3, 0]; // pusty, ostatni blok deflate

    // Jeden rdzeń zostaje na odczyt, zapis i okno programu.
    readonly int _waiting = 2 * Math.Clamp(Environment.ProcessorCount - 1, 1, 32);
    readonly Queue<(Task<Piece>? Work, Action<Piece> Write)> _queue = new();
    int _pieces;

    /// <param name="buffer">Z <see cref="ArrayPool{T}.Shared"/>: kolejka sama go odda.</param>
    /// <param name="level">Null: bez zmian (zapis bez kompresji).</param>
    /// <param name="last">Ostatni kawałek strumienia deflate.</param>
    public void Add(byte[] buffer, int length, CompressionLevel? level, bool last, Action<Piece> write)
    {
        while (_pieces >= _waiting || _queue.TryPeek(out var first) && first.Work is null or { IsCompleted: true }) WriteFirst();
        _pieces++;
        _queue.Enqueue((Task.Run(() => Pack(buffer, length, level, last)), write));
    }

    /// <summary>Czynność w swojej kolejności, np. nagłówek następnego pliku.</summary>
    public void Then(Action write) => _queue.Enqueue((null, _ => write()));

    public void Finish()
    {
        while (_queue.Count > 0) WriteFirst();
    }

    void WriteFirst()
    {
        var (work, write) = _queue.Dequeue();
        if (work == null)
        {
            write(default);
            return;
        }
        _pieces--;
        var piece = work.GetAwaiter().GetResult();
        try { write(piece); }
        finally { if (piece.Data.Array is { Length: > 0 } used && !ReferenceEquals(used, EmptyEnd)) ArrayPool<byte>.Shared.Return(used); }
    }

    static Piece Pack(byte[] buffer, int length, CompressionLevel? level, bool last)
    {
        if (length == 0) // GZipStream bez danych nie zapisuje niczego, nawet końca
        {
            ArrayPool<byte>.Shared.Return(buffer);
            return new Piece(last && level != null ? EmptyEnd : ArraySegment<byte>.Empty, 0, 0);
        }
        // gzip liczy przy okazji sumę kontrolną: 10 bajtów nagłówka przed danymi, za nimi suma i długość.
        const int header = 10, trailer = 8;
        var room = ArrayPool<byte>.Shared.Rent(length + length / 1000 + 1024);
        try
        {
            using var packed = new Growing(room);
            int end;
            using (var gzip = new GZipStream(packed, level ?? CompressionLevel.NoCompression, leaveOpen: true))
            {
                gzip.Write(buffer, 0, length);
                gzip.Flush(); // dopełnia do pełnego bajtu, bez zamykania strumienia
                end = packed.Count;
            }
            room = packed.Buffer;
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(room.AsSpan(packed.Count - trailer));
            if (level == null)
            {
                ArrayPool<byte>.Shared.Return(room);
                return new Piece(new ArraySegment<byte>(buffer, 0, length), crc, length);
            }
            if (last) end = packed.Count - trailer;
            ArrayPool<byte>.Shared.Return(buffer);
            return new Piece(new ArraySegment<byte>(room, header, end - header), crc, length);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(room);
            throw;
        }
    }

    /// <summary>Strumień w pożyczonej tablicy, która w razie potrzeby rośnie.</summary>
    sealed class Growing(byte[] buffer) : Stream
    {
        public byte[] Buffer => buffer;
        public int Count { get; private set; }

        public override void Write(ReadOnlySpan<byte> data)
        {
            if (Count + data.Length > buffer.Length)
            {
                var larger = ArrayPool<byte>.Shared.Rent(2 * (Count + data.Length));
                buffer.AsSpan(0, Count).CopyTo(larger);
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = larger;
            }
            data.CopyTo(buffer.AsSpan(Count));
            Count += data.Length;
        }

        public override void Write(byte[] data, int offset, int count) => Write(data.AsSpan(offset, count));
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Count;
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override int Read(byte[] data, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Suma CRC-32 całości z sum kawałków, bez czytania danych drugi raz (działanie jak <c>crc32_combine</c> z zlib).</summary>
static class Crc32Join
{
    const uint Poly = 0xEDB88320;
    static readonly uint[] Powers = MakePowers();

    static uint[] MakePowers()
    {
        var t = new uint[32];
        t[0] = 1u << 30;
        for (int i = 1; i < 32; i++) t[i] = Multiply(t[i - 1], t[i - 1]);
        return t;
    }

    /// <summary>Iloczyn wielomianów modulo wielomian CRC. <paramref name="a"/> nie może być zerem.</summary>
    static uint Multiply(uint a, uint b)
    {
        uint product = 0;
        for (uint m = 1u << 31; ; m >>= 1)
        {
            if ((a & m) != 0)
            {
                product ^= b;
                if ((a & (m - 1)) == 0) return product;
            }
            b = (b & 1) != 0 ? b >> 1 ^ Poly : b >> 1;
        }
    }

    /// <param name="length">Ile bajtów obejmuje druga suma.</param>
    public static uint Of(uint first, uint second, long length)
    {
        uint shift = 1u << 31;
        for (int k = 3; length != 0; length >>= 1, k++)
            if ((length & 1) != 0) shift = Multiply(Powers[k & 31], shift);
        return Multiply(shift, first) ^ second;
    }
}

/// <summary>gzip zapisywany na wielu rdzeniach. Stopień kompresji można zmienić w trakcie (tar.gz: przed każdym plikiem).</summary>
sealed class PackGzip(Stream output) : Stream
{
    readonly PackQueue _queue = new();
    CompressionLevel _level = CompressionLevel.Optimal;
    byte[] _buffer = ArrayPool<byte>.Shared.Rent(PackQueue.Block);
    int _filled;
    uint _crc, _length;
    bool _started, _closed;

    public void Use(CompressionLevel level)
    {
        if (level == _level) return;
        if (_filled > 0) Send(last: false);
        _level = level;
    }

    public override void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            int n = Math.Min(data.Length, PackQueue.Block - _filled);
            data[..n].CopyTo(_buffer.AsSpan(_filled));
            _filled += n;
            data = data[n..];
            if (_filled == PackQueue.Block) Send(last: false);
        }
    }

    public override void Write(byte[] data, int offset, int count) => Write(data.AsSpan(offset, count));

    void Send(bool last)
    {
        if (!_started) output.Write([0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0xff]); // bez nazwy i daty, system nieznany
        _started = true;
        _queue.Add(_buffer, _filled, _level, last, piece =>
        {
            output.Write(piece.Data);
            _crc = Crc32Join.Of(_crc, piece.Crc, piece.Raw);
            _length += (uint)piece.Raw; // z założenia modulo 2^32
        });
        _buffer = ArrayPool<byte>.Shared.Rent(PackQueue.Block);
        _filled = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed)
        {
            _closed = true;
            Send(last: true);
            _queue.Finish();
            Span<byte> end = stackalloc byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(end, _crc);
            BinaryPrimitives.WriteUInt32LittleEndian(end[4..], _length);
            output.Write(end);
        }
        base.Dispose(disposing);
    }

    public override void Flush() { } // kawałki idą do pliku same, a na końcu wszystkie
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>
/// Zapis zip na wielu rdzeniach. <see cref="ZipArchive"/> z .NET ściska na jednym i nie przyjmuje danych już
/// ściśniętych. Rozmiary i sumy trafiają do nagłówków po zapisaniu pliku, więc wyjście musi umieć się cofać.
/// </summary>
sealed class PackZip(Stream output)
{
    /// <summary>Od tego rozmiaru wpis dostaje pola 64-bitowe. Zapas, bo dane, które się nie ściskają, trochę rosną.</summary>
    internal static long Zip64From { get; set; } = 4_000_000_000;
    const uint Max32 = uint.MaxValue;
    const ushort Stored = 0, Deflated = 8;

    sealed class Entry
    {
        public required byte[] Name { get; init; }
        public required uint Time { get; init; }
        public required int Attributes { get; init; }
        public required bool Unix { get; init; }
        public required ushort Method { get; init; }
        public required bool Large { get; init; }
        public ushort Flags => (ushort)(Name.Any(b => b >= 0x80) ? 0x0800 : 0); // nazwa w UTF-8
        public uint Crc;
        public long Raw, Packed, Offset;
    }

    readonly PackQueue _queue = new();
    readonly List<Entry> _entries = new();

    /// <param name="attributes">W górnych 16 bitach prawa Uniksa, w dolnych atrybuty DOS.</param>
    /// <param name="content">Null: folder.</param>
    public void Add(string name, DateTime modified, int attributes, bool unix, Stream? content, CompressionLevel level)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        if (bytes.Length > ushort.MaxValue) throw new IOException(L.T($"Ta ścieżka jest za długa na archiwum zip: {name[..200]}…"));
        long expected = content == null ? 0 : content.Length - content.Position;
        var entry = new Entry
        {
            Name = bytes, Time = DosTime(modified), Attributes = attributes, Unix = unix, Large = expected >= Zip64From,
            Method = level == CompressionLevel.NoCompression || expected == 0 ? Stored : Deflated,
        };
        _entries.Add(entry);
        _queue.Then(() => Begin(entry));
        if (content != null && expected > 0)
        {
            for (bool last = false; !last;)
            {
                var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(PackQueue.Block, expected + 1));
                int room = (int)Math.Min(PackQueue.Block, buffer.Length), n = content.ReadAtLeast(buffer.AsSpan(0, room), room, throwOnEndOfStream: false);
                last = n < room;
                _queue.Add(buffer, n, entry.Method == Stored ? null : level, last, piece =>
                {
                    output.Write(piece.Data);
                    entry.Packed += piece.Data.Count;
                    entry.Raw += piece.Raw;
                    entry.Crc = Crc32Join.Of(entry.Crc, piece.Crc, piece.Raw);
                });
            }
        }
        _queue.Then(() => End(entry));
    }

    void Begin(Entry e)
    {
        e.Offset = output.Position;
        output.Write(LocalHeader(e));
    }

    /// <summary>Nagłówek jeszcze raz, już z sumą i rozmiarami.</summary>
    void End(Entry e)
    {
        if (e.Packed == 0) return; // folder albo pusty plik: nagłówek jest już dobry
        if (!e.Large && (e.Raw >= Max32 || e.Packed >= Max32)) throw new IOException(L.T("Plik zmienił się w trakcie pakowania."));
        long end = output.Position;
        output.Position = e.Offset;
        output.Write(LocalHeader(e));
        output.Position = end;
    }

    static byte[] LocalHeader(Entry e)
    {
        var w = new Bytes(30 + e.Name.Length + 20);
        w.U32(0x04034b50).U16(e.Large ? 45 : 20).U16(e.Flags).U16(e.Method).U32(e.Time).U32(e.Crc);
        w.U32(e.Large ? Max32 : (uint)e.Packed).U32(e.Large ? Max32 : (uint)e.Raw);
        w.U16(e.Name.Length).U16(e.Large ? 20 : 0).Raw(e.Name);
        if (e.Large) w.U16(1).U16(16).U64(e.Raw).U64(e.Packed);
        return w.Done();
    }

    /// <summary>Spis na końcu archiwum.</summary>
    public void Finish()
    {
        _queue.Finish();
        long start = output.Position;
        foreach (var e in _entries)
        {
            bool offset = e.Offset >= Math.Min(Max32, Zip64From);
            int extra = (e.Large ? 16 : 0) + (offset ? 8 : 0);
            var w = new Bytes(46 + e.Name.Length + 32);
            w.U32(0x02014b50).U16((e.Unix ? 3 << 8 : 0) | (extra > 0 ? 45 : 20)).U16(extra > 0 ? 45 : 20).U16(e.Flags).U16(e.Method).U32(e.Time).U32(e.Crc);
            w.U32(e.Large ? Max32 : (uint)e.Packed).U32(e.Large ? Max32 : (uint)e.Raw);
            w.U16(e.Name.Length).U16(extra > 0 ? extra + 4 : 0).U16(0).U16(0).U16(0).U32((uint)e.Attributes).U32(offset ? Max32 : (uint)e.Offset).Raw(e.Name);
            if (extra > 0) w.U16(1).U16(extra);
            if (e.Large) w.U64(e.Raw).U64(e.Packed);
            if (offset) w.U64(e.Offset);
            output.Write(w.Done());
        }
        long at = output.Position, size = at - start;
        bool large = _entries.Count >= ushort.MaxValue || Math.Max(start, size) >= Math.Min(Max32, Zip64From);
        var end = new Bytes(98);
        if (large)
        {
            end.U32(0x06064b50).U64(44).U16(45).U16(45).U32(0).U32(0).U64(_entries.Count).U64(_entries.Count).U64(size).U64(start);
            end.U32(0x07064b50).U32(0).U64(at).U32(1);
        }
        int count = large ? ushort.MaxValue : _entries.Count;
        end.U32(0x06054b50).U16(0).U16(0).U16(count).U16(count).U32(large ? Max32 : (uint)size).U32(large ? Max32 : (uint)start).U16(0);
        output.Write(end.Done());
    }

    /// <summary>Zip zapisuje czas w zakresie dat DOS, z dokładnością do dwóch sekund.</summary>
    static uint DosTime(DateTime t)
    {
        if (t.Year < 1980) t = new DateTime(1980, 1, 1);
        else if (t.Year > 2107) t = new DateTime(2107, 12, 31);
        return (uint)((t.Year - 1980) << 25 | t.Month << 21 | t.Day << 16 | t.Hour << 11 | t.Minute << 5 | t.Second / 2);
    }

    ref struct Bytes(int room)
    {
        readonly byte[] _data = new byte[room];
        int _at;

        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        public ref Bytes U16(int v) { BinaryPrimitives.WriteUInt16LittleEndian(_data.AsSpan(_at), (ushort)v); _at += 2; return ref this; }
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        public ref Bytes U32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(_data.AsSpan(_at), v); _at += 4; return ref this; }
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        public ref Bytes U64(long v) { BinaryPrimitives.WriteInt64LittleEndian(_data.AsSpan(_at), v); _at += 8; return ref this; }
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        public ref Bytes Raw(byte[] v) { v.CopyTo(_data, _at); _at += v.Length; return ref this; }
        public readonly byte[] Done() => _data[.._at];
    }
}
