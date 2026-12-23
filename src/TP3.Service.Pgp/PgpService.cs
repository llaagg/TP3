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

public sealed class PgpService : BaseDirectoryNode, IService, ICryptography
{
    private readonly string directory;
    private readonly string identityPath;
    private readonly SemaphoreSlim gate = new(1, 1);
    private PgpKeyMaterial? identity;

    public PgpService(string configDirectory) : base("pgp")
    {
        PeerApprovals = new PeerApprovalRegistry(configDirectory);
        directory = Path.Combine(Path.GetFullPath(configDirectory), "pgp");
        identityPath = Path.Combine(directory, "identity.json");
        this.Meta(MetaField.Description, "Local PGP identity and detached signatures.");
        var state = new BaseDirectoryNode("state");
        state.AddChild(new StreamNode(() => identity is null ? "uninitialized" : "initialized", "status"));
        state.AddChild(new StreamNode(() => GetIdentity().PublicKey, "public-key"));
        var control = new BaseDirectoryNode("control");
        control.AddChild(new InitializeCommand(this)
            .Meta(MetaField.Description, "Initialize once. Input: PGP user ID as text. Output: initialization status."));
        foreach (var (name, description) in new (string, string)[]
        {
            ("peer-fingerprint", "Show the server fingerprint. Input: empty text."),
            ("peer-list", "List pending and approved peers. Input: empty text."),
            ("peer-approve", "Approve a pending peer. Input: fingerprint and template (min or ro)."),
            ("peer-template", "Change an approved peer's template. Input: fingerprint and template (min or ro)."),
            ("peer-reject", "Reject a pending peer. Input: fingerprint."),
            ("peer-revoke", "Revoke an approved peer. Input: fingerprint.")
        })
            control.AddChild(new PeerAccessCommand(name, this).Meta(MetaField.Description, description));
        this.AddMetaNodes(control);
        AddChild(state);
        AddChild(control);
    }

    public async Task Init(IAgent me)
    {
        await EnsureInitializedAsync();
    }

    public Task<bool> EnsureInitializedAsync() => Initialize($"{Environment.UserName}@{Environment.MachineName}");

    public string PublicKey => GetIdentity().PublicKey;
    public PeerApprovalRegistry PeerApprovals { get; }

    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() => gate.Dispose();

    private async Task<bool> Initialize(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        await gate.WaitAsync();
        try
        {
            if (identity is not null)
                return false;
            if (File.Exists(identityPath))
            {
                identity = await ReadIdentity();
                return false;
            }

            var generated = PgpCrypt.GenerateKeyPair(userId);
            var stored = new PgpIdentity(userId, generated.mnemonic, generated.publicKey);
            Directory.CreateDirectory(directory);
            var temporary = Path.Combine(directory, $".identity-{Guid.NewGuid():N}.tmp");
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous
                };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var file = new FileStream(temporary, options))
                {
                    await JsonSerializer.SerializeAsync(file, stored, PgpJsonContext.Default.PgpIdentity);
                    await file.FlushAsync();
                }
                try
                {
                    File.Move(temporary, identityPath);
                    identity = new PgpKeyMaterial(generated.publicKey, generated.privateKey);
                    return true;
                }
                catch (IOException) when (File.Exists(identityPath))
                {
                    identity = await ReadIdentity();
                    return false;
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<PgpKeyMaterial> ReadIdentity()
    {
        await using var file = File.OpenRead(identityPath);
        var stored = await JsonSerializer.DeserializeAsync(file, PgpJsonContext.Default.PgpIdentity)
            ?? throw new InvalidDataException("PGP identity is empty.");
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

    private sealed class PeerAccessCommand(string name, PgpService service) : BaseControlParamsArgsCommand
    {
        public override string Name => name;

        protected override async Task HandleParamsArgsCommand(Stream output, params string[]? args)
        {
            args ??= [];
            var expected = name switch
            {
                "peer-fingerprint" or "peer-list" => 0,
                "peer-reject" or "peer-revoke" => 1,
                "peer-approve" or "peer-template" => 2,
                _ => throw new InvalidOperationException("Unknown peer access command.")
            };
            if (args.Length != expected)
                throw new ArgumentException($"{name} requires {expected} argument(s).");

            var registry = service.PeerApprovals;
            using var writer = new StreamWriter(output, leaveOpen: true);
            switch (name)
            {
                case "peer-fingerprint":
                    await writer.WriteLineAsync(PeerApprovalRegistry.GetFingerprint(service.PublicKey));
                    break;
                case "peer-list":
                    foreach (var peer in registry.List())
                    {
                        var template = peer.Template switch
                        {
                            PeerTemplate.Min => "min",
                            PeerTemplate.ReadOnly => "ro",
                            null => "-",
                            _ => throw new InvalidDataException("Unsupported peer template.")
                        };
                        await writer.WriteLineAsync($"{peer.Fingerprint} {peer.Status.ToString().ToLowerInvariant()} {template} {peer.RequestedAt:O}");
                    }
                    break;
                case "peer-approve":
                case "peer-template":
                    var selected = args[1] switch
                    {
                        "min" => PeerTemplate.Min,
                        "ro" => PeerTemplate.ReadOnly,
                        _ => throw new ArgumentException("Template must be min or ro.")
                    };
                    if (name == "peer-approve")
                        registry.Approve(args[0], selected);
                    else
                        registry.ChangeTemplate(args[0], selected);
                    await writer.WriteLineAsync("Peer access updated.");
                    break;
                case "peer-reject":
                    registry.Reject(args[0]);
                    await writer.WriteLineAsync("Peer access updated.");
                    break;
                case "peer-revoke":
                    registry.Revoke(args[0]);
                    await writer.WriteLineAsync("Peer access updated.");
                    break;
            }
        }
    }

    private sealed class InitializeCommand(PgpService service) : BaseControlCommand
    {
        public override string Name => "init";

        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            var userId = (await reader.ReadToEndAsync()).Trim();
            var created = await service.Initialize(userId);
            using var writer = new StreamWriter(output, leaveOpen: true);
            await writer.WriteAsync(created ? "PGP initialized." : "PGP already initialized.");
        }
    }
}

internal sealed record PgpIdentity(string UserId, string Mnemonic, string PublicKey);

internal sealed record PgpKeyMaterial(string PublicKey, string PrivateKey);

[JsonSerializable(typeof(PgpIdentity))]
internal partial class PgpJsonContext : JsonSerializerContext;
