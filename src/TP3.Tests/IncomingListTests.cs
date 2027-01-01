using TP3.Service.FileSystem;
using TP3.Service.Incoming;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public sealed class IncomingListTests
{
    [Fact]
    public async Task RequestsAndApprovalUseListsWithoutLosingConcurrentRequests()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var configuration = new FileSystemServiceConfiguration(directory);
            using var agent = new Tp3Agent(configuration: configuration);
            using var incoming = new IncomingService();
            await incoming.Init(agent);
            using var anotherIncoming = new IncomingService();
            await anotherIncoming.Init(agent);
            var gui = new LocalConfigService(directory);
            var first = new string('A', 40);
            var second = new string('B', 40);
            var requestsPath = Path.Combine(directory, "incoming", "requests.list");
            await File.WriteAllTextAsync(requestsPath, "# pending\n");
            await Task.WhenAll(Enumerable.Range(0, 10)
                .Select(i => (i % 2 == 0 ? incoming : anotherIncoming).RecordRequestAsync(first)));
            await Task.WhenAll(gui.ApproveRequestAsync(first, "min"), incoming.RecordRequestAsync(second));
            Assert.Equal($"# pending\n{second} min\n", await File.ReadAllTextAsync(requestsPath));
            Assert.Equal($"{first} min\n", await File.ReadAllTextAsync(Path.Combine(directory, "incoming", "peers.list")));
            await incoming.RecordRequestAsync(first);
            Assert.Equal($"# pending\n{second} min\n", await File.ReadAllTextAsync(requestsPath));
            using var restarted = new IncomingService();
            await restarted.Init(agent);
            Assert.Equal("min", restarted.PeerApprovals.Find(first));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task EditingAStaleListDoesNotOverwriteNewRequests()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var agent = new Tp3Agent(configuration: new FileSystemServiceConfiguration(directory));
            using var incoming = new IncomingService();
            await incoming.Init(agent);
            var gui = new LocalConfigService(directory);
            var original = await gui.ReadFileAsync("incoming/requests.list");
            var fingerprint = new string('A', 40);
            await incoming.RecordRequestAsync(fingerprint);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                gui.ReplaceFileAsync("incoming/requests.list", original, "# comment\n"));
            Assert.Equal($"{fingerprint} min\n", await gui.ReadFileAsync("incoming/requests.list"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ListsSupportCommentsAndDoNotLoadLegacyPeers()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "incoming", "peers"));
        try
        {
            var first = new string('A', 40);
            var second = new string('B', 40);
            var legacy = new string('C', 40);
            await File.WriteAllTextAsync(Path.Combine(directory, "incoming", "peers", "client01"), $"{legacy} ro\n");
            await File.WriteAllTextAsync(Path.Combine(directory, "incoming", "peers.list"),
                $"# approved\n{first} ro # workstation\n\n# another\n{second} min\n");
            using var agent = new Tp3Agent(configuration: new FileSystemServiceConfiguration(directory));
            using var incoming = new IncomingService();
            await incoming.Init(agent);
            Assert.Equal("ro", incoming.PeerApprovals.Find(first));
            Assert.Equal("min", incoming.PeerApprovals.Find(second));
            Assert.Null(incoming.PeerApprovals.Find(legacy));
            await incoming.RecordRequestAsync(legacy);
            var gui = new LocalConfigService(directory);
            await gui.RejectRequestAsync(legacy);
            Assert.Equal("", await gui.ReadFileAsync("incoming/requests.list"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task FullRequestListRejectsNewRequestsButAcceptsDuplicates()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var agent = new Tp3Agent(configuration: new FileSystemServiceConfiguration(directory));
            using var incoming = new IncomingService();
            await incoming.Init(agent);
            var requestsPath = Path.Combine(directory, "incoming", "requests.list");
            var entries = "# pending\n" + string.Concat(Enumerable.Range(1, 1024).Select(i => $"{i:X40} min\n"));
            await File.WriteAllTextAsync(requestsPath, entries);
            await incoming.RecordRequestAsync($"{1:X40}");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => incoming.RecordRequestAsync(new string('F', 40)));
            Assert.Contains("limit", error.Message);
            Assert.Equal(entries, await File.ReadAllTextAsync(requestsPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
