using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Złe hasło albo uszkodzony / zmieniony plik (tych dwóch przypadków nie da się odróżnić - i tak ma być).</summary>
public sealed class WrongPasswordException() : Exception("Złe hasło albo plik jest uszkodzony.");

/// <summary>
/// Szyfrowanie hasłem: plik eksportu, kopia zapasowa i (opcjonalnie) baza hostów.
/// AES-256-GCM (szyfrowanie z uwierzytelnieniem: zmieniony plik nie odszyfruje się), klucz z hasła
/// przez PBKDF2-HMAC-SHA256 z losową solą. Wszystko z biblioteki .NET, bez zależności.
///
/// Format (little-endian):
///   "E3KBOX" (6 B) | wersja (1 B) = 1 | kdf (1 B) = 1 (PBKDF2-SHA256) | iteracje (4 B) | sól (16 B)
///   | nonce (12 B) | tag (16 B) | szyfrogram (reszta).
/// Nagłówek (wszystko przed tagiem) jest danymi powiązanymi (AAD): jego zmiana też psuje odszyfrowanie.
/// </summary>
public static class SecureBox
{
    static readonly byte[] Magic = "E3KBOX"u8.ToArray();
    const byte FormatVersion = 1;
    const byte KdfPbkdf2Sha256 = 1;
    const int SaltSize = 16, NonceSize = 12, TagSize = 16, KeySize = 32;
    const int HeaderSize = 6 + 1 + 1 + 4 + SaltSize + NonceSize; // 40

    /// <summary>Iteracje PBKDF2 (zalecenie OWASP 2023 dla SHA-256: 600 000). Odczyt przyjmuje to, co zapisano w pliku.</summary>
    public const int DefaultIterations = 600_000;

    /// <summary>Klucz wyliczony z hasła: trzymany w pamięci, by kolejne zapisy bazy nie liczyły PBKDF2 od nowa.</summary>
    public sealed class Key : IDisposable
    {
        internal readonly byte[] Bytes;
        internal readonly byte[] Salt;
        internal readonly int Iterations;

        internal Key(byte[] bytes, byte[] salt, int iterations)
        {
            Bytes = bytes;
            Salt = salt;
            Iterations = iterations;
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

    /// <summary>Nowy klucz z hasła i świeżej soli (do szyfrowania).</summary>
    public static Key DeriveKey(string password, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        return new Key(Pbkdf2(password, salt, iterations), salt, iterations);
    }

    static byte[] Pbkdf2(string password, byte[] salt, int iterations)
    {
        var pwd = Encoding.UTF8.GetBytes(password);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(pwd, salt, iterations, HashAlgorithmName.SHA256, KeySize);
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

    /// <summary>Szyfruje gotowym kluczem (sól z klucza, nowy losowy nonce przy każdym zapisie).</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plain, Key key)
    {
        var output = new byte[HeaderSize + TagSize + plain.Length];
        var span = output.AsSpan();
        Magic.CopyTo(span);
        span[6] = FormatVersion;
        span[7] = KdfPbkdf2Sha256;
        BinaryPrimitives.WriteInt32LittleEndian(span[8..12], key.Iterations);
        key.Salt.CopyTo(span[12..(12 + SaltSize)]);
        var nonce = span[(12 + SaltSize)..HeaderSize];
        RandomNumberGenerator.Fill(nonce);
        var header = span[..HeaderSize];
        var tag = span[HeaderSize..(HeaderSize + TagSize)];
        var cipher = span[(HeaderSize + TagSize)..];
        using var aes = new AesGcm(key.Bytes, TagSize);
        aes.Encrypt(nonce, plain, cipher, tag, header);
        return output;
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> data, string password) => Decrypt(data, password, out var key, keepKey: false);

    /// <summary>Odszyfrowuje i zwraca też klucz (z solą z pliku) do późniejszych zapisów tym samym hasłem.</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> data, string password, out Key key) => Decrypt(data, password, out key, keepKey: true);

    static byte[] Decrypt(ReadOnlySpan<byte> data, string password, out Key key, bool keepKey)
    {
        if (!IsSecureBox(data)) throw new InvalidDataException("To nie jest zaszyfrowany plik Explorer3000.");
        if (data[6] != FormatVersion || data[7] != KdfPbkdf2Sha256)
            throw new InvalidDataException("Plik zapisała nowsza wersja Explorer3000. Zaktualizuj program.");
        int iterations = BinaryPrimitives.ReadInt32LittleEndian(data[8..12]);
        if (iterations is < 10_000 or > 50_000_000) throw new WrongPasswordException(); // zmieniony nagłówek
        var salt = data[12..(12 + SaltSize)].ToArray();
        var derived = Pbkdf2(password, salt, iterations);
        key = new Key(derived, salt, iterations);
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
        if (!IsSecureBox(data)) throw new InvalidDataException("To nie jest zaszyfrowany plik Explorer3000.");
        var header = data[..HeaderSize];
        var nonce = data[(12 + SaltSize)..HeaderSize];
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

    /// <summary>Czy plik został zaszyfrowany tym kluczem (ta sama sól i liczba iteracji) - wtedy zapis nie wymaga hasła.</summary>
    public static bool SameKey(ReadOnlySpan<byte> data, Key key) =>
        IsSecureBox(data) && BinaryPrimitives.ReadInt32LittleEndian(data[8..12]) == key.Iterations
        && data[12..(12 + SaltSize)].SequenceEqual(key.Salt);
}
