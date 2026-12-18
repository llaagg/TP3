using System.Net;
using System.Net.Sockets;
using System.Text;
using FakeItEasy;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Service.Remote;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public class InitServiceTests
{
    [Fact]
    public async Task StartupCommandDocumentationIsAvailableThroughMetaGet()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(configuration.BootPath);

        var bootDescription = await RunCommand(init, "meta-get", "Description control boot");
        Assert.Contains("read-only at /config", bootDescription);
        Assert.Contains("optional bootstrap file path", bootDescription);
        Assert.Contains("boot", await RunCommand(init, "meta-get", "Arguments control boot"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Boot complete.", await RunCommand(init, "meta-get", "SampleOutput control boot"));

        var initDescription = await RunCommand(init, "meta-get", "Description control init");
        Assert.Contains("/config/init", initDescription);
        Assert.Contains("repeats the script", initDescription);
        Assert.Contains("(none)", await RunCommand(init, "meta-get", "Arguments control init"));
        Assert.Contains("Init complete.", await RunCommand(init, "meta-get", "SampleOutput control init"));
        Assert.False(File.Exists(configuration.BootPath));
    }

    [Fact]
    public async Task BootCreatesFilesAndMountsReadOnlyConfigAtRoot()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(configuration.BootPath);
        using var agent = new Tp3Agent(services: [init]);
        await agent.Init();
        await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunInit(TextWriter.Null));

        Assert.Contains("Boot complete.", await RunCommand(init, "boot"));
        Assert.Equal("config\n", await File.ReadAllTextAsync(configuration.BootPath));
        Assert.Equal("", await File.ReadAllTextAsync(configuration.InitPath));
        var config = agent.GetTrunk().Children!.Single(node => node.Name == "config");
        var file = (await config.Children!.Single(node => node.Name == "init").Get())!;
        try
        {
            await file.Open();
            await Assert.ThrowsAsync<NotSupportedException>(() => file.Write(0, [1]));
        }
        finally
        {
            file.Close();
        }

        await File.WriteAllTextAsync(configuration.InitPath, "# existing");
        await RunCommand(init, "boot");
        Assert.Equal("# existing", await File.ReadAllTextAsync(configuration.InitPath));
        Assert.Single(agent.GetTrunk().Children!, node => node.Name == "config");

        var otherBoot = Path.Combine(configuration.Root, "alternate boot");
        await File.WriteAllTextAsync(otherBoot, "other config\n");
        await RunCommand(init, "boot", otherBoot);
        Assert.True(File.Exists(Path.Combine(configuration.Root, "other config", "init")));
        var mounted = agent.GetTrunk().Children!.Single(node => node.Name == "config");
        Assert.NotSame(config, mounted);
    }

    [Fact]
    public async Task InitExecutesConfigScriptAndManualInitReplaysIt()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(configuration.BootPath);
        var example = new ExampleService();
        using var agent = new Tp3Agent(services: [init, example]);
        await agent.Init();
        await init.RunBoot();
        await File.WriteAllTextAsync(configuration.InitPath, "# startup\n/services/example/control/record hello world\n");
        using var output = new StringWriter();
        await init.RunInit(output);
        Assert.Equal(new[] { "hello world" }, example.Inputs);

        await File.WriteAllTextAsync(configuration.InitPath, "/services/example/control/record updated\n");
        Assert.Contains("Init complete.", await RunCommand(init, "init"));
        Assert.Equal(new[] { "hello world", "updated" }, example.Inputs);
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand(init, "init", "unexpected"));
    }

    [Fact]
    public async Task ReportsInvalidBootAndScriptErrors()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(configuration.BootPath);
        await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunBoot());
        using var agent = new Tp3Agent(services: [init]);
        await agent.Init();
        await File.WriteAllTextAsync(configuration.BootPath, "  ");
        await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunBoot());
        Assert.DoesNotContain(agent.GetTrunk().Children!, node => node.Name == "config");

        await File.WriteAllTextAsync(configuration.BootPath, "config");
        await init.RunBoot();
        await File.WriteAllTextAsync(configuration.InitPath, "/services/missing/control/run");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunInit(TextWriter.Null));
        Assert.Contains("line 1", error.Message);
        await File.WriteAllTextAsync(configuration.InitPath, "/services/init-service/control/init");
        error = await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunInit(TextWriter.Null));
        Assert.Contains("cannot invoke itself", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InitRunsRemoteAttachAndContinuesAfterReportedFailure(bool accepted)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = RespondToAttach(listener, accepted, timeout.Token);
        using var configuration = new TestConfiguration();
        var remotes = new RemotesService(A.Fake<ITP3Logger>());
        try
        {
            var example = new ExampleService();
            var init = new InitService(configuration.BootPath);
            using var agent = new Tp3Agent(services: [init, remotes, example]);
            await agent.Init();
            await init.RunBoot();
            await File.WriteAllTextAsync(configuration.InitPath,
                $"/services/remotes/control/attach tcp 127.0.0.1 {port}\n/services/example/control/record continued");
            using var output = new StringWriter();
            await init.RunInit(output);

            Assert.Contains(accepted ? "OK" : "NOK: Failed to connect: rejected", output.ToString());
            Assert.Equal(accepted ? 1 : 0, remotes.State.Children!.Count());
            Assert.Equal(new[] { "continued" }, example.Inputs);
            remotes.Dispose();
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string> RunCommand(InitService init, string name, string input = "")
    {
        var command = init.Children!.Single(node => node.Name == "control").Children!.Single(node => node.Name == name);
        var stream = (await command.Get())!;
        try
        {
            await stream.Open();
            await stream.Write(0, Encoding.UTF8.GetBytes(input));
            return Encoding.UTF8.GetString(await stream.Read(0, 4096));
        }
        finally
        {
            stream.Close();
        }
    }

    private sealed class TestConfiguration : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"tp3-config-{Guid.NewGuid():N}");
        public string BootPath => Path.Combine(Root, "boot");
        public string InitPath => Path.Combine(Root, "config", "init");
        public TestConfiguration() => Directory.CreateDirectory(Root);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static async Task RespondToAttach(TcpListener listener, bool accepted, CancellationToken cancellationToken)
    {
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        await using var stream = client.GetStream();
        var request = await TP3Serializer.ReadMessageAsync(stream, cancellationToken);
        var response = new TP3Message { Tag = request.Tag };
        if (accepted)
            response.AttachResponse = new TP3AttachResponse();
        else
            response.Error = new TP3Error { Message = "rejected" };
        await stream.WriteAsync(TP3Serializer.SerializeBytes(response), cancellationToken);
        if (accepted)
        {
            var clunk = await TP3Serializer.ReadMessageAsync(stream, cancellationToken);
            await stream.WriteAsync(TP3Serializer.SerializeBytes(new TP3Message
            {
                Tag = clunk.Tag,
                ClunkResponse = new TP3ClunkResponse()
            }), cancellationToken);
        }
    }

    private sealed class ExampleService : BaseDirectoryNode, IService
    {
        public List<string> Inputs { get; } = [];
        public ExampleService() : base("example") =>
            AddChild(new BaseDirectoryNode("control", children: [new RecordCommand(Inputs)]));
        public Task Init(IAgent me) => Task.CompletedTask;
        public Task Start() => Task.CompletedTask;
        public Task Stop() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class RecordCommand(List<string> inputs) : BaseControlCommand
    {
        public override string Name => "record";
        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            inputs.Add(await reader.ReadToEndAsync());
        }
    }
}
