using System.Text;
using System.Text.Json;
using FakeItEasy;
using Org.BouncyCastle.Bcpg.OpenPgp;
using TP3.Interfaces;
using TP3.Security;
using TP3.Service.Pgp;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public sealed class PgpServiceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "tp3-pgp-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task InitializePersistsMnemonicAndSignsAfterRestart()
    {
        using var service = new PgpService(directory);
        Assert.Equal("uninitialized", await ReadState(service, "status"));
        Assert.Throws<InvalidOperationException>(() => service.Sign("test"u8.ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() => RunInit(service, " "));
        await service.Init(A.Fake<IAgent>());
        Assert.Equal("initialized", await ReadState(service, "status"));
        var publicKey = await ReadState(service, "public-key");
        var path = Path.Combine(directory, "pgp", "identity.json");
        var saved = await File.ReadAllTextAsync(path);
        using var json = JsonDocument.Parse(saved);
        var mnemonic = json.RootElement.GetProperty("Mnemonic").GetString()!;
        var userId = $"{Environment.UserName}@{Environment.MachineName}";
        Assert.Equal(userId, json.RootElement.GetProperty("UserId").GetString());
        Assert.True(PgpCrypt.IsValidMnemonic(mnemonic));
        Assert.False(json.RootElement.TryGetProperty("Passphrase", out _));
        Assert.False(json.RootElement.TryGetProperty("PrivateKey", out _));
        Assert.Equal(publicKey, json.RootElement.GetProperty("PublicKey").GetString());
        var recovered = PgpCrypt.RecoverKeyPair(mnemonic, userId);
        var privateKey = recovered.privateKey;
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
        var ring = new PgpSecretKeyRingBundle(PgpUtilities.GetDecoderStream(input))
            .GetKeyRings().Cast<PgpSecretKeyRing>().Single();
        var secret = ring.GetSecretKey();
        Assert.Equal(Org.BouncyCastle.Bcpg.SymmetricKeyAlgorithmTag.Null, secret.KeyEncryptionAlgorithm);
        Assert.NotNull(secret.ExtractPrivateKey(Array.Empty<char>()));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

        Assert.Equal("PGP already initialized.", await RunInit(service, "Another user"));
        Assert.Equal(saved, await File.ReadAllTextAsync(path));
        using var restarted = new PgpService(directory);
        await restarted.Init(A.Fake<IAgent>());
        Assert.Equal(publicKey, await ReadState(restarted, "public-key"));
        ICryptography crypto = restarted;
        var signature = crypto.Sign("hello"u8.ToArray());
        Assert.True(crypto.Verify("hello"u8.ToArray(), signature, publicKey));
        Assert.True(crypto.Verify("hello"u8.ToArray(), signature, recovered.publicKey));
        Assert.False(crypto.Verify("changed"u8.ToArray(), signature, publicKey));
        var otherKey = TP3.Security.PgpCrypt.GenerateKeyPair("other@example.test").publicKey;
        Assert.False(crypto.Verify("hello"u8.ToArray(), signature, otherKey));
    }

    [Fact]
    public async Task ConcurrentInitializationDoesNotReplaceIdentity()
    {
        using var first = new PgpService(directory);
        using var second = new PgpService(directory);
        await Task.WhenAll(Task.Run(() => first.Init(A.Fake<IAgent>())),
            Task.Run(() => second.Init(A.Fake<IAgent>())));
        Assert.Equal(await ReadState(first, "public-key"), await ReadState(second, "public-key"));
    }

    [Fact]
    public async Task ControlAndStateWorkThroughAgentFileClient()
    {
        using var service = new PgpService(directory);
        using var agent = new Tp3Agent(services: [service]);
        await agent.Init();
        Assert.Equal("PGP already initialized.",
            await agent.Files.ExecuteTextAsync("/services/pgp/control/init", "Alice <alice@example.test>"));
        Assert.Equal("initialized", await agent.Files.ReadAllTextAsync("/services/pgp/state/status"));
        Assert.Contains("BEGIN PGP PUBLIC KEY BLOCK",
            await agent.Files.ReadAllTextAsync("/services/pgp/state/public-key"));
    }

    [Fact]
    public async Task PeerControlCommandsManageTheSharedApprovalRegistry()
    {
        using var service = new PgpService(directory);
        using var agent = new Tp3Agent(services: [service]);
        await agent.Init();
        const string control = "/services/pgp/control/";
        var registry = new PeerApprovalRegistry(directory);
        var request = registry.Request(PgpCrypt.GenerateKeyPair("peer@example.test").publicKey);

        Assert.Equal(PeerApprovalRegistry.GetFingerprint(service.PublicKey),
            (await agent.Files.ExecuteTextAsync(control + "peer-fingerprint", "")).Trim());
        Assert.Contains($"{request.Fingerprint} pending -", await agent.Files.ExecuteTextAsync(control + "peer-list", ""));
        await Assert.ThrowsAsync<IOException>(() =>
            agent.Files.ExecuteTextAsync(control + "peer-approve", $"{request.Fingerprint} full"));
        Assert.Equal(PeerApprovalStatus.Pending, Assert.Single(registry.List()).Status);
        await Assert.ThrowsAsync<IOException>(() =>
            agent.Files.ExecuteTextAsync(control + "peer-approve", $"{request.Fingerprint} ro extra"));

        Assert.Contains("updated", await agent.Files.ExecuteTextAsync(control + "peer-approve", $"{request.Fingerprint} ro"));
        Assert.Contains($"{request.Fingerprint} approved ro", await agent.Files.ExecuteTextAsync(control + "peer-list", ""));
        var firstGrant = Assert.Single(registry.List()).GrantId;
        await agent.Files.ExecuteTextAsync(control + "peer-template", $"{request.Fingerprint} min");
        var changed = Assert.Single(registry.List());
        Assert.Equal(PeerTemplate.Min, changed.Template);
        Assert.NotEqual(firstGrant, changed.GrantId);
        await agent.Files.ExecuteTextAsync(control + "peer-revoke", request.Fingerprint);
        Assert.Empty(registry.List());
        await Assert.ThrowsAsync<IOException>(() => agent.Files.ExecuteTextAsync(control + "peer-revoke", request.Fingerprint));
        registry.Request(request.PublicKey);
        await agent.Files.ExecuteTextAsync(control + "peer-reject", request.Fingerprint);
        Assert.Empty(registry.List());
    }

    [Fact]
    public async Task StartupPreservesExistingIdentityWithDifferentUserId()
    {
        using var service = new PgpService(directory);
        await RunInit(service, "Alice");
        var path = Path.Combine(directory, "pgp", "identity.json");
        var saved = await File.ReadAllTextAsync(path);

        using var restarted = new PgpService(directory);
        await restarted.Init(A.Fake<IAgent>());

        Assert.Equal(saved, await File.ReadAllTextAsync(path));
        using var identity = JsonDocument.Parse(saved);
        Assert.Equal(identity.RootElement.GetProperty("PublicKey").GetString(), await ReadState(restarted, "public-key"));
    }

    [Fact]
    public async Task CorruptIdentityIsNotReplaced()
    {
        var pgpDirectory = Path.Combine(directory, "pgp");
        Directory.CreateDirectory(pgpDirectory);
        var path = Path.Combine(pgpDirectory, "identity.json");
        await File.WriteAllTextAsync(path, "{}");
        using var service = new PgpService(directory);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(A.Fake<IAgent>()));
        await Assert.ThrowsAsync<InvalidDataException>(() => RunInit(service, "Alice"));
        Assert.Equal("{}", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task InvalidMnemonicIsNotReplaced()
    {
        using var service = new PgpService(directory);
        await RunInit(service, "Alice");
        var path = Path.Combine(directory, "pgp", "identity.json");
        using var original = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var publicKey = original.RootElement.GetProperty("PublicKey").GetString();
        var invalid = JsonSerializer.Serialize(new { UserId = "Alice", Mnemonic = "invalid", PublicKey = publicKey });
        await File.WriteAllTextAsync(path, invalid);

        using var restarted = new PgpService(directory);
        await Assert.ThrowsAsync<InvalidDataException>(() => restarted.Init(A.Fake<IAgent>()));
        Assert.Equal(invalid, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task IdentityWithMismatchedUserIdIsRejected()
    {
        using var service = new PgpService(directory);
        await RunInit(service, "Alice");
        var path = Path.Combine(directory, "pgp", "identity.json");
        using var original = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var mnemonic = original.RootElement.GetProperty("Mnemonic").GetString();
        var publicKey = original.RootElement.GetProperty("PublicKey").GetString();
        var invalid = JsonSerializer.Serialize(new { UserId = "Bob", Mnemonic = mnemonic, PublicKey = publicKey });
        await File.WriteAllTextAsync(path, invalid);

        using var restarted = new PgpService(directory);
        await Assert.ThrowsAsync<InvalidDataException>(() => restarted.Init(A.Fake<IAgent>()));
        Assert.Equal(invalid, await File.ReadAllTextAsync(path));
    }

    private static async Task<string> RunInit(PgpService service, string userId)
    {
        var command = service.Children!.Single(node => node.Name == "control").Children!
            .Single(node => node.Name == "init");
        var stream = (await command.Get())!;
        try
        {
            await stream.Open();
            await stream.Write(0, Encoding.UTF8.GetBytes(userId));
            return Encoding.UTF8.GetString(await stream.Read(0, 0));
        }
        finally
        {
            stream.Close();
        }
    }

    private static async Task<string> ReadState(PgpService service, string name)
    {
        var node = service.Children!.Single(child => child.Name == "state").Children!
            .Single(child => child.Name == name);
        var stream = (await node.Get())!;
        try
        {
            await stream.Open();
            return Encoding.UTF8.GetString(await stream.Read(0, 16384));
        }
        finally
        {
            stream.Close();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
