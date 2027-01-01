using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using Explorer3000.Models;

namespace Explorer3000.Services;

public enum HashState { None, Pending, Done, OnDemand, Error }

/// <summary>Wynik analizy pliku. Niezmienny: każdy etap tworzy nową kopię (with), więc kolumny same się odświeżają.</summary>
public sealed record AnalysisResult
{
    public HashState Hash { get; init; } = HashState.None;
    public string? Sha256 { get; init; }
    public string? Sha1 { get; init; }
    public string? Md5 { get; init; }
    public double? Entropy { get; init; }

    public bool Signable { get; init; }
    public bool SignatureDone { get; init; }
    public string SignatureStatus { get; init; } = "";
    public bool SignatureAlert { get; init; }
    public SignatureInfo? Signature { get; init; }

    /// <summary>Strefa Mark-of-the-Web (Windows). Na Linuxie null.</summary>
    public int? MotwZone { get; init; }
    /// <summary>Adres pobrania: Zone.Identifier na Windows, xattr user.xdg.origin.url na Linuxie.</summary>
    public string? HostUrl { get; init; }
    public string? ReferrerUrl { get; init; }
    /// <summary>Alternatywne strumienie NTFS (Windows) albo rozszerzone atrybuty (Linux).</summary>
    public int AdsCount { get; init; }

    public string Company { get; init; } = "";
    public string Version { get; init; } = "";
    public string OrigName { get; init; } = "";
    public bool OrigNameAlert { get; init; }

    string HashText(string? value) => Hash switch
    {
        HashState.Done => value ?? "",
        HashState.Pending => "…",
        HashState.OnDemand => L.T("Oblicz (F9)"),
        HashState.Error => L.T("błąd odczytu"),
        _ => "",
    };

    public string Sha256Text => Hash == HashState.Done && Sha256 != null ? Sha256[..12] + "…" + Sha256[^4..] : HashText(Sha256);
    public string Sha1Text => HashText(Sha1);
    public string Md5Text => HashText(Md5);
    public string EntropyText => Entropy is double e ? e.ToString("0.00") : Hash == HashState.Done ? "" : HashText(null);

    public string SignatureText => !Signable ? ""
        : SignatureDone ? SignatureStatus
        : Hash == HashState.OnDemand ? L.T("Oblicz (F9)")
        : "…";

    public string MotwText
    {
        get
        {
            var host = AnalysisText.HostOf(HostUrl) ?? AnalysisText.HostOf(ReferrerUrl);
            if (MotwZone is int z) return host != null ? $"{AnalysisText.ZoneName(z)} · {host}" : AnalysisText.ZoneName(z);
            return host ?? "";
        }
    }

    public string AdsText => AdsCount > 0 ? AdsCount.ToString() : "";

    public bool IsComplete => Hash is HashState.Done or HashState.Error && (!Signable || SignatureDone);
}

public sealed record SignatureInfo(string Status, string? Signer, bool Valid, bool Catalog, bool Alert, List<string> Chain, int HResult);

/// <summary>Część analizy zależna od systemu (MotW/xattr, podpisy, metadane).</summary>
public interface IFileInspector
{
    AnalysisResult Quick(string path);
    bool IsSignable(string path);
    SignatureInfo VerifySignature(string path);
}

/// <summary>Hashe i entropia jednym czytaniem pliku.</summary>
public static class Hasher
{
    static void RefuseSpecial(string path)
    {
        if (PathUtil.IsSpecialFile(path)) throw new IOException(L.T($"„{Path.GetFileName(path)}” to potok, gniazdo albo urządzenie - nie ma czego odczytać"));
    }

    public static (string Sha256, string Sha1, string Md5, double Entropy) Hashes(string path, CancellationToken ct)
    {
        RefuseSpecial(path);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var histogram = new long[256];
        long total = 0;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1 << 20, FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            var span = buffer.AsSpan(0, read);
            sha256.AppendData(span);
            sha1.AppendData(span);
            md5.AppendData(span);
            foreach (var b in span) histogram[b]++;
            total += read;
        }

        double entropy = 0;
        if (total > 0)
        {
            foreach (var count in histogram)
            {
                if (count == 0) continue;
                double p = (double)count / total;
                entropy -= p * Math.Log2(p);
            }
        }

