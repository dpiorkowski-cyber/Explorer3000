using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Threading;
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

    public int? MotwZone { get; init; }
    public string? HostUrl { get; init; }
    public string? ReferrerUrl { get; init; }
    public int AdsCount { get; init; }

    public string Company { get; init; } = "";
    public string Version { get; init; } = "";
    public string OrigName { get; init; } = "";
    public bool OrigNameAlert { get; init; }

    // ---- teksty do kolumn
    string HashText(string? value) => Hash switch
    {
        HashState.Done => value ?? "",
        HashState.Pending => "…",
        HashState.OnDemand => "Oblicz (F9)",
        HashState.Error => "błąd odczytu",
        _ => "",
    };

    public string Sha256Text => Hash == HashState.Done && Sha256 != null ? Sha256[..12] + "…" + Sha256[^4..] : HashText(Sha256);
    public string Sha1Text => HashText(Sha1);
    public string Md5Text => HashText(Md5);
    public string EntropyText => Entropy is double e ? e.ToString("0.00") : Hash == HashState.Done ? "" : HashText(null);

    public string SignatureText => !Signable ? ""
        : SignatureDone ? SignatureStatus
        : Hash == HashState.OnDemand ? "Oblicz (F9)"
        : "…";

    public string MotwText
    {
        get
        {
            if (MotwZone is not int z) return "";
            var host = Analyzer.HostOf(HostUrl) ?? Analyzer.HostOf(ReferrerUrl);
            return host != null ? $"{Analyzer.ZoneName(z)} · {host}" : Analyzer.ZoneName(z);
        }
    }

    public string AdsText => AdsCount > 0 ? AdsCount.ToString() : "";

    public bool IsComplete => Hash is HashState.Done or HashState.Error && (!Signable || SignatureDone);
}

public sealed record SignatureInfo(string Status, string? Signer, bool Valid, bool Catalog, bool Alert, List<string> Chain, int HResult);

