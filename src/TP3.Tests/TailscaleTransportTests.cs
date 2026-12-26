using FakeItEasy;
using TP3.Interfaces;
using TP3.Service.FileSystem;
using TP3.Service.IPC;
using TP3.Service.Pgp;
using TP3.Service.Incoming;
using TP3.Service.TailScale;
using TP3.Protocol.Base;

namespace TP3.Tests;

public class TailscaleTransportTests
{
    [Fact]
    public async Task ServiceRequiresInitializedIncoming()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-tailscale-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var agent = A.Fake<IAgent>();
            A.CallTo(() => agent.Configuration).Returns(new FileSystemServiceConfiguration(directory));
            using var identity = new PgpService(directory);
            await identity.Init(agent);
            using var missing = new TailScaleService(A.Fake<ITP3Logger>(), identity);
            await Assert.ThrowsAsync<InvalidOperationException>(() => missing.Init(agent));
            using var incoming = new IncomingService();
            using var uninitialized = new TailScaleService(A.Fake<ITP3Logger>(), identity, incoming);
            await Assert.ThrowsAsync<InvalidOperationException>(() => uninitialized.Init(agent));
            A.CallTo(() => agent.AddTransport(A<INetworkTransport>._)).MustNotHaveHappened();
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("bind /missing /export rw")]
    [InlineData("bind /source /export invalid")]
    public async Task InvalidPeerTemplatePreventsListenerStartup(string template)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-tailscale-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(directory, "incoming", "templates"));
        Directory.CreateDirectory(Path.Combine(directory, "incoming", "peers"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "incoming", "peers", "client01"), $"{new string('A', 40)} custom\n");
            await File.WriteAllTextAsync(Path.Combine(directory, "incoming", "templates", "custom"), template);
            using var identity = new PgpService(directory);
            using var incoming = new IncomingService();
            using var tailscale = new TailScaleService(A.Fake<ITP3Logger>(), identity, incoming);
            using var agent = new TP3.Agent.Logic.Agent.Agent(services: [identity, incoming, tailscale],
                configuration: new FileSystemServiceConfiguration(directory));
            await agent.Init();
            await Assert.ThrowsAnyAsync<Exception>(() => agent.Start());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task CliRejectsInvalidHost()
    {
        Assert.NotEqual(0, await TP3.CLI.CLI.RunAsync(["read", "/file", "--host", " "]));
    }

    [Fact]
    public async Task ServiceInitPropagatesRegistrationFailure()
    {
        var agent = A.Fake<IAgent>();
        var configuration = A.Fake<IServiceConfiguration>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("/"));
        A.CallTo(() => configuration.ReadTextAsync(A<string>._, "settings.conf")).Returns("localhost=false");
        A.CallTo(() => configuration.ListFilesAsync("incoming", "peers")).Returns(Array.Empty<string>());
        var error = new InvalidOperationException("registration failed");
        A.CallTo(() => agent.AddTransport(A<INetworkTransport>._))
            .Returns(Task.FromException<ITP3Transport>(error));
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-tailscale-{Guid.NewGuid():N}");
        try
        {
            using var identity = new PgpService(directory);
            await identity.Init(agent);
            using var incoming = new IncomingService();
            await incoming.Init(agent);
            using var service = new TailScaleService(A.Fake<ITP3Logger>(), identity, incoming);
            Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => service.Init(agent)));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ServiceLoadsPortAndDisablesLocalhost()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-tailscale-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var configuration = new FileSystemServiceConfiguration(directory);
            var agent = A.Fake<IAgent>();
            A.CallTo(() => agent.Configuration).Returns(configuration);
            A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("/"));
            TailscaleTransport? registered = null;
            A.CallTo(() => agent.AddTransport(A<INetworkTransport>._))
                .Invokes((INetworkTransport transport) => registered = (TailscaleTransport)transport)
                .Returns(A.Fake<ITP3Transport>());
            using var identity = new PgpService(directory);
            await identity.Init(agent);
            using var incoming = new IncomingService();
            await incoming.Init(agent);
            using var service = new TailScaleService(A.Fake<ITP3Logger>(), identity, incoming);
            await service.Init(agent);
            Assert.NotNull(registered);
            Assert.False(registered.LocalhostEnabled);
            Assert.Equal(5000, registered.Port);
            Assert.Contains("localhost=false", await configuration.ReadTextAsync(service.Name, "settings.conf"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("localhost=true")]
    [InlineData("localhost=maybe")]
    [InlineData("localhost=true\nlocalhost=false")]
    [InlineData("# missing setting")]
    [InlineData("unknown=true")]
    [InlineData("localhost=false\nport=0")]
    [InlineData("localhost=false\nport=65536")]
    [InlineData("localhost=false\nport=abc")]
    [InlineData("localhost=false\nport=5000\nport=5001")]
    public async Task ServiceRejectsInvalidSettings(string settings)
    {
        var configuration = A.Fake<IServiceConfiguration>();
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => configuration.ReadTextAsync(A<string>._, "settings.conf")).Returns(settings);
        using var service = new TailScaleService(A.Fake<ITP3Logger>());

        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(agent));
        A.CallTo(() => agent.AddTransport(A<INetworkTransport>._)).MustNotHaveHappened();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.Start());
    }

    [Theory]
    [InlineData("port=6124", 6124)]
    [InlineData("# default", 5001)]
    public async Task IpcServiceReadsConfiguredPort(string settings, int expectedPort)
    {
        var configuration = A.Fake<IServiceConfiguration>();
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => configuration.ReadTextAsync(A<string>._, "settings.conf")).Returns(settings);
        A.CallTo(() => agent.AddTransport(A<INetworkTransport>._)).Returns(A.Fake<ITP3Transport>());
        using var service = new IpcService(A.Fake<ITP3Logger>());
        await service.Init(agent);
        Assert.Equal(expectedPort, service.Port);
    }

    [Theory]
    [InlineData("port=0")]
    [InlineData("port=65536")]
    [InlineData("port=not-a-number")]
    [InlineData("port=5001\nport=5002")]
    public async Task IpcServiceRejectsInvalidPort(string settings)
    {
        var configuration = A.Fake<IServiceConfiguration>();
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => configuration.ReadTextAsync(A<string>._, "settings.conf")).Returns(settings);
        using var service = new IpcService(A.Fake<ITP3Logger>());
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(agent));
        A.CallTo(() => agent.AddTransport(A<INetworkTransport>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task TailscaleTransportRequiresIdentityAndDisablesLocalListener()
    {
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000);
        await transport.Init(A.Fake<ITP3Transport>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.Start());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.RunLocalAsync(CancellationToken.None));
    }
}
