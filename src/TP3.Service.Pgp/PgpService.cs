using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Security;

namespace TP3.Service.Pgp;

public sealed class PgpService : BaseDirectoryNode, IService, ICryptography, IIdentityHandler, IServiceConfigDefaults
{
    private const string DirectoryPath = "/config/pgp";
    private const string IdentityFile = "identity.json";
    private const string IdentityPath = "/config/pgp/identity.json";
    private readonly SemaphoreSlim gate = new(1, 1);
    private ITp3FileClient? files;
    private PgpKeyMaterial? identity;

    public PgpService() : base("pgp")
    {
        this.Meta(MetaField.Description, "Local PGP identity and detached signatures.");
        var state = new BaseDirectoryNode("state");
        state.AddChild(new StreamNode(() => identity is null ? "uninitialized" : "initialized", "status"));
        state.AddChild(new StreamNode(() => GetIdentity().PublicKey, "public-key"));
        state.AddChild(new StreamNode(() => PeerApprovalRegistry.GetFingerprint(PublicKey), "fingerprint"));
        var control = new BaseDirectoryNode("control");
        control.AddChild(new InitializeCommand(this)
            .Meta(MetaField.Description, "Initialize once. Input: PGP user ID as text. Output: initialization status."));
        this.AddMetaNodes(control);
        AddChild(state);
        AddChild(control);
    }

    internal PgpService(ITp3FileClient files) : this() => this.files = files ?? throw new ArgumentNullException(nameof(files));

    public async Task Init(IAgent me)
    {
        await this.EnsureDefaultsAsync(me);

        files = me.Files;
        
        await EnsureInitializedAsync();
    }

    public Task<bool> EnsureInitializedAsync() => Initialize($"{Environment.UserName}@{Environment.MachineName}");

    public string PublicKey => GetIdentity().PublicKey;

    public IReadOnlyDictionary<string, string> DefaultConfigFiles  {
        get
        {
            return new Dictionary<string, string>
            {
                { IdentityFile, "{}" }
            };
        }
    }

    public async Task<PeerAcceptResult> AcceptAsync(Stream stream, IPeerApprovalRegistry peerApprovals,
        CancellationToken cancellationToken = default)
    {
        if (peerApprovals is not PeerApprovalRegistry registry)
            throw new ArgumentException("Expected a PGP peer approval registry.", nameof(peerApprovals));
        var result = await PeerHandshake.AcceptAsync(stream, this, PublicKey, registry, cancellationToken)
            .ConfigureAwait(false);
        var channel = result.Session is null ? null : new SignedPeerChannel(stream, result.Session);
        return new PeerAcceptResult(result.Fingerprint, result.Template, channel);
    }
    public Task Start()
    {
        _ = PublicKey;
        return Task.CompletedTask;
    }
    public Task Stop() => Task.CompletedTask;
    public void Dispose() => gate.Dispose();