        return (Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(),
                Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant(),
                Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(),
                entropy);
    }

    /// <summary>
    /// Sam SHA-256 (małe litery, hex) z pierwszych <paramref name="limit"/> bajtów albo z całego pliku (limit &lt; 0).
    /// <paramref name="read"/> dostaje liczbę bajtów po każdym kawałku (pasek postępu). Używane przez szukanie duplikatów.
    /// </summary>
    public static string Sha256(string path, CancellationToken ct, long limit = -1, Action<int>? read = null)
    {
        RefuseSpecial(path);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var fs = AccessTimes.OpenKeepingAccessTime(path, 1 << 16,
            limit >= 0 && limit <= 1 << 16 ? FileOptions.None : FileOptions.SequentialScan);
        var buffer = new byte[limit >= 0 ? (int)Math.Min(limit, 1 << 20) : 1 << 20];
        long left = limit >= 0 ? limit : long.MaxValue;
        while (left > 0)
        {
            ct.ThrowIfCancellationRequested();
            int n = fs.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (n <= 0) break;
            sha256.AppendData(buffer.AsSpan(0, n));
            left -= n;
            read?.Invoke(n);
        }
        return Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant();
    }
}

/// <summary>
/// Jeden wątek w tle o niskim priorytecie. Liczy tylko to, o co poproszą panele,
/// a wyniki trzyma w pamięci do zamknięcia aplikacji.
/// </summary>
public sealed class AnalysisWorker
{
    public static AnalysisWorker Instance { get; } = new();

    /// <summary>Ustawiane przy starcie przez aplikację danego systemu.</summary>
    public IFileInspector Inspector { get; set; } = new NullInspector();
    public Func<AppConfig> Config { get; set; } = () => new AppConfig();

    /// <summary>Opcjonalne obniżenie priorytetu wątku (na Windows także priorytet dysku).</summary>
    public Action? LowerThreadPriority { get; set; }

    sealed record Job(FileItem Item, bool Force, CancellationToken Token, Action<Action> Post);

    readonly BlockingCollection<Job> _queue = new();
    readonly ConcurrentDictionary<string, AnalysisResult> _cache = new(PathUtil.Comparer);
    readonly ConcurrentDictionary<string, DriveType> _driveTypes = new(PathUtil.Comparer);
    Thread? _thread;

    /// <summary>Zgłaszane na wątku UI (przez Post) po każdej aktualizacji wyniku.</summary>
    public event Action<FileItem>? Updated;

    static string Key(FileItem i) => $"{i.FullPath}|{i.Size}|{i.Modified.Ticks}";

    public bool TryGetCached(FileItem item, out AnalysisResult result) => _cache.TryGetValue(Key(item), out result!);

    public void Enqueue(FileItem item, bool force, CancellationToken token, Action<Action> post)
    {
        if (item.IsDirectory || item.IsDrive) return;
        if (!force && TryGetCached(item, out var cached) && (cached.IsComplete || cached.Hash == HashState.OnDemand))
        {
            if (!ReferenceEquals(item.A, cached)) item.A = cached;
            return;
        }
        EnsureThread();
        _queue.Add(new Job(item, force, token, post));
    }

