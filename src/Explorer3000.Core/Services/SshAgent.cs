using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace Explorer3000.Services;

/// <summary>Klucz trzymany przez agenta SSH: blob klucza publicznego i komentarz (zwykle ścieżka albo user@host).</summary>
public sealed record AgentIdentity(byte[] Blob, string Comment)
{
    public string KeyType => SshAgent.KeyTypeOf(Blob);
    public string Fingerprint => SshKeys.Fingerprint(Blob);
}

/// <summary>
/// Klient agenta SSH (protokół draft-miller-ssh-agent): lista kluczy i podpis. Klucz z hasłem odblokowany w agencie
/// (ssh-add, KWallet, gnome-keyring, ssh-agent.socket z systemd) podpisuje agent - program nie zna ani klucza
/// prywatnego, ani hasła do niego. Linux: gniazdo z <c>IdentityAgent</c> albo <c>SSH_AUTH_SOCK</c>; Windows: agent
/// OpenSSH (<c>\\.\pipe\openssh-ssh-agent</c>), a gdy ustawiono <c>SSH_AUTH_SOCK</c> - ta nazwa potoku.
/// SSH.NET nie ma własnego agenta: klucze trafiają do niego jako <see cref="IPrivateKeySource"/>.
/// </summary>
public sealed class SshAgent : IDisposable
{
    const byte RequestIdentities = 11, IdentitiesAnswer = 12, SignRequest = 13, SignResponse = 14, Failure = 5;

    /// <summary>Flaga podpisu RSA: rsa-sha2-512 zamiast przestarzałego ssh-rsa (SHA-1).</summary>
    const uint RsaSha2_512 = 4;

    readonly Stream _stream;
    readonly IDisposable? _owner;
    readonly object _gate = new();

    /// <summary>Skąd agent (do komunikatów): ścieżka gniazda albo nazwa potoku.</summary>
    public string Address { get; }

    SshAgent(Stream stream, IDisposable? owner, string address)
    {
        _stream = stream;
        _owner = owner;
        Address = address;
    }

