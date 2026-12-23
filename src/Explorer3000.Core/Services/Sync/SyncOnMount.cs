using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// „Uruchom, gdy podłączę dysk celu” (4.9): które zadania ruszyć, gdy pojawi się dysk o danym UUID. Bez odczytu
/// systemu - listę zamontowanych UUID podaje wołający (Linux: /proc/mounts + /dev/disk/by-uuid).
/// </summary>
public static class SyncOnMount
{
    /// <summary>
    /// UUID dysków celu zadania: strony, do których zadanie pisze, z zapamiętanym dyskiem (znacznik celu). Dysk
    /// systemowy („/”) pomijamy - jest zawsze zamontowany, więc nie ma czego „podłączać”.
    /// </summary>
    public static List<string> TargetUuids(SyncJob job)
    {
        var list = new List<string>();
        foreach (var pair in job.Pairs)
        {
            foreach (var right in new[] { false, true })
            {
                if (!SyncTargets.IsGuarded(job.Mode, right)) continue;
                if (SyncTargets.Recorded(pair, right) is not { FsUuid: { Length: > 0 } uuid } rec) continue;
                if (rec.Mount == "/") continue;
                if (!list.Contains(uuid, StringComparer.OrdinalIgnoreCase)) list.Add(uuid);
            }
        }
        return list;
    }

    /// <summary>Czy pokazać opcję w oknie zadania (cel ma zapamiętany dysk).</summary>
    public static bool CanOffer(SyncJob job) => TargetUuids(job).Count > 0;

    /// <summary>Zadania z włączoną opcją, których dysk celu właśnie się pojawił (każde raz, w kolejności konfiguracji).</summary>
    public static List<SyncJob> JobsFor(IEnumerable<SyncJob> jobs, IReadOnlyCollection<string> appeared)
    {
        if (appeared.Count == 0) return new List<SyncJob>();
        return jobs.Where(j => j.RunOnTargetMount && TargetUuids(j).Any(u => appeared.Contains(u, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>
    /// UUID zamontowanych systemów plików (Linux): urządzenie z <c>/dev/disk/by-uuid/&lt;uuid&gt;</c> jest źródłem
    /// któregoś wpisu w <c>/proc/mounts</c>. Ścieżki porównywane po rozwinięciu dowiązań
    /// (<c>/dev/mapper/luks-…</c> i <c>../../dm-0</c> to to samo urządzenie).
    /// </summary>
    /// <param name="byUuid">UUID → urządzenie (cel dowiązania w <c>/dev/disk/by-uuid</c>, już rozwinięty).</param>
    /// <param name="realPath">Rozwinięcie dowiązań źródła montowania.</param>
    public static List<string> MountedUuids(IEnumerable<MountLine> mounts, IReadOnlyDictionary<string, string> byUuid, Func<string, string> realPath)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in mounts)
        {
            if (!m.Source.StartsWith("/dev/", StringComparison.Ordinal)) continue;
            sources.Add(m.Source);
            sources.Add(realPath(m.Source));
        }
        return byUuid.Where(kv => sources.Contains(kv.Value)).Select(kv => kv.Key).ToList();
    }
}

/// <summary>
/// Śledzi zamontowane dyski (po UUID) między kolejnymi odczytami. Pierwszy odczyt to stan wyjściowy (dyski
/// podłączone przed startem programu nie uruchamiają zadań); potem każde pojawienie się UUID to jedno zdarzenie -
/// następne dopiero po odłączeniu i ponownym podłączeniu.
/// </summary>
public sealed class MountWatch
{
    HashSet<string>? _known;

    /// <summary>UUID, które pojawiły się od poprzedniego odczytu (przy pierwszym - pusta lista).</summary>
    public List<string> Update(IEnumerable<string> mounted)
    {
        var now = new HashSet<string>(mounted, StringComparer.OrdinalIgnoreCase);
        var appeared = _known == null ? new List<string>() : now.Where(u => !_known.Contains(u)).ToList();
        _known = now;
        return appeared;
    }
}