    void EnsureThread()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Explorer3000 analiza" };
        _thread.Start();
    }

    void Loop()
    {
        try { LowerThreadPriority?.Invoke(); } catch { }

        foreach (var job in _queue.GetConsumingEnumerable())
        {
            if (job.Token.IsCancellationRequested) continue;
            try
            {
                Process(job);
            }
            catch
            {
                // pojedynczy plik nie może zatrzymać kolejki
            }
        }
    }

    void Process(Job job)
    {
        var item = job.Item;
        var key = Key(item);
        var path = item.FullPath;

        if (!_cache.TryGetValue(key, out var r))
        {
            r = Inspector.Quick(path) with { Hash = HashState.Pending };
            Publish(job, key, r);
        }
        else if (job.Force && r.Hash == HashState.OnDemand)
        {
            r = r with { Hash = HashState.Pending };
            Publish(job, key, r);
        }

        if (r.IsComplete)
        {
            // Policzony w czasie czekania w kolejce (poprzednim zleceniem): wiersz po odświeżeniu to nowy obiekt.
            Publish(job, key, r);
            return;
        }

        if (!job.Force && !ShouldAutoAnalyze(item))
        {
            Publish(job, key, r with { Hash = HashState.OnDemand });
            return;
        }

        if (job.Token.IsCancellationRequested && !job.Force)
        {
            _cache.TryRemove(key, out _);
            return;
        }

        if (r.Hash != HashState.Done)
        {
            try
            {
                var (s256, s1, m5, ent) = Hasher.Hashes(path, job.Force ? CancellationToken.None : job.Token);
                r = r with { Hash = HashState.Done, Sha256 = s256, Sha1 = s1, Md5 = m5, Entropy = ent };
            }
            catch (OperationCanceledException)
            {
                _cache.TryRemove(key, out _);
                return;
            }
            catch
            {
                r = r with { Hash = HashState.Error };
            }
            Publish(job, key, r);
        }

        if (r.Signable && !r.SignatureDone)
        {
            var sig = Inspector.VerifySignature(path);
            r = r with { SignatureDone = true, SignatureStatus = sig.Status, SignatureAlert = sig.Alert, Signature = sig };
            Publish(job, key, r);
        }
    }

    void Publish(Job job, string key, AnalysisResult r)
    {
        _cache[key] = r;
        job.Post(() =>
        {
            job.Item.A = r;
            Updated?.Invoke(job.Item);
        });
    }

    bool ShouldAutoAnalyze(FileItem item)
    {
        var cfg = Config();
        if (item.Size is long size && size > (long)cfg.AnalystMaxFileSizeMb * 1024 * 1024) return false;

        var root = Path.GetPathRoot(item.FullPath) ?? "";
        if (root.StartsWith(@"\\")) return cfg.AnalystAutoOnNetwork;
        var type = OperatingSystem.IsWindows()
            ? _driveTypes.GetOrAdd(root, r =>
            {
                try { return new DriveInfo(r).DriveType; }
                catch { return DriveType.Unknown; }
            })
            : LinuxDriveType(item.FullPath, FileSystems.Mounts());
        return type switch
        {
            DriveType.Network => cfg.AnalystAutoOnNetwork,
            DriveType.Removable or DriveType.CDRom => cfg.AnalystAutoOnRemovable,
            _ => true,
        };
    }

    /// <summary>
    /// Na Linuxie typ po wpisie w <c>mountinfo</c> (bez pytania samego dysku - martwy udział zawiesiłby wątek).
    /// <see cref="DriveInfo.DriveType"/> nie zna sshfs, rclone ani WebDAV, więc „tylko na dyskach lokalnych”
    /// liczyło mimo to skróty plików z serwera i z chmury, czyli je pobierało.
    /// </summary>
    internal static DriveType LinuxDriveType(string path, IReadOnlyList<MountEntry> mounts)
    {
        if (FileSystems.MountOf(path, mounts) is not { } mount) return DriveType.Fixed;
        if (mount.FsType is "nfs" or "nfs4" or "cifs" or "smb3" or "9p" or "ceph" or "afs" or "davfs" or "glusterfs" or "rclone" or "sshfs"
            or "fuse" or "fuse.sshfs" or "fuse.rclone" or "fuse.gvfsd-fuse" or "fuse.davfs" or "fuse.s3fs" or "fuse.curlftpfs" or "fuse.glusterfs")
            return DriveType.Network;
        if (mount.FsType is "iso9660" or "udf") return DriveType.CDRom;
        var name = mount.MountPoint;
        return name.StartsWith("/media/", StringComparison.Ordinal) || name.StartsWith("/run/media/", StringComparison.Ordinal)
            ? DriveType.Removable : DriveType.Fixed;
    }

    /// <summary>Jednorazowe pełne liczenie poza kolejką (okna "Policz sumę kontrolną", "Podpis").</summary>
    public async Task<AnalysisResult> AnalyzeNowAsync(string path)
    {
        return await Task.Run(() =>
        {
            var r = Inspector.Quick(path);
            try
            {
                var (s256, s1, m5, ent) = Hasher.Hashes(path, CancellationToken.None);
                r = r with { Hash = HashState.Done, Sha256 = s256, Sha1 = s1, Md5 = m5, Entropy = ent };
            }
            catch
            {
                r = r with { Hash = HashState.Error };
            }
            if (r.Signable)
            {
                var sig = Inspector.VerifySignature(path);
                r = r with { SignatureDone = true, SignatureStatus = sig.Status, SignatureAlert = sig.Alert, Signature = sig };
            }
            return r;
        });
    }

    sealed class NullInspector : IFileInspector
    {
        public AnalysisResult Quick(string path) => new();
        public bool IsSignable(string path) => false;
        public SignatureInfo VerifySignature(string path) => new("", null, false, false, false, new List<string>(), 0);
    }
}
