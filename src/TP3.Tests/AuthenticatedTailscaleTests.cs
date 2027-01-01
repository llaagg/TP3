using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
using FakeItEasy;
using TP3.Agent.Logic.Agent;
using TP3.Agent.Logic.Protocol;
using TP3.CLI;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Client;
using TP3.Service.Pgp;
using TP3.Service.FileSystem;
using TP3.Service.Incoming;
using TP3.Service.TailScale;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public sealed class AuthenticatedTailscaleTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"tp3-auth-transport-{Guid.NewGuid():N}");

    [Fact]
    public async Task UnknownClientRequestCanBeApprovedAfterRestart()
    {
        var configDirectory = Path.Combine(directory, "server");
        using var server = new PgpService(configDirectory);
        using var client = new PgpService(Path.Combine(directory, "client"));
        await client.EnsureInitializedAsync();
        using var incoming = new IncomingService();
        using var agent = new Tp3Agent(services: [server, incoming],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await agent.Init();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: server, incoming: incoming);
        await agent.AddTransport(transport);
        var serverFingerprint = PeerApprovalRegistry.GetFingerprint(server.PublicKey);
        var peerFingerprint = PeerApprovalRegistry.GetFingerprint(client.PublicKey);

        var denied = await Connect(transport, client, serverFingerprint);
        Assert.Null(denied.result.Session);
        denied.client.Dispose();
        await denied.handler.WaitAsync(TimeSpan.FromSeconds(5));
        var requestPath = Path.Combine(configDirectory, "incoming", "requests.list");
        Assert.Equal($"{peerFingerprint} min\n", await File.ReadAllTextAsync(requestPath));
        var peerPath = Path.Combine(configDirectory, "incoming", "peers.list");
        await File.WriteAllTextAsync(peerPath, await File.ReadAllTextAsync(requestPath));
        await File.WriteAllTextAsync(requestPath, "");

        denied = await Connect(transport, client, serverFingerprint);
        Assert.Null(denied.result.Session);
        denied.client.Dispose();
        await denied.handler.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("", await File.ReadAllTextAsync(requestPath));

        using var restartedIdentity = new PgpService(configDirectory);
        using var restartedIncoming = new IncomingService();
        using var restartedAgent = new Tp3Agent(services: [restartedIdentity, restartedIncoming],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await restartedAgent.Init();
        await restartedIncoming.Start();
        using var restartedTransport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000,
            identity: restartedIdentity, incoming: restartedIncoming);
        await restartedAgent.AddTransport(restartedTransport);
        var approved = await Connect(restartedTransport, client, serverFingerprint);
        Assert.Equal("min", approved.result.Template);
        Assert.NotNull(approved.result.Session);
        approved.client.Dispose();
        await approved.handler.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ConfiguredTemplateEnforcesPerBindingPermissionsOverAuthenticatedTransport()
    {
        var configDirectory = Path.Combine(directory, "server");
        var clientDirectory = Path.Combine(directory, "client");
        Directory.CreateDirectory(Path.Combine(configDirectory, "incoming", "templates"));
        Directory.CreateDirectory(Path.Combine(configDirectory, "incoming"));
        var file = Path.Combine(configDirectory, "data.txt");
        await File.WriteAllTextAsync(file, "initial");
        using var server = new PgpService(configDirectory);
        using var clientIdentity = new PgpService(clientDirectory);
        await clientIdentity.EnsureInitializedAsync();
        await File.WriteAllTextAsync(Path.Combine(configDirectory, "incoming", "peers.list"),
            $"{PeerApprovalRegistry.GetFingerprint(clientIdentity.PublicKey)} custom\n");
        var path = TP3.Protocol.Crud.TP3PathArguments.Escape(FileSystemService.ToServicePath(file));
        await File.WriteAllTextAsync(Path.Combine(configDirectory, "incoming", "templates", "custom"),
            $"bind {path} /readonly ro\nbind {path} /writable rw\n" +
            "bind /services/pgp/control/init /command ro\nbind /services/pgp/control/init /command-rw rw\n");
        using var incoming = new IncomingService();
        using var agent = new Tp3Agent(services: [server, incoming, new FileSystemService()],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await agent.Init();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: server,
            incoming: incoming);
        await agent.AddTransport(transport);
        var connection = await Connect(transport, clientIdentity, PeerApprovalRegistry.GetFingerprint(server.PublicKey));
        using var client = connection.client;
        using var channel = new SignedPeerChannel(client.GetStream(), connection.result.Session!);
        Assert.Equal("custom", connection.result.Template);
        await channel.WriteAsync(new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachResponse, (await channel.ReadAsync()).PayloadCase);

        async Task Open(string name)
        {
            var walk = new TP3WalkRequest { NewTag = name };
            walk.Path.Add(name);
            await channel.WriteAsync(new TP3Message { Tag = "root", WalkRequest = walk });
            Assert.Single((await channel.ReadAsync()).WalkResponse.Infos);
            await channel.WriteAsync(new TP3Message { Tag = name, OpenRequest = new TP3OpenRequest() });
        }

        await Open("readonly");
        Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, (await channel.ReadAsync()).PayloadCase);
        await channel.WriteAsync(new TP3Message { Tag = "readonly", WriteRequest = new TP3WriteRequest { Data = Google.Protobuf.ByteString.CopyFromUtf8("forbidden") } });
        Assert.Equal("access_denied", (await channel.ReadAsync()).Error.Message);
        await Open("command");
        Assert.Equal("access_denied", (await channel.ReadAsync()).Error.Message);
        await Open("command-rw");
        Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, (await channel.ReadAsync()).PayloadCase);
        await channel.WriteAsync(new TP3Message { Tag = "command-rw", WriteRequest = new TP3WriteRequest { Data = Google.Protobuf.ByteString.CopyFromUtf8("user") } });
        Assert.Equal(TP3Message.PayloadOneofCase.WriteResponse, (await channel.ReadAsync()).PayloadCase);
        await channel.WriteAsync(new TP3Message { Tag = "command-rw", ReadRequest = new TP3ReadRequest { MaxBytes = 100 } });
        Assert.Equal("PGP already initialized.", (await channel.ReadAsync()).ReadResponse.Data.ToStringUtf8());
        await Open("writable");
        Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, (await channel.ReadAsync()).PayloadCase);
        await channel.WriteAsync(new TP3Message { Tag = "writable", WriteRequest = new TP3WriteRequest { Data = Google.Protobuf.ByteString.CopyFromUtf8("updated") } });
        Assert.Equal(TP3Message.PayloadOneofCase.WriteResponse, (await channel.ReadAsync()).PayloadCase);
        Assert.Equal("updated", await File.ReadAllTextAsync(file));
        channel.Dispose();
        await connection.handler.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ConfiguredPeerGetsReadOnlyNamespaceAndChangesRequireRestart()
    {
        using var serverIdentity = new PgpService(Path.Combine(directory, "server"));
        using var clientIdentity = new PgpService(Path.Combine(directory, "client"));
        await clientIdentity.EnsureInitializedAsync();
        var clientFingerprint = PeerApprovalRegistry.GetFingerprint(clientIdentity.PublicKey);
        var configDirectory = Path.Combine(directory, "server");
        Directory.CreateDirectory(Path.Combine(configDirectory, "incoming"));
        var configPath = Path.Combine(configDirectory, "incoming", "peers.list");
        await File.WriteAllTextAsync(configPath, $"{clientFingerprint} ro\n");
        using var incoming = new IncomingService();
        using var agent = new Tp3Agent(services: [serverIdentity, incoming],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await agent.Init();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: serverIdentity,
            incoming: incoming);
        await agent.AddTransport(transport);
        var fingerprint = PeerApprovalRegistry.GetFingerprint(serverIdentity.PublicKey);

        var approved = await Connect(transport, clientIdentity, fingerprint);
        using var client = approved.client;
        using var channel = new SignedPeerChannel(client.GetStream(), approved.result.Session!);
        await channel.WriteAsync(new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachResponse, (await channel.ReadAsync()).PayloadCase);
        var forbidden = new TP3WalkRequest { NewTag = "admin" };
        forbidden.Path.Add(["services", "pgp", "control", "peer-approve"]);
        await channel.WriteAsync(new TP3Message { Tag = "root", WalkRequest = forbidden });
        Assert.True((await channel.ReadAsync()).WalkResponse.Infos.Count < forbidden.Path.Count);
        var walk = new TP3WalkRequest { NewTag = "status" };
        walk.Path.Add("status");
        await channel.WriteAsync(new TP3Message { Tag = "root", WalkRequest = walk });
        Assert.Single((await channel.ReadAsync()).WalkResponse.Infos);
        await channel.WriteAsync(new TP3Message { Tag = "status", OpenRequest = new TP3OpenRequest() });
        Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, (await channel.ReadAsync()).PayloadCase);
        await channel.WriteAsync(new TP3Message
        {
            Tag = "status",
            ReadRequest = new TP3ReadRequest { MaxBytes = 100 }
        });
        Assert.Equal("initialized", Encoding.UTF8.GetString((await channel.ReadAsync()).ReadResponse.Data.ToByteArray()));
        await channel.WriteAsync(new TP3Message { Tag = "status", WriteRequest = new TP3WriteRequest() });
        Assert.Equal("access_denied", (await channel.ReadAsync()).Error.Message);

        File.Delete(configPath);
        Assert.Equal("ro", incoming.PeerApprovals.Find(clientFingerprint));
        await channel.WriteAsync(new TP3Message
        {
            Tag = "status",
            ReadRequest = new TP3ReadRequest { MaxBytes = 100 }
        });
        Assert.Equal("initialized", (await channel.ReadAsync()).ReadResponse.Data.ToStringUtf8());
        using var restarted = new PgpService(configDirectory);
        using var restartedIncoming = new IncomingService();
        using var restartedAgent = new Tp3Agent(services: [restarted, restartedIncoming],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await restartedAgent.Init();
        Assert.Null(restartedIncoming.PeerApprovals.Find(clientFingerprint));
        using var restartedTransport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: restarted,
            incoming: restartedIncoming);
        await restartedAgent.AddTransport(restartedTransport);
        var denied = await Connect(restartedTransport, clientIdentity, fingerprint);
        Assert.Null(denied.result.Session);
        denied.client.Dispose();
        await denied.handler.WaitAsync(TimeSpan.FromSeconds(5));
        channel.Dispose();
        await approved.handler.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void OrdinaryAddressesAreNotTailscaleAddresses()
    {
        Assert.False(TailscaleConnection.IsTailscaleAddress(IPAddress.Loopback));
        Assert.False(TailscaleConnection.IsTailscaleAddress(IPAddress.Parse("192.168.1.2")));
        Assert.True(TailscaleConnection.IsTailscaleAddress(IPAddress.Parse("100.64.0.1")));
        Assert.True(TailscaleConnection.IsTailscaleAddress(IPAddress.Parse("fd7a:115c:a1e0::1")));
    }

    [Fact]
    public void LinuxCanBindAndInspectTheSelectedInterface()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        TailscaleConnection.BindToInterface(socket, "lo");
        Assert.Equal("lo", TailscaleConnection.GetBoundInterface(socket));
    }

    [Fact]
    public void AvailableLinuxTailscaleInterfaceCanBeBound()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(item => item.Name.Contains("tailscale", StringComparison.OrdinalIgnoreCase) &&
                item.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown &&
                item.GetIPProperties().UnicastAddresses.Any(address =>
                    TailscaleConnection.IsTailscaleAddress(address.Address)))
            .ToArray();
        if (candidates.Length != 1)
            return;
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        TailscaleConnection.Bind(socket);
        Assert.Equal(candidates[0].Name, TailscaleConnection.GetBoundInterface(socket));
    }

    [Fact]
    public async Task Tp3ClientAuthenticatesAndReadsThroughServerTransport()
    {
        var clientDirectory = Path.Combine(directory, "client");
        using var serverIdentity = new PgpService(Path.Combine(directory, "server"));
        using var clientIdentity = new PgpService(clientDirectory);
        await clientIdentity.EnsureInitializedAsync();
        var configDirectory = Path.Combine(directory, "server");
        Directory.CreateDirectory(Path.Combine(configDirectory, "incoming"));
        await File.WriteAllTextAsync(Path.Combine(configDirectory, "incoming", "peers.list"),
            $"{PeerApprovalRegistry.GetFingerprint(clientIdentity.PublicKey)} min\n");
        using var incoming = new IncomingService();
        using var agent = new Tp3Agent(services: [serverIdentity, incoming],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await agent.Init();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: serverIdentity,
            incoming: incoming);
        await agent.AddTransport(transport);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var knownHosts = new KnownHosts(clientDirectory);
        var confirmations = 0;
        var authenticator = new PgpClientAuthenticator(clientDirectory, (fingerprint, token) =>
            knownHosts.ConfirmAsync("test-host", fingerprint, _ =>
            {
                confirmations++;
                return Task.FromResult(true);
            }, token));
        var client = new TP3Client(((IPEndPoint)listener.LocalEndpoint).Port, null, 5,
            "127.0.0.1", authenticator, _ => { }, _ => { }, _ => { });
        var connect = client.ConnectAsync();
        using var socket = await listener.AcceptTcpClientAsync();
        var handler = transport.HandleClientAsync(socket.GetStream());
        await connect;
        var response = await client.SendAndWaitOne(new TP3Message
        {
            Tag = "root",
            AttachRequest = new TP3AttachRequest()
        });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachResponse, response!.PayloadCase);
        var walk = new TP3WalkRequest { NewTag = "status" };
        walk.Path.Add("status");
        response = await client.SendAndWaitOne(new TP3Message { Tag = "root", WalkRequest = walk });
        Assert.Single(response!.WalkResponse.Infos);
        response = await client.SendAndWaitOne(new TP3Message
        {
            Tag = "status",
            OpenRequest = new TP3OpenRequest()
        });
        Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, response!.PayloadCase);
        response = await client.SendAndWaitOne(new TP3Message
        {
            Tag = "status",
            ReadRequest = new TP3ReadRequest { MaxBytes = 100 }
        });
        Assert.Equal("initialized", response!.ReadResponse.Data.ToStringUtf8());
        await client.DisconnectAsync();
        await handler.WaitAsync(TimeSpan.FromSeconds(5));
        var reconnect = client.ConnectAsync();
        using var secondSocket = await listener.AcceptTcpClientAsync();
        var secondHandler = transport.HandleClientAsync(secondSocket.GetStream());
        await reconnect;
        Assert.Equal(1, confirmations);
        await client.DisconnectAsync();
        await secondHandler.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task UnsignedClientCannotAttachOrCreateARequest()
    {
        using var identity = new PgpService(Path.Combine(directory, "server"));
        var configDirectory = Path.Combine(directory, "server");
        Directory.CreateDirectory(configDirectory);
        using var incoming = new IncomingService();
        using var agent = new Tp3Agent(services: [identity, incoming],
            configuration: new FileSystemServiceConfiguration(configDirectory));
        await agent.Init();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: identity, incoming: incoming);
        await agent.AddTransport(transport);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptTcpClientAsync();
        var handler = transport.HandleClientAsync(server.GetStream());
        await client.GetStream().WriteAsync(TP3Serializer.SerializeBytes(
            new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() }));
        await Assert.ThrowsAsync<InvalidDataException>(() => handler);
        Assert.Null(incoming.PeerApprovals.Find(new string('F', 40)));
        Assert.Equal("", await File.ReadAllTextAsync(Path.Combine(configDirectory, "incoming", "requests.list")));
    }

    [Fact]
    public async Task PublicClientRejectsLoopbackBeforeSendingCredentials()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var authenticator = A.Fake<IClientAuthenticator>();
        var client = new TP3Client(((IPEndPoint)listener.LocalEndpoint).Port, host: "127.0.0.1",
            authenticator: authenticator);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ConnectAsync());
        Assert.False(listener.Pending());
        A.CallTo(() => authenticator.AuthenticateAsync(A<Stream>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    private static async Task<(TcpClient client, PeerHandshakeResult result, Task handler)> Connect(
        TailscaleTransport transport, PgpService identity, string fingerprint)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var server = await listener.AcceptTcpClientAsync();
        var handler = transport.HandleClientAsync(server.GetStream());
        var result = await PeerHandshake.ConnectAsync(client.GetStream(), identity, identity.PublicKey, fingerprint);
        return (client, result, handler);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
