using System.Diagnostics;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// Wypakowanie systemowym <c>tar</c> (Linux) wprost do celu: z prawami, dowiązaniami i każdą kompresją, którą zna tar.
/// Archiwum podajemy mu na wejście, więc wiadomo, ile już przeczytał.
/// </summary>
public static class SystemTar
{
    /// <summary>Czytając z wejścia, tar sam nie rozpoznaje kompresji. Decydują pierwsze bajty, nie nazwa pliku.</summary>
    internal static string? Filter(ReadOnlySpan<byte> head) =>
        head.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]) ? "--gzip"
        : head.StartsWith("BZh"u8) ? "--bzip2"
        : head.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]) ? "--xz"
        : head.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD]) ? "--zstd"
        : head.StartsWith("LZIP"u8) ? "--lzip"
        : head.StartsWith((ReadOnlySpan<byte>)[0x5D, 0x00, 0x00]) ? "--lzma"
        : head.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x9D]) ? "--uncompress"
        : null;

    /// <summary>
    /// GNU tar sam pomija ścieżki bezwzględne i z <c>..</c>, właściciel plików to bieżący użytkownik. Przerwanie zatrzymuje
    /// tar, a to, co zdążył wypakować, zostaje.
    /// </summary>
    /// <returns>Komunikat błędu albo null.</returns>
    public static async Task<string?> ExtractAsync(string archive, string targetDir, IProgress<SyncProgress>? progress, CancellationToken ct, Action? checkpoint = null)
    {
        await using var source = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var buffer = new byte[1 << 20];
        int n = await source.ReadAtLeastAsync(buffer, 8, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        var psi = new ProcessStartInfo("tar")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
        };
        psi.ArgumentList.Add("--extract");
        if (Filter(buffer.AsSpan(0, n)) is { } filter) psi.ArgumentList.Add(filter);
        foreach (var a in new[] { "--no-same-owner", "--file=-", "--directory=" + targetDir }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            long done = 0, total = source.Length;
            try
            {
                var input = p.StandardInput.BaseStream;
                while (n > 0)
                {
                    await input.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    progress?.Report(new SyncProgress(done, Math.Max(done, total), 0, 0, archive, targetDir));
                    checkpoint?.Invoke();
                    ct.ThrowIfCancellationRequested();
                    n = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
                }
            }
            catch (IOException) when (HasClosedInput(p)) { } // tar skończył wcześniej: o powodzie mówi kod wyjścia
            try { p.StandardInput.Close(); } catch (IOException) { }
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        await stdout.ConfigureAwait(false);
        var error = (await stderr.ConfigureAwait(false)).Trim();
        return p.ExitCode == 0 ? null : error.Length > 0 ? error : "tar: " + p.ExitCode;
    }

    /// <summary>Zerwany potok to koniec tara, a błąd odczytu archiwum przychodzi, gdy tar nadal czeka.</summary>
    static bool HasClosedInput(Process p) => p.WaitForExit(2000);
}