/// <summary>Analiza pojedynczego pliku (wywoływana z wątku w tle).</summary>
public static class Analyzer
{
    static readonly HashSet<string> PeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".sys", ".ocx", ".cpl", ".scr", ".drv", ".efi", ".mui", ".com", ".ax" };

    static readonly HashSet<string> SignableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".ocx", ".cpl", ".scr", ".drv", ".efi", ".mui", ".com", ".ax",
        ".msi", ".msp", ".msix", ".appx", ".cab", ".cat", ".ps1", ".psm1", ".psd1", ".vbs", ".js", ".wsf",
    };

    public static bool IsSignable(string path) => SignableExtensions.Contains(Path.GetExtension(path));

    public static string ZoneName(int zone) => zone switch
    {
        0 => "Komputer lokalny",
        1 => "Intranet",
        2 => "Zaufane",
        3 => "Internet",
        4 => "Niezaufane",
        _ => $"Strefa {zone}",
    };

    public static string? HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? u.Host : null;
    }

    /// <summary>Tanie informacje: Mark-of-the-Web, ADS, metadane pliku wykonywalnego.</summary>
    public static AnalysisResult Quick(string path)
    {
        var (zone, host, referrer) = ReadMotw(path);
        int ads = ListStreams(path).Count;
        string company = "", version = "", orig = "";
        bool alert = false;
        if (PeExtensions.Contains(Path.GetExtension(path)))
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                company = vi.CompanyName?.Trim() ?? "";
                version = vi.FileVersion?.Trim() ?? "";
                orig = vi.OriginalFilename?.Trim() ?? "";
                alert = orig.Length > 0 && !NamesMatch(Path.GetFileName(path), orig);
            }
            catch { }
        }
        return new AnalysisResult
        {
            Signable = IsSignable(path),
            MotwZone = zone,
            HostUrl = host,
            ReferrerUrl = referrer,
            AdsCount = ads,
            Company = company,
            Version = version,
            OrigName = orig,
            OrigNameAlert = alert,
        };
    }

    static bool NamesMatch(string fileName, string original)
    {
        static string Strip(string s)
        {
            s = s.Trim();
            if (s.EndsWith(".mui", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
            return s;
        }
        var a = Strip(fileName);
        var b = Strip(original);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase) && Path.GetExtension(b).Length == 0;
    }

    public static (int? Zone, string? HostUrl, string? ReferrerUrl) ReadMotw(string path)
    {
        try
        {
            var text = File.ReadAllText(path + ":Zone.Identifier");
            int? zone = null;
            string? host = null, referrer = null;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (key.Equals("ZoneId", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out var z)) zone = z;
                else if (key.Equals("HostUrl", StringComparison.OrdinalIgnoreCase)) host = value;
                else if (key.Equals("ReferrerUrl", StringComparison.OrdinalIgnoreCase)) referrer = value;
            }
            return (zone, host, referrer);
        }
        catch
        {
            return (null, null, null);
        }
    }

    public static string? ReadMotwRaw(string path)
    {
        try { return File.ReadAllText(path + ":Zone.Identifier"); }
        catch { return null; }
    }

    public static void RemoveMotw(string path) => File.Delete(path + ":Zone.Identifier");

    // ---------------------------------------------------------- ADS

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WIN32_FIND_STREAM_DATA
    {
        public long StreamSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string cStreamName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstStreamW(string lpFileName, int InfoLevel, out WIN32_FIND_STREAM_DATA lpFindStreamData, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool FindNextStreamW(IntPtr hFindStream, out WIN32_FIND_STREAM_DATA lpFindStreamData);

    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr hFindFile);

    /// <summary>Alternatywne strumienie danych (bez głównego ::$DATA).</summary>
    public static List<(string Name, long Size)> ListStreams(string path)
    {
        var list = new List<(string, long)>();
        IntPtr h = FindFirstStreamW(path, 0, out var data, 0);
        if (h == new IntPtr(-1)) return list;
        try
        {
            do
            {
                var name = data.cStreamName ?? "";
                if (name.Length == 0 || name == "::$DATA") continue;
                if (name.StartsWith(':')) name = name[1..];
                if (name.EndsWith(":$DATA")) name = name[..^6];
                list.Add((name, data.StreamSize));
            }
            while (FindNextStreamW(h, out data));
        }
        finally
        {
            FindClose(h);
        }
        return list;
    }

    // ---------------------------------------------------------- hashe i entropia (jedno czytanie pliku)

    public static (string Sha256, string Sha1, string Md5, double Entropy) Hashes(string path, CancellationToken ct)
    {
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

    // ---------------------------------------------------------- podpis cyfrowy (Authenticode + katalogi Windows)

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_CATALOG_INFO
    {
        public uint cbStruct;
        public uint dwCatalogVersion;
        public IntPtr pcwszCatalogFilePath;
        public IntPtr pcwszMemberTag;
        public IntPtr pcwszMemberFilePath;
        public IntPtr hMemberFile;
        public IntPtr pbCalculatedFileHash;
        public uint cbCalculatedFileHash;
        public IntPtr pcCatalogContext;
        public IntPtr hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pUnion;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CATALOG_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string wszCatalogFile;
    }

    static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [DllImport("wintrust.dll")]
    static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll")]
    static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, bool fCounterSigner, uint idxCounterSigner);

    [DllImport("wintrust.dll")]
    static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string? pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, IntPtr hFile, ref uint pcbHash, byte[]? pbHash, uint dwFlags);

    [DllImport("wintrust.dll", SetLastError = true)]
    static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr hCatAdmin, byte[] pbHash, uint cbHash, uint dwFlags, ref IntPtr phPrevCatInfo);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CryptCATCatalogInfoFromContext(IntPtr hCatInfo, ref CATALOG_INFO psCatInfo, uint dwFlags);

    [DllImport("wintrust.dll")]
    static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);

    [DllImport("wintrust.dll")]
    static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

    const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
    const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
    const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);

    public static SignatureInfo VerifySignature(string path)
    {
        int hr = VerifyEmbedded(path, out var signer, out var chain);
        if (hr == 0) return new SignatureInfo($"✓ {signer ?? "podpisany"}", signer, true, false, false, chain, 0);

        if (hr is TRUST_E_NOSIGNATURE or TRUST_E_SUBJECT_FORM_UNKNOWN or TRUST_E_PROVIDER_UNKNOWN)
        {
            int chr = VerifyCatalog(path, out var csigner, out var cchain);
            if (chr == 0) return new SignatureInfo($"✓ {csigner ?? "Windows"} (katalog)", csigner, true, true, false, cchain, 0);
            return new SignatureInfo("Niepodpisany", null, false, false, false, new List<string>(), hr);
        }

        string status = hr switch
        {
            unchecked((int)0x80096010) => "✗ Zmodyfikowany po podpisaniu",
            unchecked((int)0x800B0109) => "✗ Niezaufany wystawca",
            unchecked((int)0x800B010C) => "✗ Certyfikat odwołany",
            unchecked((int)0x800B0101) => "✗ Certyfikat wygasł",
            unchecked((int)0x800B0111) => "✗ Jawnie niezaufany",
            unchecked((int)0x80092026) => "✗ Zablokowany przez zasady",
            _ => $"✗ Błąd 0x{hr:X8}",
        };
        if (signer != null) status += $" ({signer})";
        return new SignatureInfo(status, signer, false, false, true, chain, hr);
    }

    static WINTRUST_DATA NewTrustData(uint unionChoice, IntPtr union) => new()
    {
        cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
        dwUIChoice = 2,              // WTD_UI_NONE
        fdwRevocationChecks = 0,     // WTD_REVOKE_NONE
        dwUnionChoice = unionChoice, // 1 = plik, 2 = katalog
        pUnion = union,
        dwStateAction = 1,           // WTD_STATEACTION_VERIFY
        dwProvFlags = 0x10 | 0x1000, // bez sprawdzania odwołań online, tylko lokalna pamięć
    };

    static int RunTrust(ref WINTRUST_DATA data, out string? signer, out List<string> chain)
    {
        signer = null;
        chain = new List<string>();
        var guid = WintrustActionGenericVerifyV2;
        int hr = WinVerifyTrust(new IntPtr(-1), ref guid, ref data);
        try
        {
            if (data.hWVTStateData != IntPtr.Zero)
            {
                var prov = WTHelperProvDataFromStateData(data.hWVTStateData);
                var sgnr = prov != IntPtr.Zero ? WTHelperGetProvSignerFromChain(prov, 0, false, 0) : IntPtr.Zero;
                if (sgnr != IntPtr.Zero)
                {
                    int count = Marshal.ReadInt32(sgnr, 12); // CRYPT_PROVIDER_SGNR.csCertChain
                    for (uint i = 0; i < Math.Min(count, 10); i++)
                    {
                        var pcert = WTHelperGetProvCertFromChain(sgnr, i);
                        if (pcert == IntPtr.Zero) break;
                        var ctx = Marshal.ReadIntPtr(pcert, IntPtr.Size); // CRYPT_PROVIDER_CERT.pCert
                        if (ctx == IntPtr.Zero) break;
                        using var cert = new X509Certificate2(ctx);
                        var name = cert.GetNameInfo(X509NameType.SimpleName, false);
                        if (i == 0) signer = name;
                        chain.Add(name);
                    }
                }
            }
        }
        catch { }
        finally
        {
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(new IntPtr(-1), ref guid, ref data);
        }
        return hr;
    }

    static int VerifyEmbedded(string path, out string? signer, out List<string> chain)
    {
        var pathPtr = Marshal.StringToHGlobalUni(path);
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = pathPtr };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = NewTrustData(1, filePtr);
            return RunTrust(ref data, out signer, out chain);
        }
        finally
        {
            Marshal.FreeHGlobal(filePtr);
            Marshal.FreeHGlobal(pathPtr);
        }
    }

    static int VerifyCatalog(string path, out string? signer, out List<string> chain)
    {
        signer = null;
        chain = new List<string>();
        foreach (var alg in new[] { "SHA256", null })
        {
            if (!CryptCATAdminAcquireContext2(out var hCatAdmin, IntPtr.Zero, alg, IntPtr.Zero, 0)) continue;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var hFile = fs.SafeFileHandle.DangerousGetHandle();
                uint cb = 0;
                CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, hFile, ref cb, null, 0);
                if (cb == 0 || cb > 256) continue;
                var hash = new byte[cb];
                if (!CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, hFile, ref cb, hash, 0)) continue;

                IntPtr prev = IntPtr.Zero;
                var hCatInfo = CryptCATAdminEnumCatalogFromHash(hCatAdmin, hash, cb, 0, ref prev);
                if (hCatInfo == IntPtr.Zero) continue;
                try
                {
                    var ci = new CATALOG_INFO { cbStruct = (uint)Marshal.SizeOf<CATALOG_INFO>(), wszCatalogFile = "" };
                    if (!CryptCATCatalogInfoFromContext(hCatInfo, ref ci, 0)) continue;

                    var catPath = Marshal.StringToHGlobalUni(ci.wszCatalogFile);
                    var tag = Marshal.StringToHGlobalUni(Convert.ToHexString(hash));
                    var member = Marshal.StringToHGlobalUni(path);
                    var hashHandle = GCHandle.Alloc(hash, GCHandleType.Pinned);
                    var catInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_CATALOG_INFO>());
                    try
                    {
                        var info = new WINTRUST_CATALOG_INFO
                        {
                            cbStruct = (uint)Marshal.SizeOf<WINTRUST_CATALOG_INFO>(),
                            pcwszCatalogFilePath = catPath,
                            pcwszMemberTag = tag,
                            pcwszMemberFilePath = member,
                            hMemberFile = hFile,
                            pbCalculatedFileHash = hashHandle.AddrOfPinnedObject(),
                            cbCalculatedFileHash = cb,
                            hCatAdmin = hCatAdmin,
                        };
                        Marshal.StructureToPtr(info, catInfoPtr, false);
                        var data = NewTrustData(2, catInfoPtr);
                        return RunTrust(ref data, out signer, out chain);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(catInfoPtr);
                        hashHandle.Free();
                        Marshal.FreeHGlobal(member);
                        Marshal.FreeHGlobal(tag);
                        Marshal.FreeHGlobal(catPath);
                    }
                }
                finally
                {
                    CryptCATAdminReleaseCatalogContext(hCatAdmin, hCatInfo, 0);
                }
            }
            catch
            {
                // plik zablokowany itp.
            }
            finally
            {
                CryptCATAdminReleaseContext(hCatAdmin, 0);
            }
        }
        return TRUST_E_NOSIGNATURE;
    }
}

