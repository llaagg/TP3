using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Security;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Service.Pgp;

public sealed class PgpService : BaseDirectoryNode, IService, ICryptography
{
    private readonly string directory;
    private readonly string identityPath;
    private readonly SemaphoreSlim gate = new(1, 1);
    private PgpIdentity? identity;

    public PgpService(string configDirectory) : base("pgp")
    {
        directory = Path.Combine(Path.GetFullPath(configDirectory), "pgp");
        identityPath = Path.Combine(directory, "identity.json");
        this.Meta(MetaField.Description, "Local PGP identity and detached signatures.");
        var state = new BaseDirectoryNode("state");
        state.AddChild(new StreamNode(() => identity is null ? "uninitialized" : "initialized", "status"));
        state.AddChild(new StreamNode(() => GetIdentity().PublicKey, "public-key"));
        var control = new BaseDirectoryNode("control");
        control.AddChild(new InitializeCommand(this)
            .Meta(MetaField.Description, "Initialize once. Input: PGP user ID as text. Output: initialization status."));
        this.AddMetaNodes(control);
        AddChild(state);
        AddChild(control);
    }

    public async Task Init(IAgent me)
    {
        if (File.Exists(identityPath))
            identity = await ReadIdentity();
    }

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

            var generated = GenerateIdentity(userId);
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
                    await JsonSerializer.SerializeAsync(file, generated, PgpJsonContext.Default.PgpIdentity);
                    await file.FlushAsync();
                }
                try
                {
                    File.Move(temporary, identityPath);
                    identity = generated;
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

    private async Task<PgpIdentity> ReadIdentity()
    {
        await using var file = File.OpenRead(identityPath);
        var stored = await JsonSerializer.DeserializeAsync(file, PgpJsonContext.Default.PgpIdentity)
            ?? throw new InvalidDataException("PGP identity is empty.");
        if (string.IsNullOrWhiteSpace(stored.PublicKey) || string.IsNullOrWhiteSpace(stored.PrivateKey) ||
            string.IsNullOrWhiteSpace(stored.Passphrase))
            throw new InvalidDataException("PGP identity is incomplete.");
        var secret = ReadSecretKey(stored.PrivateKey);
        var publicKey = ReadPublicKey(stored.PublicKey);
        if (!secret.PublicKey.GetFingerprint().SequenceEqual(publicKey.GetFingerprint()) ||
            secret.ExtractPrivateKey(stored.Passphrase.ToCharArray()) is null)
            throw new InvalidDataException("PGP identity keys do not match.");
        return stored;
    }

    private PgpIdentity GetIdentity() => identity ?? throw new InvalidOperationException("PGP service is not initialized.");

    private static PgpIdentity GenerateIdentity(string userId)
    {
        var random = new SecureRandom();
        var generator = new RsaKeyPairGenerator();
        generator.Init(new KeyGenerationParameters(random, 2048));
        var pair = new PgpKeyPair(PublicKeyAlgorithmTag.RsaGeneral, generator.GenerateKeyPair(), DateTime.UtcNow);
        var passphrase = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var rings = new PgpKeyRingGenerator(PgpSignature.DefaultCertification, pair, userId,
            SymmetricKeyAlgorithmTag.Aes256, passphrase.ToCharArray(), true, null, null, random);
        using var publicStream = new MemoryStream();
        using (var armor = new ArmoredOutputStream(publicStream))
            rings.GeneratePublicKeyRing().Encode(armor);
        using var privateStream = new MemoryStream();
        using (var armor = new ArmoredOutputStream(privateStream))
            rings.GenerateSecretKeyRing().Encode(armor);
        return new PgpIdentity(Encoding.UTF8.GetString(publicStream.ToArray()),
            Encoding.UTF8.GetString(privateStream.ToArray()), passphrase);
    }

    public byte[] Sign(ReadOnlyMemory<byte> message)
    {
        var stored = GetIdentity();
        var secret = ReadSecretKey(stored.PrivateKey);
        var signer = new PgpSignatureGenerator(secret.PublicKey.Algorithm, HashAlgorithmTag.Sha256);
        signer.InitSign(PgpSignature.BinaryDocument, secret.ExtractPrivateKey(stored.Passphrase.ToCharArray()));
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

internal sealed record PgpIdentity(string PublicKey, string PrivateKey, string Passphrase);

[JsonSerializable(typeof(PgpIdentity))]
internal partial class PgpJsonContext : JsonSerializerContext;
