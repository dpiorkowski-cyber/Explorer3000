namespace Explorer3000.Android.Services;

/// <summary>
/// Schowek programu: „Kopiuj” / „Przenieś” zapamiętuje elementy, „Wklej tutaj” w dowolnym folderze (i panelu)
/// wykonuje operację. Ścieżki lokalne albo adresy serwerów (sftp://, ftp://, ftps://).
/// </summary>
public static class FileClipboard
{
    public static IReadOnlyList<string> Paths { get; private set; } = Array.Empty<string>();
    public static bool IsMove { get; private set; }
    public static bool IsEmpty => Paths.Count == 0;

    /// <summary>Zmiana zawartości (w wątku UI).</summary>
    public static event Action? Changed;

    public static void Set(IReadOnlyList<string> paths, bool move)
    {
        Paths = paths.ToList();
        IsMove = move;
        Changed?.Invoke();
    }

    public static void Clear()
    {
        if (Paths.Count == 0) return;
        Paths = Array.Empty<string>();
        Changed?.Invoke();
    }
}
