using System.Text;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Service.FileSystem;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public class InProcessGuiClientTests
{
    [Fact]
    public async Task GuiClientUsesEmbeddedAgentForBrowsingWritingAndCommands()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tp3-gui-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "original");
            using var agent = new Tp3Agent(services: [new FileSystemService(), new GuiService()]);
            await agent.Init();
            var ready = new TaskCompletionSource<IAgent>(TaskCreationOptions.RunContinuationsAsynchronously);
            var client = new TP3ClientWrapper(client: new InProcessTP3Client(() => ready.Task));

            var connecting = client.Connect();
            Assert.Equal("Connecting", client.Status);
            ready.SetResult(agent);
            await connecting;
            Assert.Equal("Attached", client.Status);

            var filePath = FileSystemService.ToServicePath(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            await client.WriteFileAsync(filePath, "updated");
            Assert.Equal("updated", await File.ReadAllTextAsync(path));
            var tag = await client.NewSessionAndWalk(filePath);
            using (var reader = new StreamReader(client.GetStream(tag)))
                Assert.Equal("updated", await reader.ReadToEndAsync());
            await client.CloseSession(tag);

            var (_, output) = await client.RunCommand(["services", "gui-test", "echo"], "hello");
            Assert.Equal("echo: hello", output);

            var entries = new List<string>();
            tag = await client.NewSessionAndWalk("services", "gui-test");
            await client.ListFolder(tag, entry =>
            {
                entries.Add(entry.Name);
                return Task.CompletedTask;
            });
            await client.CloseSession(tag);
            Assert.Equal(500, entries.Count(name => name.StartsWith("item-")));

            await client.Disconnect();
            Assert.Equal("Disconnected", client.Status);
            await client.Connect();
            Assert.Equal("Attached", client.Status);
            await client.Disconnect();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task GuiClientReportsEmbeddedServerStartupFailure()
    {
        var client = new TP3ClientWrapper(client: new InProcessTP3Client(
            () => Task.FromException<IAgent>(new InvalidOperationException("startup failed"))));

        await client.Connect();

        Assert.Equal("Disconnected", client.Status);
        Assert.Contains("startup failed", client.StatusMessage);
    }

    private sealed class GuiService : BaseDirectoryNode, IService
    {
        public GuiService() : base("gui-test")
        {
            AddChild(new EchoCommand());
            for (var i = 0; i < 500; i++)
                AddChild(new BaseDirectoryNode($"item-{i:D4}"));
        }

        public Task Init(IAgent me) => Task.CompletedTask;
        public Task Start() => Task.CompletedTask;
        public Task Stop() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class EchoCommand : BaseControlCommand
    {
        public override string Name => "echo";
        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(output, Encoding.UTF8, leaveOpen: true);
            await writer.WriteAsync("echo: " + await reader.ReadToEndAsync());
        }
    }
}