    public async Task<bool> Initialize(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await gate.WaitAsync();
        try
        {
            if (identity is not null)
                return false;
            var fileClient = files ?? throw new InvalidOperationException("PGP service is not initialized with an agent.");
            try
            {
                identity = await ReadIdentity(fileClient);
                return false;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
            }

            var generated = PgpCrypt.GenerateKeyPair(userId);
            var stored = new PgpIdentity(userId, generated.mnemonic, generated.publicKey);
            var json = JsonSerializer.Serialize(stored, PgpJsonContext.Default.PgpIdentity);
            await fileClient.WriteTextAsync(IdentityPath, json);
            identity = new PgpKeyMaterial(generated.publicKey, generated.privateKey);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<PgpKeyMaterial> ReadIdentity(ITp3FileClient fileClient)
    {
        var json = await fileClient.ReadAllTextAsync(IdentityPath);
        var stored = JsonSerializer.Deserialize(json, PgpJsonContext.Default.PgpIdentity)
            ?? throw new InvalidDataException("PGP identity is empty.");
        if (string.IsNullOrWhiteSpace(stored.UserId) && string.IsNullOrWhiteSpace(stored.Mnemonic) &&
            string.IsNullOrWhiteSpace(stored.PublicKey))
            throw new FileNotFoundException("No data in identiy file.");
        if (string.IsNullOrWhiteSpace(stored.UserId) || string.IsNullOrWhiteSpace(stored.Mnemonic) ||
            string.IsNullOrWhiteSpace(stored.PublicKey))
            throw new InvalidDataException("PGP identity is incomplete.");
        if (!PgpCrypt.IsValidMnemonic(stored.Mnemonic))
            throw new InvalidDataException("PGP identity mnemonic is invalid.");
        var recovered = PgpCrypt.RecoverKeyPair(stored.Mnemonic, stored.UserId);
        var secret = ReadSecretKey(recovered.privateKey);
        var publicKey = ReadPublicKey(stored.PublicKey);
        if (!publicKey.GetUserIds().Cast<string>().Contains(stored.UserId, StringComparer.Ordinal) ||
            !secret.PublicKey.GetFingerprint().SequenceEqual(publicKey.GetFingerprint()) ||
            secret.ExtractPrivateKey(Array.Empty<char>()) is null)
            throw new InvalidDataException("PGP identity keys do not match.");
        return new PgpKeyMaterial(stored.PublicKey, recovered.privateKey);
    }

    private PgpKeyMaterial GetIdentity() => identity ?? throw new InvalidOperationException("PGP service is not initialized.");

    public byte[] Sign(ReadOnlyMemory<byte> message)
    {
        var stored = GetIdentity();
        var secret = ReadSecretKey(stored.PrivateKey);
        var signer = new PgpSignatureGenerator(secret.PublicKey.Algorithm, HashAlgorithmTag.Sha256);
        signer.InitSign(PgpSignature.BinaryDocument, secret.ExtractPrivateKey(Array.Empty<char>()));
        var bytes = message.ToArray();
        signer.Update(bytes, 0, bytes.Length);
        using var output = new MemoryStream();
        signer.Generate().Encode(output);
        return output.ToArray();
    }

    public bool Verify(ReadOnlyMemory<byte> message, ReadOnlyMemory<byte> signature, string publicKey)
    {
        var key = ReadPublicKey(publicKey);
        using var input = new MemoryStream(signature.ToArray());
        var signatures = new PgpObjectFactory(PgpUtilities.GetDecoderStream(input)).NextPgpObject() as PgpSignatureList
            ?? throw new InvalidDataException("Expected a PGP detached signature.");
        if (signatures.Count != 1)
            throw new InvalidDataException("Expected exactly one PGP signature.");
        var verifier = signatures[0];
        if (verifier.SignatureType != PgpSignature.BinaryDocument || verifier.KeyId != key.KeyId)
            return false;
        verifier.InitVerify(key);
        var bytes = message.ToArray();
        verifier.Update(bytes, 0, bytes.Length);
        return verifier.Verify();
    }

    private static PgpSecretKey ReadSecretKey(string armored)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(armored));
        var bundle = new PgpSecretKeyRingBundle(PgpUtilities.GetDecoderStream(input));
        return bundle.GetKeyRings().Cast<PgpSecretKeyRing>().SelectMany(ring => ring.GetSecretKeys().Cast<PgpSecretKey>())
            .FirstOrDefault(key => key.IsSigningKey) ?? throw new InvalidDataException("PGP signing key not found.");
    }

    private static PgpPublicKey ReadPublicKey(string armored)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(armored));
        var bundle = new PgpPublicKeyRingBundle(PgpUtilities.GetDecoderStream(input));
        return bundle.GetKeyRings().Cast<PgpPublicKeyRing>().Select(ring => ring.GetPublicKey())
            .FirstOrDefault() ?? throw new InvalidDataException("PGP public key not found.");
    }

}

internal sealed record PgpIdentity(string UserId, string Mnemonic, string PublicKey);

internal sealed record PgpKeyMaterial(string PublicKey, string PrivateKey);

[JsonSerializable(typeof(PgpIdentity))]
internal partial class PgpJsonContext : JsonSerializerContext;