/// <summary>
/// Jeden wątek w tle o niskim priorytecie (CPU i dysk). Liczy tylko to, o co poproszą panele,
/// a wyniki trzyma w pamięci do zamknięcia aplikacji.
/// </summary>
public sealed class AnalysisWorker
{
    public static AnalysisWorker Instance { get; } = new();

    sealed record Job(FileItem Item, bool Force, CancellationToken Token, Dispatcher Ui);

    readonly BlockingCollection<Job> _queue = new();
    readonly ConcurrentDictionary<string, AnalysisResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, DriveType> _driveTypes = new(StringComparer.OrdinalIgnoreCase);
    Thread? _thread;

    /// <summary>Zgłaszane na wątku UI po każdej aktualizacji wyniku.</summary>
    public event Action<FileItem>? Updated;

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    static extern bool SetThreadPriority(IntPtr hThread, int nPriority);

    const int THREAD_MODE_BACKGROUND_BEGIN = 0x00010000;

    static string Key(FileItem i) => $"{i.FullPath}|{i.Size}|{i.Modified.Ticks}";

    public bool TryGetCached(FileItem item, out AnalysisResult result) => _cache.TryGetValue(Key(item), out result!);

    public void Enqueue(FileItem item, bool force, CancellationToken token, Dispatcher ui)
    {
        if (item.IsDirectory || item.IsDrive) return;
        if (!force && TryGetCached(item, out var cached) && (cached.IsComplete || cached.Hash == HashState.OnDemand))
        {
            if (!ReferenceEquals(item.A, cached)) item.A = cached;
            return;
        }
        EnsureThread();
        _queue.Add(new Job(item, force, token, ui));
    }

