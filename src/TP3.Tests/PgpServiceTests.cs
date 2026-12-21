using System.Text;
using System.Text.Json;
using FakeItEasy;
using Org.BouncyCastle.Bcpg.OpenPgp;
using TP3.Interfaces;
using TP3.Service.Pgp;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public sealed class PgpServiceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "tp3-pgp-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task InitializePersistsProtectedKeysAndSignsAfterRestart()
    {
        using var service = new PgpService(directory);
        await service.Init(A.Fake<IAgent>());
        Assert.Equal("uninitialized", await ReadState(service, "status"));
        Assert.Throws<InvalidOperationException>(() => service.Sign("test"u8.ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() => RunInit(service, " "));
        Assert.Equal("PGP initialized.", await RunInit(service, "Alice <alice@example.test>"));
        Assert.Equal("initialized", await ReadState(service, "status"));
        var publicKey = await ReadState(service, "public-key");
        var path = Path.Combine(directory, "pgp", "identity.json");
        var saved = await File.ReadAllTextAsync(path);
        using var json = JsonDocument.Parse(saved);
        var passphrase = json.RootElement.GetProperty("Passphrase").GetString()!;
        var privateKey = json.RootElement.GetProperty("PrivateKey").GetString()!;
        Assert.Equal(publicKey, json.RootElement.GetProperty("PublicKey").GetString());
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
        var ring = new PgpSecretKeyRingBundle(PgpUtilities.GetDecoderStream(input))
            .GetKeyRings().Cast<PgpSecretKeyRing>().Single();
        var secret = ring.GetSecretKey();
        Assert.ThrowsAny<Exception>(() => secret.ExtractPrivateKey("wrong".ToCharArray()));
        Assert.NotNull(secret.ExtractPrivateKey(passphrase.ToCharArray()));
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
        Assert.False(crypto.Verify("changed"u8.ToArray(), signature, publicKey));
        var otherKey = TP3.Security.PgpCrypt.GenerateKeyPair("other@example.test").publicKey;
        Assert.False(crypto.Verify("hello"u8.ToArray(), signature, otherKey));
    }

    [Fact]
    public async Task ConcurrentInitializationDoesNotReplaceIdentity()
    {
        using var first = new PgpService(directory);
        using var second = new PgpService(directory);
        var results = await Task.WhenAll(Task.Run(() => RunInit(first, "one")), Task.Run(() => RunInit(second, "two")));
        Assert.Contains("PGP initialized.", results);
        Assert.Contains("PGP already initialized.", results);
        Assert.Equal(await ReadState(first, "public-key"), await ReadState(second, "public-key"));
    }

    [Fact]
    public async Task ControlAndStateWorkThroughAgentFileClient()
    {
        using var service = new PgpService(directory);
        using var agent = new Tp3Agent(services: [service]);
        await agent.Init();
        Assert.Equal("uninitialized", await agent.Files.ReadAllTextAsync("/services/pgp/state/status"));
        Assert.Equal("PGP initialized.",
            await agent.Files.ExecuteTextAsync("/services/pgp/control/init", "Alice <alice@example.test>"));
        Assert.Equal("initialized", await agent.Files.ReadAllTextAsync("/services/pgp/state/status"));
        Assert.Contains("BEGIN PGP PUBLIC KEY BLOCK",
            await agent.Files.ReadAllTextAsync("/services/pgp/state/public-key"));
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
