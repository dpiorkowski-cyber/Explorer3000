using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Weryfikacja skopiowanych plików (SHA-256 źródła i celu po kopiowaniu).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SyncVerify
{
    /// <summary>Bez weryfikacji.</summary>
    Off,
    /// <summary>Losowa próbka skopiowanych plików (<see cref="SyncVerification.SampleSize"/>).</summary>
    Sample,
    /// <summary>Wszystkie skopiowane pliki.</summary>
    Full,
}

/// <summary>
/// Weryfikacja po kopiowaniu (4.8): po kopiach w parze program czyta jeszcze raz źródło i cel i porównuje SHA-256.
/// Różnica to błąd w raporcie („weryfikacja: różna zawartość”), wynik uruchomienia „błędy”. Tylko pary dysk ↔ dysk;
/// przy folderze na serwerze weryfikacja jest pomijana (wpis w dzienniku). Plik zmieniony w źródle między kopią
/// a weryfikacją też wyjdzie jako różnica - to rzadkie i lepiej to zgłosić niż przemilczeć.
/// </summary>
public static class SyncVerification
{
    public const double SampleFraction = 0.05;
    public const int SampleMin = 20;
    public const int SampleMax = 500;

    /// <summary>Opis do listy w oknie zadania (kolejność jak w enumie).</summary>
    public static string Label(SyncVerify v) => v switch
    {
        SyncVerify.Sample => L.T("próbka"),
        SyncVerify.Full => L.T("pełna"),
        _ => L.T("wyłączona"),
    };

    public static readonly SyncVerify[] Choices = { SyncVerify.Off, SyncVerify.Sample, SyncVerify.Full };

    public static string Hint => L.T($"Po kopiowaniu program czyta jeszcze raz źródło i cel i porównuje sumy SHA-256. Próbka: losowe 5% skopiowanych plików (co najmniej {SampleMin}, najwyżej {SampleMax}); pełna: wszystkie (synchronizacja trwa dłużej). Tylko foldery na dysku.");

    /// <summary>Ile plików sprawdzić w próbce: 5% skopiowanych, co najmniej 20, najwyżej 500 (nie więcej niż skopiowano).</summary>
    public static int SampleSize(int copied) =>
        copied <= 0 ? 0 : Math.Min(copied, Math.Clamp((int)Math.Ceiling(copied * SampleFraction), SampleMin, SampleMax));

    /// <summary>Pliki do sprawdzenia: wszystkie, losowa próbka (w kolejności kopiowania) albo żaden.</summary>
    public static List<T> Pick<T>(IReadOnlyList<T> copied, SyncVerify mode, Random rng)
    {
        if (mode == SyncVerify.Off || copied.Count == 0) return new();
        if (mode == SyncVerify.Full) return copied.ToList();
        int n = SampleSize(copied.Count);
        var idx = Enumerable.Range(0, copied.Count).ToArray();
        for (int i = 0; i < n; i++) // częściowe tasowanie Fishera-Yatesa
        {
            int j = rng.Next(i, idx.Length);
            (idx[i], idx[j]) = (idx[j], idx[i]);
        }
        return idx.Take(n).Order().Select(i => copied[i]).ToList();
    }

    /// <summary>SHA-256 pliku, czytanego strumieniem (przerywalne).</summary>
    public static byte[] Hash(string path, CancellationToken ct = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
        }
        return hash.GetHashAndReset();
    }

    /// <summary>Czy dwa pliki mają tę samą zawartość (rozmiar, potem SHA-256).</summary>
    public static bool SameContent(string a, string b, CancellationToken ct = default) =>
        new FileInfo(a).Length == new FileInfo(b).Length && Hash(a, ct).AsSpan().SequenceEqual(Hash(b, ct));

    /// <summary>Skopiowany plik w parze: pełne ścieżki i czy strona jest na serwerze.</summary>
    internal readonly record struct Copy(string Src, string Dst, bool SrcRemote, bool DstRemote);

    /// <summary>
    /// Weryfikacja po kopiach jednej pary: błędy i wpisy trafiają do <paramref name="result"/> (jak inne błędy
    /// synchronizacji), <paramref name="current"/> pokazuje sprawdzany plik w postępie.
    /// </summary>
    internal static void AfterCopy(SyncJob job, IReadOnlyList<Copy> copied, SyncResult result, Action<string> current, CancellationToken ct, Random? rng = null)
    {
        if (job.Verify == SyncVerify.Off || copied.Count == 0) return;
        void Log(string action, string path, string? error = null) => result.Log.Add(new SyncLogItem(DateTime.Now, action, path, 0, error));
        if (copied.Any(c => c.DstRemote))
        {
            Log(L.T("Weryfikacja pominięta (zdalny cel)"), "");
            return;
        }
        if (copied.Any(c => c.SrcRemote))
        {
            Log(L.T("Weryfikacja pominięta (zdalne źródło)"), "");
            return;
        }
        var check = Pick(copied, job.Verify, rng ?? new Random());
        int ok = 0;
        foreach (var c in check)
        {
            ct.ThrowIfCancellationRequested();
            current(c.Dst);
            string? problem;
            try
            {
                problem = SameContent(c.Src, c.Dst, ct) ? null : L.T("różna zawartość");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                problem = ex.Message;
            }
            if (problem == null)
            {
                ok++;
                continue;
            }
            result.Errors.Add(L.T($"Weryfikacja: {problem}: {c.Dst}"));
            Log(L.T("Weryfikacja"), c.Dst, problem);
        }
        Log(job.Verify == SyncVerify.Full
            ? L.T($"Weryfikacja SHA-256: zgodnych {ok} z {check.Count} skopiowanych plików")
            : L.T($"Weryfikacja SHA-256 (próbka): zgodnych {ok} z {check.Count} (skopiowano {copied.Count})"), "");
    }
}
