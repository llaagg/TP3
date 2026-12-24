using System.Text;
using System.Text.Json;
using FakeItEasy;
using Org.BouncyCastle.Bcpg.OpenPgp;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Security;
using TP3.Service.FileSystem;
using TP3.Service.Pgp;
using TP3.Service.Incoming;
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
        await service.Init(ConfiguredAgent());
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
        await restarted.Init(ConfiguredAgent());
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
        await Task.WhenAll(Task.Run(() => first.Init(ConfiguredAgent())),
            Task.Run(() => second.Init(ConfiguredAgent())));
        Assert.Equal(await ReadState(first, "public-key"), await ReadState(second, "public-key"));
    }

    [Fact]
    public async Task ControlAndStateWorkThroughAgentFileClient()
    {
        Directory.CreateDirectory(directory);
        using var service = new PgpService(directory);
        using var agent = new Tp3Agent(services: [service], configuration: new FileSystemServiceConfiguration(directory));
        await agent.Init();
        Assert.Equal("PGP already initialized.",
            await agent.Files.ExecuteTextAsync("/services/pgp/control/init", "Alice <alice@example.test>"));
        Assert.Equal("initialized", await agent.Files.ReadAllTextAsync("/services/pgp/state/status"));
        Assert.Equal(PeerApprovalRegistry.GetFingerprint(service.PublicKey),
            await agent.Files.ReadAllTextAsync("/services/pgp/state/fingerprint"));
        Assert.Contains("BEGIN PGP PUBLIC KEY BLOCK",
            await agent.Files.ReadAllTextAsync("/services/pgp/state/public-key"));
    }

    [Fact]
    public async Task PeerConfigurationIsCreatedAndLoadedOnlyOnInitialization()
    {
        using var service = new IncomingService();
        var agent = ConfiguredAgent();
        await service.Init(agent);
        var peersDirectory = Path.Combine(directory, "incoming", "peers");
        Assert.True(Directory.Exists(peersDirectory));
        var path = Path.Combine(peersDirectory, "client01");
        var fingerprint = PeerApprovalRegistry.GetFingerprint(PgpCrypt.GenerateKeyPair("peer@example.test").publicKey);
        await File.WriteAllTextAsync(path, $"{fingerprint} ro\n");
        Assert.Null(service.PeerApprovals.Find(fingerprint));
        var templatePath = Path.Combine(directory, "incoming", "templates", "ro");
        await File.WriteAllTextAsync(templatePath, "bind / /original ro\n");
        using var restarted = new IncomingService();
        await restarted.Init(agent);
        Assert.Equal("ro", restarted.PeerApprovals.Find(fingerprint));
        Assert.Equal($"{fingerprint} ro\n", await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(templatePath, "bind / /changed ro\n");
        using var reloaded = new IncomingService();
        await reloaded.Init(agent);
        Assert.Contains(reloaded.CreateRoot("ro").Children!, node => node.Name == "changed");
        Assert.DoesNotContain(restarted.CreateRoot("ro").Children!, node => node.Name == "changed");
        await File.WriteAllTextAsync(path, $"{fingerprint} missing\n");
        using var missing = new IncomingService();
        await Assert.ThrowsAsync<FileNotFoundException>(() => missing.Init(agent));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => missing.Start()));
        await File.WriteAllTextAsync(path, $"{fingerprint} ../full\n");
        using var invalid = new IncomingService();
        await Assert.ThrowsAsync<InvalidDataException>(() => invalid.Init(agent));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => invalid.Start()));
    }

    [Fact]
    public async Task InvalidPeerConfigurationPreventsAgentStart()
    {
        Directory.CreateDirectory(Path.Combine(directory, "incoming", "peers"));
        await File.WriteAllTextAsync(Path.Combine(directory, "incoming", "peers", "client01"), "not-a-fingerprint ro");
        using var service = new IncomingService();
        using var agent = new Tp3Agent(services: [service], configuration: new FileSystemServiceConfiguration(directory));
        await agent.Init();
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.Start());
    }

    [Fact]
    public async Task IncomingValidatesSourcesAtStartAfterNamespaceBindings()
    {
        var incomingDirectory = Path.Combine(directory, "incoming");
        Directory.CreateDirectory(Path.Combine(incomingDirectory, "templates"));
        Directory.CreateDirectory(Path.Combine(incomingDirectory, "peers"));
        await File.WriteAllTextAsync(Path.Combine(incomingDirectory, "peers", "client01"), $"{new string('A', 40)} custom\n");
        await File.WriteAllTextAsync(Path.Combine(incomingDirectory, "templates", "custom"), "bind /late /export ro\n");
        using var pgp = new PgpService(directory);
        using var incoming = new IncomingService();
        using var agent = new Tp3Agent(services: [pgp, incoming], configuration: new FileSystemServiceConfiguration(directory));
        await agent.Init();

        await Assert.ThrowsAsync<InvalidDataException>(() => agent.Start());
        ((Trunk)agent.GetTrunk()).Bind("/services/pgp/state/status", "/late");
        await agent.Start();
        Assert.Contains(incoming.CreateRoot("custom").Children!, node => node.Name == "export");
    }

    [Theory]
    [InlineData("")]
    [InlineData("# comment only\n")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA ro\nBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB min\n")]
    public async Task InvalidPeerFilePreventsInitialization(string content)
    {
        var peers = Path.Combine(directory, "incoming", "peers");
        Directory.CreateDirectory(peers);
        await File.WriteAllTextAsync(Path.Combine(peers, "client01"), content);
        using var service = new IncomingService();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(ConfiguredAgent()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.Start());
    }

    [Fact]
    public async Task DuplicateFingerprintAcrossPeerFilesIsRejected()
    {
        var peers = Path.Combine(directory, "incoming", "peers");
        Directory.CreateDirectory(peers);
        await File.WriteAllTextAsync(Path.Combine(peers, "client01"), $"{new string('A', 40)} ro\n");
        await File.WriteAllTextAsync(Path.Combine(peers, "other-host"), $"{new string('a', 40)} min\n");
        using var service = new IncomingService();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(ConfiguredAgent()));
    }

    [Fact]
    public async Task PeerFilesUseNamesAsLabelsAndFingerprintForAccess()
    {
        var peers = Path.Combine(directory, "incoming", "peers");
        Directory.CreateDirectory(peers);
        var first = new string('A', 40);
        var second = new string('B', 40);
        await File.WriteAllTextAsync(Path.Combine(peers, "client01"), $"# localhost\n{first} ro\n");
        await File.WriteAllTextAsync(Path.Combine(peers, "host.example"), $"{second} min\n");
        using var service = new IncomingService();
        await service.Init(ConfiguredAgent());
        Assert.Equal("ro", service.PeerApprovals.Find(first));
        Assert.Equal("min", service.PeerApprovals.Find(second));
    }

    [Fact]
    public async Task RepeatedConcurrentRequestsDoNotOverwriteOrDuplicate()
    {
        using var service = new IncomingService();
        await service.Init(ConfiguredAgent());
        var first = new string('A', 40);
        var second = new string('B', 40);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => service.RecordRequestAsync(first)));
        var requests = Path.Combine(directory, "incoming", "requests");
        await File.WriteAllTextAsync(Path.Combine(requests, "client01"), $"{first} ro\n");
        await service.RecordRequestAsync(first);
        await service.RecordRequestAsync(second);
        Assert.Equal(new[] { "client01", "client02" },
            Directory.GetFiles(requests).Select(Path.GetFileName).OrderBy(name => name).ToArray());
        Assert.Equal($"{first} ro\n", await File.ReadAllTextAsync(Path.Combine(requests, "client01")));
        Assert.Equal($"{second} min\n", await File.ReadAllTextAsync(Path.Combine(requests, "client02")));
    }

    [Fact]
    public async Task PendingRequestLimitIsEnforced()
    {
        var config = A.Fake<IServiceConfiguration>();
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(config);
        A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("/", "/"));
        A.CallTo(() => config.ListFilesAsync("incoming", "peers")).Returns(Array.Empty<string>());
        A.CallTo(() => config.ListFilesAsync("incoming", "requests"))
            .Returns(Enumerable.Range(1, 1024).Select(i => $"client{i:D2}").ToArray());
        A.CallTo(() => config.ReadTextAsync("incoming", A<string>._)).Returns("# empty\n");
        using var service = new IncomingService();
        await service.Init(agent);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordRequestAsync(new string('A', 40)));
        Assert.Contains("limit", error.Message);
        A.CallTo(() => config.CreateTextIfAbsentAsync(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task StartupPreservesExistingIdentityWithDifferentUserId()
    {
        using var service = new PgpService(directory);
        await RunInit(service, "Alice");
        var path = Path.Combine(directory, "pgp", "identity.json");
        var saved = await File.ReadAllTextAsync(path);

        using var restarted = new PgpService(directory);
        await restarted.Init(ConfiguredAgent());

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
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(ConfiguredAgent()));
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
        await Assert.ThrowsAsync<InvalidDataException>(() => restarted.Init(ConfiguredAgent()));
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
        await Assert.ThrowsAsync<InvalidDataException>(() => restarted.Init(ConfiguredAgent()));
        Assert.Equal(invalid, await File.ReadAllTextAsync(path));
    }

    private IAgent ConfiguredAgent()
    {
        Directory.CreateDirectory(directory);
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(new FileSystemServiceConfiguration(directory));
        A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("/", "/"));
        return agent;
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