    void EnsureThread()
    {
        if (_thread != null) return;
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Explorer3000 analiza" };
        _thread.Start();
    }

    void Loop()
    {
        try { SetThreadPriority(GetCurrentThread(), THREAD_MODE_BACKGROUND_BEGIN); } catch { }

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
            r = Analyzer.Quick(path);
            r = r with { Hash = HashState.Pending };
            Publish(job, key, r);
        }
        else if (job.Force && r.Hash == HashState.OnDemand)
        {
            r = r with { Hash = HashState.Pending };
            Publish(job, key, r);
        }

        if (r.IsComplete) return;

        if (!job.Force && !ShouldAutoAnalyze(item))
        {
            Publish(job, key, r with { Hash = HashState.OnDemand });
            return;
        }

        if (job.Token.IsCancellationRequested && !job.Force)
        {
            _cache.TryRemove(key, out _); // nic nie policzono - przy następnej prośbie zacznij od nowa
            return;
        }

        if (r.Hash != HashState.Done)
        {
            try
            {
                var (s256, s1, m5, ent) = Analyzer.Hashes(path, job.Force ? CancellationToken.None : job.Token);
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
            var sig = Analyzer.VerifySignature(path);
            r = r with { SignatureDone = true, SignatureStatus = sig.Status, SignatureAlert = sig.Alert, Signature = sig };
            Publish(job, key, r);
        }
    }

