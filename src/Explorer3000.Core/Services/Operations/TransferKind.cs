namespace Explorer3000.Services;

/// <summary>
/// Co zlecił użytkownik. Wypakowanie i przywrócenie wersji też kopiują albo przenoszą pliki, ale okno ma mówić o zleceniu,
/// a nie o tym, jak program je wykonuje. Wartości zapisuje historia cofania: nowe dopisuj na końcu.
/// </summary>
public enum TransferKind { Copy, Move, Extract, Restore }

/// <summary>Teksty operacji na plikach, wspólne dla okien obu systemów.</summary>
public static class TransferWords
{
    public static TransferKind Of(bool isMove) => isMove ? TransferKind.Move : TransferKind.Copy;

    /// <summary>Nagłówek: „Kopiowanie”, „Wypakowywanie”…</summary>
    public static string Noun(TransferKind kind) => kind switch
    {
        TransferKind.Move => L.T("Przenoszenie"),
        TransferKind.Extract => L.T("Wypakowywanie"),
        TransferKind.Restore => L.T("Przywracanie"),
        _ => L.T("Kopiowanie"),
    };

    /// <summary>„Wypakowano 3 elementy (3,2 GB), pominięto 1”.</summary>
    /// <param name="continued">Dokończona po przerwaniu: ile elementów było zaznaczonych na początku.</param>
    public static string Summary(TransferKind kind, TransferResult result, int? continued = null)
    {
        // Reszta zaczętego folderu to osobne pliki, a użytkownik kopiował jeden folder.
        int done = continued is { } all && result.Errors.Count == 0 && result.Skipped == 0 ? all : result.Done;
        // Przerwana: ile plików zdążyło (Done to skończone pozycje z zaznaczenia - przy folderze 0).
        var summary = result.Cancelled && result.ItemsTotal > 0 ? Part(kind, result.Items, result.ItemsTotal) : Whole(kind, Fmt.Count(done));
        if (result.Bytes > 0) summary += $" ({Fmt.Size(result.Bytes)})";
        if (result.Skipped > 0) summary += L.T($", pominięto {result.Skipped}");
        if (result.Errors.Count > 0) summary += L.T($", błędy: {result.Errors.Count}");
        if (result.Left.Count > 0) summary += L.T(", podłączone dyski zostały w źródle");
        // Z NTFS, FAT i exFAT. Program po dwukliku sam pyta o nadanie prawa, dla skryptu jest pole we Właściwościach.
        if (result.LostExecute > 0) summary += L.T($", programy i skrypty bez prawa wykonywania: {result.LostExecute}");
        if (result.LostAttributes > 0) summary += L.T($", bez etykiet i dodatkowych atrybutów: {result.LostAttributes}");
        return result.Cancelled ? L.T($"Przerwano: {summary}") : summary;
    }

    /// <summary>
    /// Czy po operacji obiecać „Cofnij” i co napisać na pasku stanu. Zastąpiony plik wraca tylko z kosza: kopiowanie,
    /// które zastąpiło pliki bez kosza i nic więcej nie zrobiło, nie ma czego cofnąć.
    /// </summary>
    public static (bool Offer, string Note) UndoPromise(bool isMove, IReadOnlyList<TransferDone> steps)
    {
        int replaced = steps.Count(s => s.Overwrote && s.Replaced == null);
        if (replaced == 0)
            return (true, steps.Any(s => s.Replaced != null) ? L.T(" (stare wersje są w koszu, Ctrl+Z je przywraca)") : L.T(" (Ctrl+Z cofa)"));
        return isMove || replaced < steps.Count
            ? (true, L.T($" (Ctrl+Z cofa, ale zastąpione pliki nie wrócą: {replaced:N0})"))
            : (false, L.T(" (zastąpionych plików nie da się przywrócić)"));
    }

    /// <summary>Pierwsze zdanie okna „Pliki już istnieją”. O pozostałych elementach tylko wtedy, gdy jakieś są.</summary>
    /// <param name="total">Wszystkie elementy operacji, razem z tymi, które już istnieją.</param>
    public static string Conflicts(int count, int total, string folder)
    {
        string first = count == 1 ? L.T($"Plik o tej nazwie już jest w folderze „{folder}”.") : L.T($"Pliki o tych nazwach już są w folderze „{folder}”.");
        int rest = total - count;
        return rest <= 0 ? first : first + " " + L.T($"Bez pytania {L.Pl(rest, "pójdzie", "pójdą", "pójdzie")} {rest:N0} {L.Pl(rest, "pozostały element", "pozostałe elementy", "pozostałych elementów")}.");
    }

    static string Whole(TransferKind kind, string count) => kind switch
    {
        TransferKind.Move => L.T($"Przeniesiono {count}"),
        TransferKind.Extract => L.T($"Wypakowano {count}"),
        TransferKind.Restore => L.T($"Przywrócono {count}"),
        _ => L.T($"Skopiowano {count}"),
    };

    static string Part(TransferKind kind, int done, int total)
    {
        var files = L.Pl(total, "pliku", "plików", "plików");
        return kind switch
        {
            TransferKind.Move => L.T($"przeniesiono {done:N0} z {total:N0} {files}"),
            TransferKind.Extract => L.T($"wypakowano {done:N0} z {total:N0} {files}"),
            TransferKind.Restore => L.T($"przywrócono {done:N0} z {total:N0} {files}"),
            _ => L.T($"skopiowano {done:N0} z {total:N0} {files}"),
        };
    }

    /// <summary>Opis do cofnięcia: „wypakowanie do „Zdjęcia” (3 elementy)”.</summary>
    internal static string Describe(TransferKind kind, string target, string count) => kind switch
    {
        TransferKind.Move => L.T($"przeniesienie do „{target}” ({count})"),
        TransferKind.Extract => L.T($"wypakowanie do „{target}” ({count})"),
        _ => L.T($"kopiowanie do „{target}” ({count})"),
    };
}
