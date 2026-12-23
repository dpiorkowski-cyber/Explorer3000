using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Explorer3000.Models;
using Explorer3000.Services;
using SMBLibrary;
using SMBLibrary.Authentication.GSSAPI;
using SMBLibrary.Authentication.NTLM;
using SMBLibrary.Server;
using SmbAttributes = SMBLibrary.FileAttributes;

namespace Explorer3000.Core.Tests;

/// <summary>Klient SMB telefonu przeciw serwerowi SMB (biblioteka) z plikami w pamięci, na 127.0.0.1.</summary>
[Collection("AuditAndroidRemote")]
public sealed class AuditAndroidSmbTests : IDisposable
{
    readonly MemoryStore _store = new();
    readonly SMBServer _server;
    readonly RemoteConnection _connection;

    public AuditAndroidSmbTests()
    {
        var shares = new SMBShareCollection { new FileSystemShare("dane", _store) };
        var auth = new GSSProvider(new IndependentNTLMAuthenticationProvider(_ => "haslo"));
        _server = new SMBServer(shares, auth);
        int port = TestPorts.Free();
        // Publiczne Start zna tylko port 445; wersja z portem jest wewnętrzna (jak Connect w kliencie).
        typeof(SMBServer).GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance, null,
                new[] { typeof(IPAddress), typeof(SMBTransportType), typeof(int), typeof(bool), typeof(bool), typeof(bool), typeof(TimeSpan?) }, null)!
            .Invoke(_server, new object?[] { IPAddress.Loopback, SMBTransportType.DirectTCPTransport, port, false, true, true, null });
        _connection = new RemoteConnection { Protocol = RemoteProtocol.Smb, Host = "127.0.0.1", Port = port, User = "test" };
        Remote.Secrets = null;
        Remote.AskSecret = _ => new SecretAnswer("haslo", false);
    }

    public void Dispose()
    {
        SmbProvider.Instance.Disconnect(_connection);
        Remote.AskSecret = null;
        _server.Stop();
    }

    Task Upload(byte[] data, string path, bool overwrite) =>
        SmbProvider.Instance.UploadAsync(_connection, new MemoryStream(data), path, overwrite, null, CancellationToken.None);

    /// <summary>Źródło, które urywa się w połowie (karta wyjęta, plik skasowany, zerwane połączenie).</summary>
    sealed class Broken : MemoryStream
    {
        public Broken() : base(new byte[3_000_000]) { }
        public override int Read(byte[] buffer, int offset, int count) =>
            Position >= 1_000_000 ? throw new IOException("urwane") : base.Read(buffer, offset, Math.Min(count, 100_000));
    }

    [Fact]
    public async Task Interrupted_overwrite_keeps_the_old_file()
    {
        _store.Put("raport.txt", "stara wersja"u8.ToArray());
        await Assert.ThrowsAnyAsync<IOException>(() => SmbProvider.Instance.UploadAsync(_connection, new Broken(), "/dane/raport.txt",
            overwrite: true, null, CancellationToken.None));
        Assert.Equal("stara wersja"u8.ToArray(), _store.Get("raport.txt"));
        Assert.Equal(new[] { "raport.txt" }, _store.Names());
    }

    [Fact]
    public async Task Interrupted_upload_of_a_new_file_leaves_nothing_under_its_name()
    {
        await Assert.ThrowsAnyAsync<IOException>(() => SmbProvider.Instance.UploadAsync(_connection, new Broken(), "/dane/nowy.bin",
            overwrite: false, null, CancellationToken.None));
        Assert.Empty(_store.Names());
    }

    [Fact]
    public async Task Upload_replaces_only_with_consent_and_leaves_no_part_file()
    {
        await Upload("jeden"u8.ToArray(), "/dane/a.txt", overwrite: false);
        await Upload("dwa"u8.ToArray(), "/dane/a.txt", overwrite: true);
        var refused = await Assert.ThrowsAnyAsync<IOException>(() => Upload("trzy"u8.ToArray(), "/dane/a.txt", overwrite: false));
        Assert.True(Remote.IsUntouched(refused));
        Assert.Equal("dwa"u8.ToArray(), _store.Get("a.txt"));
        Assert.Equal(new[] { "a.txt" }, _store.Names());
    }

    /// <summary>Serwer znika w połowie wysyłania (wyłączone Wi-Fi).</summary>
    sealed class StopsServer(Action stop) : MemoryStream(new byte[3_000_000])
    {
        bool _stopped;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_stopped && Position >= 1_000_000)
            {
                _stopped = true;
                stop();
            }
            return base.Read(buffer, offset, Math.Min(count, 100_000));
        }
    }

    [Fact]
    public async Task Lost_connection_is_said_plainly_and_keeps_the_old_file()
    {
        _store.Put("raport.txt", "stara wersja"u8.ToArray());
        var ex = await Assert.ThrowsAnyAsync<IOException>(() => SmbProvider.Instance.UploadAsync(_connection,
            new StopsServer(_server.Stop), "/dane/raport.txt", overwrite: true, null, CancellationToken.None));
        Assert.DoesNotContain("STATUS_", ex.Message);
        Assert.Equal("stara wersja"u8.ToArray(), _store.Get("raport.txt"));
    }

    [Fact]
    public async Task Listing_skips_names_that_are_paths()
    {
        _store.Put("zwykly.txt", new byte[1]);
        _store.Put("../poza.txt", new byte[1]); // nazwa, jakiej prawdziwy serwer nie może mieć
        var list = await SmbProvider.Instance.ListAsync(_connection, "/dane", CancellationToken.None);
        Assert.Equal(new[] { "zwykly.txt" }, list.Select(e => e.Name));
    }

    /// <summary>Pliki udziału w pamięci: tyle, ile potrzebuje klient (otwieranie, zapis, lista, zmiana nazwy, usuwanie).</summary>
    sealed class MemoryStore : INTFileStore
    {
        readonly Dictionary<string, MemoryStream?> _items = new(StringComparer.OrdinalIgnoreCase); // null = folder

        sealed class Handle
        {
            public required string Path;
            public bool Delete;
        }

        public void Put(string path, byte[] data)
        {
            var s = new MemoryStream();
            s.Write(data);
            lock (_items) _items[path] = s;
        }

        public byte[]? Get(string path)
        {
            lock (_items) return _items.TryGetValue(path, out var s) ? s?.ToArray() : null;
        }

        public string[] Names()
        {
            lock (_items) return _items.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        bool IsDirectory(string path) => path.Length == 0 || _items.TryGetValue(path, out var s) && s == null;

        public NTStatus CreateFile(out object handle, out FileStatus fileStatus, string path, AccessMask desiredAccess,
            SmbAttributes fileAttributes, ShareAccess shareAccess, CreateDisposition createDisposition, CreateOptions createOptions,
            SecurityContext securityContext)
        {
            handle = null!;
            fileStatus = FileStatus.FILE_DOES_NOT_EXIST;
            path = path.Trim('\\');
            lock (_items)
            {
                bool exists = path.Length == 0 || _items.ContainsKey(path);
                if (exists && createDisposition == CreateDisposition.FILE_CREATE) return NTStatus.STATUS_OBJECT_NAME_COLLISION;
                if (!exists && createDisposition is CreateDisposition.FILE_OPEN or CreateDisposition.FILE_OVERWRITE)
                    return NTStatus.STATUS_OBJECT_NAME_NOT_FOUND;
                if (!exists)
                    _items[path] = createOptions.HasFlag(CreateOptions.FILE_DIRECTORY_FILE) ? null : new MemoryStream();
                else if (!IsDirectory(path) && createDisposition is CreateDisposition.FILE_OVERWRITE or CreateDisposition.FILE_OVERWRITE_IF
                             or CreateDisposition.FILE_SUPERSEDE)
                    _items[path] = new MemoryStream();
                fileStatus = exists ? FileStatus.FILE_OPENED : FileStatus.FILE_CREATED;
            }
            handle = new Handle { Path = path };
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus CloseFile(object handle)
        {
            var h = (Handle)handle;
            lock (_items)
                if (h.Delete) _items.Remove(h.Path);
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus ReadFile(out byte[] data, object handle, long offset, int maxCount)
        {
            lock (_items)
            {
                var all = _items[((Handle)handle).Path]!.ToArray();
                data = offset >= all.Length ? Array.Empty<byte>() : all[(int)offset..(int)Math.Min(all.Length, offset + maxCount)];
                return data.Length == 0 ? NTStatus.STATUS_END_OF_FILE : NTStatus.STATUS_SUCCESS;
            }
        }

        public NTStatus WriteFile(out int numberOfBytesWritten, object handle, long offset, byte[] data)
        {
            lock (_items)
            {
                var s = _items[((Handle)handle).Path]!;
                s.Position = offset;
                s.Write(data);
                numberOfBytesWritten = data.Length;
                return NTStatus.STATUS_SUCCESS;
            }
        }

        public NTStatus QueryDirectory(out List<QueryDirectoryFileInformation> result, object handle, string fileName,
            FileInformationClass informationClass)
        {
            var dir = ((Handle)handle).Path;
            var prefix = dir.Length == 0 ? "" : dir + "\\";
            result = new();
            lock (_items)
            {
                foreach (var (path, data) in _items)
                {
                    if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || path[prefix.Length..].Contains('\\')) continue;
                    var name = path[prefix.Length..];
                    if (fileName != "*" && !name.Equals(fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new FileDirectoryInformation
                    {
                        FileName = name,
                        FileAttributes = data == null ? SmbAttributes.Directory : SmbAttributes.Normal,
                        EndOfFile = data?.Length ?? 0,
                        AllocationSize = data?.Length ?? 0,
                        CreationTime = DateTime.UtcNow,
                        LastAccessTime = DateTime.UtcNow,
                        LastWriteTime = DateTime.UtcNow,
                        ChangeTime = DateTime.UtcNow,
                    });
                }
            }
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus GetFileInformation(out FileInformation result, object handle, FileInformationClass informationClass)
        {
            var path = ((Handle)handle).Path;
            lock (_items)
            {
                bool dir = IsDirectory(path);
                long length = dir || !_items.TryGetValue(path, out var s) ? 0 : s!.Length;
                var attributes = dir ? SmbAttributes.Directory : SmbAttributes.Normal;
                result = informationClass switch
                {
                    FileInformationClass.FileNetworkOpenInformation => new FileNetworkOpenInformation
                        { EndOfFile = length, AllocationSize = length, FileAttributes = attributes },
                    FileInformationClass.FileStandardInformation => new FileStandardInformation
                        { EndOfFile = length, AllocationSize = length, Directory = dir },
                    _ => null!,
                };
                return result == null ? NTStatus.STATUS_NOT_SUPPORTED : NTStatus.STATUS_SUCCESS;
            }
        }

        public NTStatus SetFileInformation(object handle, FileInformation information)
        {
            var h = (Handle)handle;
            lock (_items)
            {
                if (information is FileDispositionInformation d) h.Delete = d.DeletePending;
                else if (information is FileRenameInformationType2 r)
                {
                    var to = r.FileName.Trim('\\');
                    if (!r.ReplaceIfExists && _items.ContainsKey(to) && !to.Equals(h.Path, StringComparison.OrdinalIgnoreCase))
                        return NTStatus.STATUS_OBJECT_NAME_COLLISION;
                    var item = _items[h.Path];
                    _items.Remove(h.Path);
                    _items.Remove(to);
                    _items[to] = item;
                    h.Path = to;
                }
            }
            return NTStatus.STATUS_SUCCESS;
        }

        public NTStatus FlushFileBuffers(object handle) => NTStatus.STATUS_SUCCESS;
        public NTStatus Cancel(object ioRequest) => NTStatus.STATUS_NOT_SUPPORTED;
        public NTStatus LockFile(object handle, long byteOffset, long length, bool exclusiveLock) => NTStatus.STATUS_NOT_SUPPORTED;
        public NTStatus UnlockFile(object handle, long byteOffset, long length) => NTStatus.STATUS_NOT_SUPPORTED;
        public NTStatus GetFileSystemInformation(out FileSystemInformation result, FileSystemInformationClass informationClass)
        {
            result = null!;
            return NTStatus.STATUS_NOT_SUPPORTED;
        }
        public NTStatus SetFileSystemInformation(FileSystemInformation information) => NTStatus.STATUS_NOT_SUPPORTED;
        public NTStatus GetSecurityInformation(out SecurityDescriptor result, object handle, SecurityInformation securityInformation)
        {
            result = null!;
            return NTStatus.STATUS_NOT_SUPPORTED;
        }
        public NTStatus SetSecurityInformation(object handle, SecurityInformation securityInformation, SecurityDescriptor securityDescriptor) =>
            NTStatus.STATUS_NOT_SUPPORTED;
        public NTStatus NotifyChange(out object ioRequest, object handle, NotifyChangeFilter completionFilter, bool watchTree,
            int outputBufferSize, OnNotifyChangeCompleted onNotifyChangeCompleted, object context)
        {
            ioRequest = null!;
            return NTStatus.STATUS_NOT_SUPPORTED;
        }
        public NTStatus DeviceIOControl(object handle, uint ctlCode, byte[] input, out byte[] output, int maxOutputLength)
        {
            output = null!;
            return NTStatus.STATUS_NOT_SUPPORTED;
        }
    }
}