    void Publish(Job job, string key, AnalysisResult r)
    {
        _cache[key] = r;
        job.Ui.InvokeAsync(() =>
        {
            job.Item.A = r;
            Updated?.Invoke(job.Item);
        });
    }

    bool ShouldAutoAnalyze(FileItem item)
    {
        var cfg = App.Config;
        if (item.Size is long size && size > (long)cfg.AnalystMaxFileSizeMb * 1024 * 1024) return false;

        var root = Path.GetPathRoot(item.FullPath) ?? "";
        if (root.StartsWith(@"\\")) return cfg.AnalystAutoOnNetwork;
        var type = _driveTypes.GetOrAdd(root, r =>
        {
            try { return new DriveInfo(r).DriveType; }
            catch { return DriveType.Unknown; }
        });
        return type switch
        {
            DriveType.Network => cfg.AnalystAutoOnNetwork,
            DriveType.Removable or DriveType.CDRom => cfg.AnalystAutoOnRemovable,
            _ => true,
        };
    }

    /// <summary>Jednorazowe pełne liczenie poza kolejką (okna "Oblicz hash", "Podpis").</summary>
    public async Task<AnalysisResult> AnalyzeNowAsync(string path)
    {
        return await Task.Run(() =>
        {
            var r = Analyzer.Quick(path);
            try
            {
                var (s256, s1, m5, ent) = Analyzer.Hashes(path, CancellationToken.None);
                r = r with { Hash = HashState.Done, Sha256 = s256, Sha1 = s1, Md5 = m5, Entropy = ent };
            }
            catch
            {
                r = r with { Hash = HashState.Error };
            }
            if (r.Signable)
            {
                var sig = Analyzer.VerifySignature(path);
                r = r with { SignatureDone = true, SignatureStatus = sig.Status, SignatureAlert = sig.Alert, Signature = sig };
            }
            return r;
        });
    }
}