    /// <summary>
    /// Adres agenta: <paramref name="identityAgent"/> z <c>ssh -G</c> („none” = bez agenta, „SSH_AUTH_SOCK” albo
    /// „$ZMIENNA” = ze zmiennej, „~/…” = ścieżka), bez niego <c>SSH_AUTH_SOCK</c>; Windows bez zmiennej = agent OpenSSH.
    /// Null = agent wyłączony albo nieustawiony.
    /// </summary>
    public static string? AddressFor(string? identityAgent, Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var v = identityAgent?.Trim();
        if (string.Equals(v, "none", StringComparison.OrdinalIgnoreCase)) return null;
        if (string.IsNullOrEmpty(v) || v == "SSH_AUTH_SOCK") v = env("SSH_AUTH_SOCK");
        else if (v.StartsWith('$')) v = env(v.TrimStart('$').Trim('{', '}'));
        else if (v.StartsWith("~/", StringComparison.Ordinal))
            v = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), v[2..]);
        if (string.IsNullOrWhiteSpace(v)) return OperatingSystem.IsWindows() ? @"\\.\pipe\openssh-ssh-agent" : null;
        return v;
    }

    /// <summary>Logowanie „Agent SSH” bez działającego agenta: co włączyć w tym systemie.</summary>
    internal static string NotRunning(bool windows) => windows
        ? L.T("Agent SSH nie działa: usługa Windows „OpenSSH Authentication Agent” jest zatrzymana albo wyłączona. Włącz ją w PowerShellu jako administrator: Set-Service ssh-agent -StartupType Automatic; Start-Service ssh-agent. Możesz też wybrać inne logowanie.")
        : L.T("Agent SSH nie działa: brak zmiennej SSH_AUTH_SOCK (albo IdentityAgent w ~/.ssh/config). Uruchom agenta (np. systemctl --user enable --now ssh-agent.socket) albo wybierz inne logowanie.");

    /// <summary>Połączenie z agentem; null, gdy go nie ma (brak zmiennej, gniazda albo agent nie odpowiada).</summary>
    public static SshAgent? TryOpen(string? identityAgent = null)
    {
        var address = AddressFor(identityAgent);
        if (address == null) return null;
        try
        {
            if (address.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) || (OperatingSystem.IsWindows() && !File.Exists(address)))
            {
                var name = address.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) ? address[9..] : address;
                var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                pipe.Connect(2000);
                return new SshAgent(pipe, null, address);
            }
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                socket.Connect(new UnixDomainSocketEndPoint(address));
            }
            catch
            {
                socket.Dispose();
                return null;
            }
            socket.ReceiveTimeout = socket.SendTimeout = 30000; // podpis może czekać na potwierdzenie (ssh-add -c, klucz FIDO)
            return new SshAgent(new NetworkStream(socket, ownsSocket: true), null, address);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Klucze w agencie (pusta lista = agent działa, ale nie ma kluczy - trzeba ssh-add).</summary>
    public List<AgentIdentity> Identities()
    {
        var reply = Call(new[] { RequestIdentities });
        if (reply.Length == 0 || reply[0] != IdentitiesAnswer) throw new IOException(L.T("Agent SSH nie podał listy kluczy."));
        int off = 1;
        int n = ReadInt(reply, ref off);
        var list = new List<AgentIdentity>();
        for (int i = 0; i < n; i++)
        {
            var blob = ReadString(reply, ref off);
            var comment = Encoding.UTF8.GetString(ReadString(reply, ref off));
            list.Add(new AgentIdentity(blob, comment));
        }
        return list;
    }

    /// <summary>Podpis danych kluczem z agenta: blob podpisu SSH (nazwa algorytmu + podpis), jak w SSH_MSG_USERAUTH_REQUEST.</summary>
    public byte[] Sign(byte[] keyBlob, byte[] data, uint flags)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(SignRequest);
        WriteString(ms, keyBlob);
        WriteString(ms, data);
        Span<byte> f = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(f, flags);
        ms.Write(f);
        var reply = Call(ms.ToArray());
        if (reply.Length == 0 || reply[0] == Failure || reply[0] != SignResponse)
            throw new IOException(L.T("Agent SSH odmówił podpisu (klucz usunięty z agenta albo odmowa potwierdzenia)."));
        int off = 1;
        return ReadString(reply, ref off);
    }

    byte[] Call(byte[] message)
    {
        lock (_gate)
        {
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(len, (uint)message.Length);
            _stream.Write(len);
            _stream.Write(message);
            _stream.Flush();
            ReadExactly(len);
            uint n = BinaryPrimitives.ReadUInt32BigEndian(len);
            if (n > 256 * 1024) throw new IOException(L.T("Agent SSH przysłał za dużą odpowiedź."));
            var reply = new byte[n];
            ReadExactly(reply);
            return reply;
        }
    }

    void ReadExactly(Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int r = _stream.Read(buffer[read..]);
            if (r <= 0) throw new IOException(L.T("Agent SSH zamknął połączenie."));
            read += r;
        }
    }

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { }
        _owner?.Dispose();
    }

    // ------------------------------------------------------------ dla SSH.NET

    /// <summary>
    /// Klucz z agenta jako źródło kluczy SSH.NET. Jeden algorytm na klucz (RSA: rsa-sha2-512): SSH.NET próbuje każdego
    /// algorytmu osobno, a każda próba liczy się do MaxAuthTries serwera (domyślnie 6).
    /// </summary>
    public IPrivateKeySource KeySource(AgentIdentity identity) => new AgentKeySource(new AgentHostAlgorithm(this, identity));

    sealed class AgentKeySource(HostAlgorithm algorithm) : IPrivateKeySource
    {
        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; } = new[] { algorithm };
    }

    sealed class AgentHostAlgorithm(SshAgent agent, AgentIdentity identity)
        : HostAlgorithm(identity.KeyType == "ssh-rsa" ? "rsa-sha2-512" : identity.KeyType)
    {
        public override byte[] Data => identity.Blob;

        public override byte[] Sign(byte[] data) =>
            agent.Sign(identity.Blob, data, identity.KeyType == "ssh-rsa" ? RsaSha2_512 : 0);

        public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException();
    }

    /// <summary>
    /// Jeden algorytm z klucza z pliku (dla RSA rsa-sha2-512), z tego samego powodu co przy agencie. SSH.NET wymienia
    /// jako pierwszy przestarzały „ssh-rsa” (SHA-1), który OpenSSH od 8.8 odrzuca - stąd wybór po nazwie.
    /// </summary>
    public static IPrivateKeySource FirstAlgorithm(IPrivateKeySource key) =>
        key.HostKeyAlgorithms.Count <= 1 ? key
            : new AgentKeySource(key.HostKeyAlgorithms.FirstOrDefault(a => a.Name == "rsa-sha2-512") ?? key.HostKeyAlgorithms.First());

    // ------------------------------------------------------------ format SSH

    /// <summary>Typ klucza z bloba (pierwszy napis: ssh-ed25519, ssh-rsa, ecdsa-sha2-nistp256…).</summary>
    public static string KeyTypeOf(byte[] blob)
    {
        try
        {
            int off = 0;
            return Encoding.ASCII.GetString(ReadString(blob, ref off));
        }
        catch
        {
            return "?";
        }
    }

    internal static int ReadInt(byte[] b, ref int off)
    {
        if (off + 4 > b.Length) throw new FormatException();
        int v = (int)BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(off));
        off += 4;
        return v;
    }

    internal static byte[] ReadString(byte[] b, ref int off)
    {
        int n = ReadInt(b, ref off);
        if (n < 0 || off + n > b.Length) throw new FormatException();
        var s = b.AsSpan(off, n).ToArray();
        off += n;
        return s;
    }

    static void WriteString(Stream s, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        s.Write(data);
    }
}

/// <summary>Stan agenta SSH jednym zdaniem (okno połączenia): czy działa i jakie klucze trzyma.</summary>
public static class SshAgentStatus
{
    public static string Describe(string? identityAgent = null)
    {
        if (SshAgent.AddressFor(identityAgent) == null)
            return L.T("Agent SSH: nie działa (brak SSH_AUTH_SOCK). Logowanie automatyczne spróbuje kluczy z ~/.ssh i hasła.");
        using var agent = SshAgent.TryOpen(identityAgent);
        if (agent == null) return L.T($"Agent SSH: brak odpowiedzi ({SshAgent.AddressFor(identityAgent)}).");
        try
        {
            var ids = agent.Identities();
            return ids.Count == 0
                ? L.T("Agent SSH: działa, ale nie ma kluczy (dodaj: ssh-add ~/.ssh/id_ed25519).")
                : L.T($"Agent SSH: {ids.Count} {L.Pl(ids.Count, "klucz", "klucze", "kluczy")} ({string.Join(", ", ids.Select(i => SshKeys.TypeOf(i.Blob) + (i.Comment.Length > 0 ? " " + i.Comment : "")))}).");
        }
        catch (Exception ex)
        {
            return L.T($"Agent SSH: błąd ({ex.Message}).");
        }
    }
}
