using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

namespace TP3.Service.Pgp;

public enum PeerTemplate
{
    Min = 1,
    ReadOnly = 2
}

public enum PeerApprovalStatus
{
    Pending = 1,
    Approved = 2
}

public sealed record PeerApproval(
    string Fingerprint,
    string PublicKey,
    PeerApprovalStatus Status,
    PeerTemplate? Template,
    DateTimeOffset RequestedAt,
    Guid? GrantId);

public sealed class PeerApprovalRegistry
{
    private const int MaxPending = 100;
    private const int MaxPublicKeyBytes = 65536;
    private const int MaxRegistryBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(1);
    private readonly string directory;
    private readonly string path;
    private readonly string lockPath;

    public PeerApprovalRegistry(string configDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        directory = Path.Combine(Path.GetFullPath(configDirectory), "peer-access");
        path = Path.Combine(directory, "peers.json");
        lockPath = Path.Combine(directory, "peers.lock");
    }

    public IReadOnlyList<PeerApproval> List()
    {
        using var locked = Lock();
        return Read().Where(IsCurrent).ToArray();
    }

    public PeerApproval Request(string publicKey)
    {
        var fingerprint = GetFingerprint(publicKey);
        using var locked = Lock();
        var peers = Read();
        peers.RemoveAll(peer => !IsCurrent(peer));
        var existing = peers.Find(peer => peer.Fingerprint == fingerprint);
        if (existing is not null)
            return existing;
        if (peers.Count(peer => peer.Status == PeerApprovalStatus.Pending) >= MaxPending)
            throw new InvalidOperationException("The pending peer request limit has been reached.");

        var request = new PeerApproval(fingerprint, publicKey, PeerApprovalStatus.Pending, null, DateTimeOffset.UtcNow, null);
        peers.Add(request);
        Write(peers);
        return request;
    }

    public void Approve(string fingerprint, PeerTemplate template)
    {
        if (!Enum.IsDefined(template))
            throw new ArgumentOutOfRangeException(nameof(template));
        Change(fingerprint, PeerApprovalStatus.Pending, peer => peer with
        {
            Status = PeerApprovalStatus.Approved,
            Template = template,
            GrantId = Guid.NewGuid()
        });
    }

    public void ChangeTemplate(string fingerprint, PeerTemplate template)
    {
        if (!Enum.IsDefined(template))
            throw new ArgumentOutOfRangeException(nameof(template));
        Change(fingerprint, PeerApprovalStatus.Approved, peer => peer with
        {
            Template = template,
            GrantId = Guid.NewGuid()
        });
    }

    public void Reject(string fingerprint) => Change(fingerprint, PeerApprovalStatus.Pending, _ => null);

    public void Revoke(string fingerprint) => Change(fingerprint, PeerApprovalStatus.Approved, _ => null);

    private void Change(string fingerprint, PeerApprovalStatus expected, Func<PeerApproval, PeerApproval?> change)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        using var locked = Lock();
        var peers = Read();
        var index = peers.FindIndex(peer => IsCurrent(peer) &&
            peer.Fingerprint.Equals(fingerprint, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || peers[index].Status != expected)
            throw new InvalidOperationException($"No {expected.ToString().ToLowerInvariant()} peer matches that fingerprint.");
        var updated = change(peers[index]);
        if (updated is null)
            peers.RemoveAt(index);
        else
            peers[index] = updated;
        Write(peers);
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(lockPath, options);
            }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(10);
            }
        }
    }

    private List<PeerApproval> Read()
    {
        if (!File.Exists(path))
            return [];
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxRegistryBytes)
            throw new InvalidDataException("Peer approval registry is too large.");
        var peers = JsonSerializer.Deserialize(file, PeerApprovalJsonContext.Default.ListPeerApproval)
            ?? throw new InvalidDataException("Peer approval registry is empty.");
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var peer in peers)
        {
            if (peer is null || peer.Fingerprint != GetFingerprint(peer.PublicKey) ||
                !fingerprints.Add(peer.Fingerprint) ||
                (peer.Status == PeerApprovalStatus.Pending && (peer.Template is not null || peer.GrantId is not null)) ||
                (peer.Status == PeerApprovalStatus.Approved &&
                    (peer.Template is null || !Enum.IsDefined(peer.Template.Value) ||
                     peer.GrantId is null || peer.GrantId == Guid.Empty)) ||
                !Enum.IsDefined(peer.Status) || peer.RequestedAt == default)
                throw new InvalidDataException("Peer approval registry contains an invalid entry.");
        }
        return peers;
    }

    private void Write(List<PeerApproval> peers)
    {
        var temporary = Path.Combine(directory, $".peers-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(file, peers, PeerApprovalJsonContext.Default.ListPeerApproval);
                file.Flush(flushToDisk: true);
                if (file.Length > MaxRegistryBytes)
                    throw new InvalidOperationException("Peer approval registry is too large.");
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool IsCurrent(PeerApproval peer) =>
        peer.Status != PeerApprovalStatus.Pending || peer.RequestedAt + PendingLifetime > DateTimeOffset.UtcNow;

    public static string GetFingerprint(string publicKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKey);
        var bytes = Encoding.UTF8.GetBytes(publicKey);
        if (bytes.Length > MaxPublicKeyBytes)
            throw new ArgumentException("Public key is too large.", nameof(publicKey));
        using var input = new MemoryStream(bytes);
        var rings = new PgpPublicKeyRingBundle(PgpUtilities.GetDecoderStream(input))
            .GetKeyRings().Cast<PgpPublicKeyRing>().ToArray();
        if (rings.Length != 1)
            throw new ArgumentException("Expected exactly one PGP public key ring.", nameof(publicKey));
        var key = rings[0].GetPublicKey()
            ?? throw new ArgumentException("PGP public key ring has no primary key.", nameof(publicKey));
        if (key.Algorithm is not (PublicKeyAlgorithmTag.RsaGeneral or PublicKeyAlgorithmTag.RsaSign) ||
            key.BitStrength < 2048)
            throw new ArgumentException("The PGP primary key must be RSA with at least 2048 bits.", nameof(publicKey));
        return Convert.ToHexString(key.GetFingerprint());
    }
}

[JsonSerializable(typeof(List<PeerApproval>))]
internal sealed partial class PeerApprovalJsonContext : JsonSerializerContext;
