using System.Text.Json.Nodes;
using FakeItEasy;
using TP3.CLI;
using TP3.Security;
using TP3.Service.Pgp;

namespace TP3.Tests;

public sealed class PeerApprovalRegistryTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"tp3-peer-tests-{Guid.NewGuid():N}");
    private static readonly Lazy<string> PublicKey = new(() => PgpCrypt.GenerateKeyPair("peer@example.test").publicKey);

    [Fact]
    public void ApprovalAndRevocationPersistAcrossInstances()
    {
        var registry = new PeerApprovalRegistry(directory);
        var request = registry.Request(PublicKey.Value);
        Assert.Equal(PeerApprovalStatus.Pending, request.Status);
        Assert.Null(request.Template);
        Assert.Equal(request, registry.Request(PublicKey.Value));

        var otherInstance = new PeerApprovalRegistry(directory);
        otherInstance.Approve(request.Fingerprint.ToLowerInvariant(), PeerTemplate.Min);
        var approved = Assert.Single(registry.List());
        Assert.Equal(PeerApprovalStatus.Approved, approved.Status);
        Assert.Equal(PeerTemplate.Min, approved.Template);
        Assert.NotNull(approved.GrantId);
        Assert.Throws<InvalidOperationException>(() => registry.Approve(request.Fingerprint, PeerTemplate.ReadOnly));

        registry.ChangeTemplate(request.Fingerprint, PeerTemplate.ReadOnly);
        var changed = Assert.Single(otherInstance.List());
        Assert.Equal(PeerTemplate.ReadOnly, changed.Template);
        Assert.NotEqual(approved.GrantId, changed.GrantId);
        otherInstance.Revoke(request.Fingerprint);
        Assert.Empty(registry.List());
        Assert.Throws<InvalidOperationException>(() => registry.Revoke(request.Fingerprint));
        registry.Request(PublicKey.Value);
        registry.Approve(request.Fingerprint, PeerTemplate.ReadOnly);
        Assert.NotEqual(changed.GrantId, Assert.Single(registry.List()).GrantId);
    }

    [Fact]
    public void RejectionAndExpiredRequestsCannotBeApproved()
    {
        var registry = new PeerApprovalRegistry(directory);
        var request = registry.Request(PublicKey.Value);
        registry.Reject(request.Fingerprint);
        Assert.Empty(registry.List());

        registry.Request(PublicKey.Value);
        var path = Path.Combine(directory, "peer-access", "peers.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json[0]!["RequestedAt"] = DateTimeOffset.UtcNow.AddDays(-2).ToString("O");
        File.WriteAllText(path, json.ToJsonString());

        Assert.Empty(registry.List());
        Assert.Throws<InvalidOperationException>(() => registry.Approve(request.Fingerprint, PeerTemplate.Min));
        Assert.Equal(PeerApprovalStatus.Pending, registry.Request(PublicKey.Value).Status);
    }

    [Fact]
    public void InvalidTemplateAndTamperedRegistryAreRejected()
    {
        var registry = new PeerApprovalRegistry(directory);
        var request = registry.Request(PublicKey.Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.Approve(request.Fingerprint, (PeerTemplate)123));
        var path = Path.Combine(directory, "peer-access", "peers.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json[0]!["Fingerprint"] = "BAD";
        File.WriteAllText(path, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => registry.List());
    }

    [Fact]
    public async Task ServerCommandsApproveAndRevokePeers()
    {
        var registry = new PeerApprovalRegistry(directory);
        var request = registry.Request(PublicKey.Value);
        var bootFile = Path.Combine(directory, "boot.tp3");
        var logger = A.Fake<ITP3Logger>();

        Assert.Equal(0, await ServerCommandLine.RunAsync(
            ["access", "approve", request.Fingerprint, "ro", "--boot-file", bootFile], logger));
        Assert.Equal(PeerTemplate.ReadOnly, Assert.Single(registry.List()).Template);
        Assert.Equal(0, await ServerCommandLine.RunAsync(
            ["access", "revoke", request.Fingerprint, "--boot-file", bootFile], logger));
        Assert.Empty(registry.List());
        Assert.Equal(1, await ServerCommandLine.RunAsync(
            ["access", "revoke", request.Fingerprint, "--boot-file", bootFile], logger));
    }

    [Fact]
    public async Task ConcurrentReadersCanUseTheRegistry()
    {
        var registry = new PeerApprovalRegistry(directory);
        registry.Request(PublicKey.Value);
        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => new PeerApprovalRegistry(directory).List())));
        Assert.All(results, peers => Assert.Single(peers));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
