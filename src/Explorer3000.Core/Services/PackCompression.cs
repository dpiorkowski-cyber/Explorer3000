using System.IO.Compression;

namespace Explorer3000.Services;

/// <summary>
/// Filmy, zdjęcia i archiwa są już skompresowane: drugi raz nic nie zmaleją, a jeden rdzeń ściska je kilkadziesiąt razy
/// wolniej, niż dysk je czyta. Do archiwum idą bez kompresji. Decyduje próbka treści, nie nazwa pliku.
/// </summary>
static class PackCompression
{
    const int Sample = 64 << 10;
    /// <summary>Próbka musi zmaleć przynajmniej o tyle, żeby kompresja miała sens.</summary>
    const double WorthIt = 0.95;
    /// <summary>Od tego rozmiaru warto zajrzeć w kilka miejsc: obraz dysku albo film może mieć nietypowy początek.</summary>
    const long Large = 16 << 20;

    /// <summary>Po sprawdzeniu strumień stoi tam, gdzie stał.</summary>
    public static CompressionLevel LevelFor(Stream source)
    {
        long length = source.Length, start = source.Position;
        if (length < 2 * Sample) return CompressionLevel.Optimal; // mały i tak pójdzie w chwilę
        // Przy mniejszych tuż za początkiem (nagłówek, miniatura w zdjęciu), bez skakania po dysku talerzowym.
        long[] places = length < Large ? [Math.Min(length / 2, 3 * Sample)] : [length / 4, length / 2, length / 4 * 3];
        var buffer = new byte[Sample];
        try
        {
            foreach (var place in places)
            {
                source.Position = place;
                int n = source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                if (n == 0 || Shrinks(buffer.AsSpan(0, n))) return CompressionLevel.Optimal;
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

    /// <summary>
    /// gzip, w którym można zmienić stopień kompresji w trakcie: każda zmiana zaczyna nową część. Plik .gz złożony
    /// z kilku części jest zgodny ze standardem (tak samo zapisuje pigz) i czyta go każdy program.
    /// </summary>
    public sealed class Gzip(Stream output) : Stream
    {
        CompressionLevel _level = CompressionLevel.Optimal;
        GZipStream _part = new(output, CompressionLevel.Optimal, leaveOpen: true);

        public void Use(CompressionLevel level)
        {
            if (level == _level) return;
            _part.Dispose();
            _part = new GZipStream(output, _level = level, leaveOpen: true);
        }

        public override void Write(byte[] buffer, int offset, int count) => _part.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _part.Write(buffer);
        public override void Flush() => _part.Flush();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _part.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
