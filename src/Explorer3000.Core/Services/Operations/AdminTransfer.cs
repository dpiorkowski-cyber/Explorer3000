using System.Text;
using System.Text.Json;

namespace Explorer3000.Services;

/// <summary>Wynik operacji dokończonej przez administratora.</summary>
/// <param name="Steps">Całość, razem z tym, co wcześniej zrobił sam użytkownik.</param>
/// <param name="CanUndo">Użytkownik da radę cofnąć to bez administratora.</param>
/// <param name="Journal">Dziennik do kolejnej próby; null, gdy wszystko się udało.</param>
public sealed record AdminResult(TransferResult Result, List<TransferDone> Steps, bool CanUndo, string? Journal);

/// <summary>
/// „Zrób to jako administrator”: resztę jednej operacji, której system odmówił użytkownikowi, wykonuje drugi proces
/// programu uruchomiony przez pkexec, bez okna. Dostaje na wejściu dziennik tej operacji (<see cref="TransferJournal"/>),
/// na wyjście pisze postęp i dalszy ciąg dziennika. Nie czyta ani nie zapisuje niczego w ustawieniach użytkownika.
/// </summary>
public static class AdminTransfer
{
    public const string Flag = "--operacja-administratora";

    // Pierwszy znak każdego wiersza odpowiedzi.
    const char JournalLine = 'J', ProgressLine = 'P', ResultLine = 'R';

    sealed record Reply(int Done, int Skipped, List<string> Errors, int Denied, bool Cancelled, long Bytes, long Milliseconds, int Items, int ItemsTotal,
        int LostExecute, int LostAttributes);

    /// <summary>Strona administratora: cała praca procesu. Koniec wejścia (program użytkownika zniknął) przerywa.</summary>
    /// <returns>Kod wyjścia; błędy operacji idą w odpowiedzi, nie w kodzie.</returns>
    public static int Serve(Stream input, Stream output)
    {
        using var reader = new StreamReader(input, Encoding.UTF8);
        var lines = TransferJournal.Read(reader, untilEmpty: true);
        if (lines.Count == 0 || lines[0].Header is not { } header) return 2;

        using var stop = new CancellationTokenSource();
        var wire = new Lock();
        void Send(char kind, object value)
        {
            try
            {
                lock (wire)
                {
                    output.WriteByte((byte)kind);
                    JsonSerializer.Serialize(output, value, value.GetType(), TransferJournal.Json);
                    output.WriteByte((byte)'\n');
                    output.Flush();
                }
            }
            catch (IOException) { stop.Cancel(); } // nikt już nie słucha
        }
        new Thread(() =>
        {
            try { reader.ReadLine(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true }.Start();

        TransferResult result;
        CopyOwner.Follow(header.IsMove);
        try
        {
            var before = new UnfinishedTransfer("", lines, otherBoot: false);
            var plan = before.Plan(stop.Token);
            // O to nikt nie pytał (użytkownik mógł tego nawet nie widzieć), więc zostaje to, co jest.
            foreach (var s in plan.Steps.Where(s => s is { IsConflict: true, IsDecided: false })) s.Choice = ConflictChoice.Skip;
            var journal = before.Continue(plan, h => TransferJournal.To(line => Send(JournalLine, line), h))!;
            result = Transfer.Execute(plan, new Direct(p => Send(ProgressLine, p)), stop.Token, Transfer.Measure(plan, stop.Token), null, journal);
        }
        catch (OperationCanceledException) { result = new TransferResult(0, 0, []) { Cancelled = true }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            result = new TransferResult(0, 0, [ex.Message]);
        }
        finally { CopyOwner.Stop(); }
        Send(ResultLine, new Reply(result.Done, result.Skipped, result.Errors, result.Denied, result.Cancelled, result.Bytes,
            (long)result.Duration.TotalMilliseconds, result.Items, result.ItemsTotal, result.LostExecute, result.LostAttributes));
        return 0;
    }

    /// <summary>Bez kolejki wątku okna: kolejność wierszy ma być taka jak zdarzeń.</summary>
    sealed class Direct(Action<Sync.SyncProgress> report) : IProgress<Sync.SyncProgress>
    {
        public void Report(Sync.SyncProgress value) => report(value);
    }

    /// <summary>
    /// Strona użytkownika: oddaje dziennik i słucha do końca. Nowy dziennik zastępuje stary, gdy tylko administrator zacznie
    /// pracę, więc po awarii w połowie operację nadal da się dokończyć albo cofnąć. Null: administrator nic nie zrobił,
    /// np. nikt nie podał hasła.
    /// </summary>
    public static AdminResult? Follow(string journal, Stream toAdmin, Stream fromAdmin, IProgress<Sync.SyncProgress>? progress, CancellationToken ct)
    {
        var writer = new StreamWriter(toAdmin, new UTF8Encoding(false)) { NewLine = "\n" };
        void Tell(string text)
        {
            try
            {
                lock (writer)
                {
                    writer.WriteLine(text);
                    writer.Flush();
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { } // pkexec bez hasła już nie czyta
        }
        Tell(File.ReadAllText(journal).TrimEnd('\n') + "\n");
        var cancel = ct.Register(() => Tell("stop"));

        TransferJournal? copy = null;
        Reply? reply = null;
        using var reader = new StreamReader(fromAdmin, Encoding.UTF8);
        while (reply == null && reader.ReadLine() is { } text)
        {
            if (text.Length < 2) continue;
            T? Parse<T>() => JsonSerializer.Deserialize<T>(text.AsSpan(1), TransferJournal.Json);
            try
            {
                if (text[0] == ProgressLine && Parse<Sync.SyncProgress>() is { } p) progress?.Report(p);
                else if (text[0] == ResultLine) reply = Parse<Reply>();
                else if (text[0] == JournalLine && Parse<TransferJournal.Line>() is { } line)
                {
                    if (line.Header is not { } header) copy?.Append(line);
                    else if ((copy ??= TransferJournal.Create(header)) != null) TransferJournal.TryDelete(journal);
                }
            }
            catch (JsonException) { } // ucięty wiersz zabitego procesu
        }
        cancel.Dispose();
        try { writer.Dispose(); } // koniec wejścia: administrator kończy pracę
        catch (IOException) { }
        if (reply == null && copy == null) return null;
        var result = reply == null
            ? new TransferResult(0, 0, [L.T("Program działający jako administrator skończył pracę przed czasem.")])
            : new TransferResult(reply.Done, reply.Skipped, reply.Errors)
            {
                Denied = reply.Denied, Cancelled = reply.Cancelled, Bytes = reply.Bytes, Duration = TimeSpan.FromMilliseconds(reply.Milliseconds),
                Items = reply.Items, ItemsTotal = reply.ItemsTotal, LostExecute = reply.LostExecute, LostAttributes = reply.LostAttributes,
            };
        copy?.Dispose();
        var path = copy?.FilePath ?? journal;
        var now = UnfinishedTransfer.Load(path);
        // Przerwana zostaje z dziennikiem: ten, kto pyta, sam decyduje, czy proponować ją jeszcze raz.
        if (result.Errors.Count == 0 && !result.Cancelled) TransferJournal.TryDelete(path);
        return new AdminResult(result, now?.Steps(withUnfinished: true) ?? [], now != null && CanUndo(now), File.Exists(path) ? path : null);
    }

    static bool CanUndo(UnfinishedTransfer done) =>
        TreeDelete.CanWriteTo(done.TargetDir) && (!done.IsMove || done.Sources.All(s => TreeDelete.CanWriteTo(Path.GetDirectoryName(s) ?? "/")));
}
