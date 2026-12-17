using System.Runtime.CompilerServices;
using FubarDev.FtpServer;
using FubarDev.FtpServer.BackgroundTransfer;
using FubarDev.FtpServer.Commands;
using FubarDev.FtpServer.FileSystem;
using FubarDev.FtpServer.FileSystem.DotNet;
using FubarDev.FtpServer.ServerCommands;

// Bez AUTH TLS nie wolno się zalogować, bez PROT P nie wolno przesyłać danych.
class TlsGuard : IFtpCommandMiddleware
{
    class State { public bool Auth, Prot; }
    static readonly ConditionalWeakTable<IFtpConnection, State> States = new();
    static readonly HashSet<string> Login = new(StringComparer.OrdinalIgnoreCase) { "USER", "PASS", "ACCT" };
    static readonly HashSet<string> Data = new(StringComparer.OrdinalIgnoreCase) { "LIST", "NLST", "MLSD", "RETR", "STOR", "STOU", "APPE" };

    public async Task InvokeAsync(FtpExecutionContext context, FtpCommandExecutionDelegate next)
    {
        var st = States.GetOrCreateValue(context.Connection);
        var name = context.Command.Name;
        if (Login.Contains(name) && !st.Auth) { await Reply(context, 530, "Wymagane szyfrowanie: najpierw AUTH TLS."); return; }
        if (Data.Contains(name) && !st.Prot) { await Reply(context, 521, "Wymagane szyfrowanie danych: PROT P."); return; }
        if (name.Equals("PROT", StringComparison.OrdinalIgnoreCase)) st.Prot = context.Command.Argument.Trim().Equals("P", StringComparison.OrdinalIgnoreCase);
        await next(context);
        if (name.Equals("AUTH", StringComparison.OrdinalIgnoreCase)) st.Auth = true;
    }

    static Task Reply(FtpContext c, int code, string msg) =>
        c.ServerCommandWriter.WriteAsync(new SendResponseServerCommand(new FtpResponse(code, msg)), c.Connection.CancellationToken).AsTask();
}

class JailFactory : IFileSystemClassFactory
{
    readonly DotNetFileSystemProvider _inner;
    public static bool ReadOnly;
    public JailFactory(DotNetFileSystemProvider inner) => _inner = inner;
    public async Task<IUnixFileSystem> Create(IAccountInformation a) => new JailFs((DotNetFileSystem)await _inner.Create(a), ReadOnly);
}

// Pilnuje, żeby żadna ścieżka nie wyszła poza udostępniony folder, i daje tryb tylko do odczytu.
class JailFs : IUnixFileSystem
{
    readonly DotNetFileSystem _fs; readonly bool _ro; readonly string _root;
    public JailFs(DotNetFileSystem fs, bool ro)
    {
        _fs = fs; _ro = ro;
        _root = Path.GetFullPath(((DotNetDirectoryEntry)fs.Root).DirectoryInfo.FullName).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }
    public bool SupportsAppend => _fs.SupportsAppend;
    public bool SupportsNonEmptyDirectoryDelete => false;
    public StringComparer FileSystemEntryComparer => _fs.FileSystemEntryComparer;
    public IUnixDirectoryEntry Root => _fs.Root;

    static bool BadName(string n) => n.Length == 0 || n == "." || n == ".." || n.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0;
    bool Inside(IUnixFileSystemEntry? e)
    {
        var info = e switch { DotNetDirectoryEntry d => (FileSystemInfo)d.DirectoryInfo, DotNetFileEntry f => f.FileInfo, _ => null };
        if (info == null) return false;
        if (info.LinkTarget != null) return false; // dowiązania i junction pomijamy
        var full = Path.GetFullPath(info.FullName);
        return (full + Path.DirectorySeparatorChar).StartsWith(_root, StringComparison.OrdinalIgnoreCase);
    }
    void Write() { if (_ro) throw new UnauthorizedAccessException("Tylko do odczytu."); }
    void Name(string n) { if (BadName(n)) throw new UnauthorizedAccessException("Niedozwolona nazwa."); }

    public async Task<IReadOnlyList<IUnixFileSystemEntry>> GetEntriesAsync(IUnixDirectoryEntry dir, CancellationToken ct)
    {
        if (!Inside(dir)) return Array.Empty<IUnixFileSystemEntry>();
        return (await _fs.GetEntriesAsync(dir, ct)).Where(Inside).ToList();
    }
    public async Task<IUnixFileSystemEntry?> GetEntryByNameAsync(IUnixDirectoryEntry dir, string name, CancellationToken ct)
    {
        if (BadName(name) || !Inside(dir)) return null;
        var e = await _fs.GetEntryByNameAsync(dir, name, ct);
        return Inside(e) ? e : null;
    }
    public Task<IUnixFileSystemEntry> MoveAsync(IUnixDirectoryEntry parent, IUnixFileSystemEntry source, IUnixDirectoryEntry target, string fileName, CancellationToken ct)
    { Write(); Name(fileName); if (!Inside(source) || !Inside(target)) throw new UnauthorizedAccessException(); return _fs.MoveAsync(parent, source, target, fileName, ct); }
    public Task UnlinkAsync(IUnixFileSystemEntry entry, CancellationToken ct) { Write(); if (!Inside(entry)) throw new UnauthorizedAccessException(); return _fs.UnlinkAsync(entry, ct); }
    public Task<IUnixDirectoryEntry> CreateDirectoryAsync(IUnixDirectoryEntry dir, string name, CancellationToken ct) { Write(); Name(name); if (!Inside(dir)) throw new UnauthorizedAccessException(); return _fs.CreateDirectoryAsync(dir, name, ct); }
    public Task<Stream> OpenReadAsync(IUnixFileEntry f, long start, CancellationToken ct) { if (!Inside(f)) throw new UnauthorizedAccessException(); return _fs.OpenReadAsync(f, start, ct); }
    public Task<IBackgroundTransfer?> AppendAsync(IUnixFileEntry f, long? start, Stream data, CancellationToken ct) { Write(); if (!Inside(f)) throw new UnauthorizedAccessException(); return _fs.AppendAsync(f, start, data, ct); }
    public Task<IBackgroundTransfer?> CreateAsync(IUnixDirectoryEntry dir, string name, Stream data, CancellationToken ct) { Write(); Name(name); if (!Inside(dir)) throw new UnauthorizedAccessException(); return _fs.CreateAsync(dir, name, data, ct); }
    public Task<IBackgroundTransfer?> ReplaceAsync(IUnixFileEntry f, Stream data, CancellationToken ct) { Write(); if (!Inside(f)) throw new UnauthorizedAccessException(); return _fs.ReplaceAsync(f, data, ct); }
    public Task<IUnixFileSystemEntry> SetMacTimeAsync(IUnixFileSystemEntry e, DateTimeOffset? m, DateTimeOffset? a, DateTimeOffset? c, CancellationToken ct) { Write(); return _fs.SetMacTimeAsync(e, m, a, c, ct); }
}
