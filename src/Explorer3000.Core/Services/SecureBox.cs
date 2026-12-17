using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Explorer3000.Services;

/// <summary>Złe hasło albo uszkodzony / zmieniony plik (tych dwóch przypadków nie da się odróżnić - i tak ma być).</summary>
public sealed class WrongPasswordException() : Exception(L.T("Złe hasło albo plik jest uszkodzony."));

/// <summary>
/// Szyfrowanie hasłem: plik eksportu, kopia zapasowa i (opcjonalnie) baza hostów.
/// AES-256-GCM (szyfrowanie z uwierzytelnieniem: zmieniony plik nie odszyfruje się), klucz z hasła
/// przez Argon2id (RFC 9106): wymaga dużo pamięci, więc zgadywanie hasła na kartach graficznych jest drogie.
/// AES-256 jest uznawany za odporny na komputery kwantowe (Grover daje ~128 bitów).
///
/// Format (little-endian):
///   "E3KBOX" (6 B) | wersja (1 B) = 1 | kdf (1 B) = 2 (Argon2id) | pamięć KiB (4 B) | przebiegi (4 B)
///   | wątki (1 B) | sól (16 B) | nonce (12 B) | tag (16 B) | szyfrogram (reszta).
/// Nagłówek (wszystko przed tagiem) jest danymi powiązanymi (AAD): jego zmiana też psuje odszyfrowanie.
/// Numer wersji i rodzaj kdf pozwalają w przyszłości wymienić algorytm bez utraty starych plików.
/// </summary>
public static class SecureBox
{
    static readonly byte[] Magic = "E3KBOX"u8.ToArray();
    const byte FormatVersion = 1;
    const byte KdfArgon2id = 2; // 1 zarezerwowane (PBKDF2, nigdy nie wydane)
    const int SaltSize = 16, NonceSize = 12, TagSize = 16, KeySize = 32;
    const int SaltOffset = 6 + 1 + 1 + 4 + 4 + 1; // 17
    const int NonceOffset = SaltOffset + SaltSize; // 33
    const int HeaderSize = NonceOffset + NonceSize; // 45

    /// <summary>Parametry Argon2id. Domyślne: druga rekomendacja RFC 9106 (64 MiB, 3 przebiegi, 4 wątki).</summary>
    public sealed record KdfParams(int MemoryKiB, int Passes, int Lanes)
    {
        public static readonly KdfParams Default = new(64 * 1024, 3, 4);

        /// <summary>Granice przy odczycie: zmieniony nagłówek nie może kazać zająć gigabajtów pamięci.</summary>
        internal bool Sane => MemoryKiB is >= 8 * 1024 and <= 1024 * 1024 && Passes is >= 1 and <= 64 && Lanes is >= 1 and <= 16;
    }

    /// <summary>Klucz wyliczony z hasła: trzymany w pamięci, by kolejne zapisy bazy nie liczyły Argon2 od nowa.</summary>
    public sealed class Key : IDisposable
    {
        internal readonly byte[] Bytes;
        internal readonly byte[] Salt;
        internal readonly KdfParams Params;

        internal Key(byte[] bytes, byte[] salt, KdfParams p)
        {
            Bytes = bytes;
            Salt = salt;
            Params = p;
        }

        public void Dispose() => CryptographicOperations.ZeroMemory(Bytes);
    }

    public static bool IsSecureBox(ReadOnlySpan<byte> data) => data.Length >= HeaderSize + TagSize && data[..6].SequenceEqual(Magic);

    public static bool IsSecureBoxFile(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[6];
            return fs.Read(head) == 6 && head.SequenceEqual(Magic);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Nowy klucz z hasła i świeżej soli (do szyfrowania). Trwa ułamek sekundy - nie wołać w wątku UI.</summary>
    public static Key DeriveKey(string password, KdfParams? p = null)
    {
        p ??= KdfParams.Default;
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        return new Key(Argon2(password, salt, p), salt, p);
    }

    static byte[] Argon2(string password, byte[] salt, KdfParams p)
    {
        var pwd = Encoding.UTF8.GetBytes(password);
        try
        {
            using var a = new Argon2id(pwd)
            {
                Salt = salt,
                MemorySize = p.MemoryKiB,
                Iterations = p.Passes,
                DegreeOfParallelism = p.Lanes,
            };
            return a.GetBytes(KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pwd);
        }
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, string password)
    {
        using var key = DeriveKey(password);
        return Encrypt(plain, key);
    }

    /// <summary>Szyfruje gotowym kluczem (sól i parametry z klucza, nowy losowy nonce przy każdym zapisie).</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plain, Key key)
    {
        var output = new byte[HeaderSize + TagSize + plain.Length];
        var span = output.AsSpan();
        Magic.CopyTo(span);
        span[6] = FormatVersion;
        span[7] = KdfArgon2id;
        BinaryPrimitives.WriteInt32LittleEndian(span[8..12], key.Params.MemoryKiB);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..16], key.Params.Passes);
        span[16] = (byte)key.Params.Lanes;
        key.Salt.CopyTo(span[SaltOffset..NonceOffset]);
        var nonce = span[NonceOffset..HeaderSize];
        RandomNumberGenerator.Fill(nonce);
        var header = span[..HeaderSize];
        var tag = span[HeaderSize..(HeaderSize + TagSize)];
        var cipher = span[(HeaderSize + TagSize)..];
        using var aes = new AesGcm(key.Bytes, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag, header);
        return output;
    }

    static KdfParams ReadParams(ReadOnlySpan<byte> data)
    {
        if (!IsSecureBox(data)) throw new InvalidDataException(L.T("To nie jest zaszyfrowany plik Explorer3000."));
        if (data[6] != FormatVersion || data[7] != KdfArgon2id)
            throw new InvalidDataException(L.T("Plik zapisała nowsza wersja Explorer3000. Zaktualizuj program."));
        return new KdfParams(BinaryPrimitives.ReadInt32LittleEndian(data[8..12]),
            BinaryPrimitives.ReadInt32LittleEndian(data[12..16]), data[16]);
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> data, string password) => Decrypt(data, password, out _, keepKey: false);

    /// <summary>Odszyfrowuje i zwraca też klucz (z solą z pliku) do późniejszych zapisów tym samym hasłem.</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> data, string password, out Key key) => Decrypt(data, password, out key, keepKey: true);

    static byte[] Decrypt(ReadOnlySpan<byte> data, string password, out Key key, bool keepKey)
    {
        var p = ReadParams(data);
        if (!p.Sane) throw new WrongPasswordException(); // zmieniony nagłówek
        var salt = data[SaltOffset..NonceOffset].ToArray();
        key = new Key(Argon2(password, salt, p), salt, p);
        try
        {
            return Decrypt(data, key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
        finally
        {
            if (!keepKey) key.Dispose();
        }
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> data, Key key)
    {
        ReadParams(data);
        var header = data[..HeaderSize];
        var nonce = data[NonceOffset..HeaderSize];
        var tag = data[HeaderSize..(HeaderSize + TagSize)];
        var cipher = data[(HeaderSize + TagSize)..];
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key.Bytes, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain, header);
            return plain;
        }
        catch (CryptographicException)
        {
            throw new WrongPasswordException();
        }
    }

    /// <summary>Czy plik został zaszyfrowany tym kluczem (ta sama sól i parametry) - wtedy zapis nie wymaga hasła.</summary>
    public static bool SameKey(ReadOnlySpan<byte> data, Key key)
    {
        try
        {
            return ReadParams(data) == key.Params && data[SaltOffset..NonceOffset].SequenceEqual(key.Salt);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
