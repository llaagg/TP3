using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
using FakeItEasy;
using TP3.Agent.Logic.Agent;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Client;
using TP3.Service.Pgp;
using TP3.Service.TailScale;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public sealed class AuthenticatedTailscaleTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"tp3-auth-transport-{Guid.NewGuid():N}");

    [Fact]
    public async Task ApprovedPeerGetsReadOnlyNamespaceAndRevocationClosesConnection()
    {
        using var serverIdentity = new PgpService(Path.Combine(directory, "server"));
        using var clientIdentity = new PgpService(Path.Combine(directory, "client"));
        using var agent = new Tp3Agent(services: [serverIdentity]);
        await agent.Init();
        await clientIdentity.EnsureInitializedAsync();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: serverIdentity);
        await agent.AddTransport(transport);
        var fingerprint = PeerApprovalRegistry.GetFingerprint(serverIdentity.PublicKey);

        var pending = await Connect(transport, clientIdentity, fingerprint);
        Assert.Null(pending.result.Session);
        pending.client.Dispose();
        await pending.handler;
        var request = Assert.Single(serverIdentity.PeerApprovals.List());
        await agent.Files.ExecuteTextAsync("/services/pgp/control/peer-approve", $"{request.Fingerprint} ro");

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
        Assert.Equal("online\n", Encoding.UTF8.GetString((await channel.ReadAsync()).ReadResponse.Data.ToByteArray()));
        await channel.WriteAsync(new TP3Message { Tag = "status", WriteRequest = new TP3WriteRequest() });
        Assert.Equal("access_denied", (await channel.ReadAsync()).Error.Message);

        await agent.Files.ExecuteTextAsync("/services/pgp/control/peer-revoke", request.Fingerprint);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<IOException>(() => channel.ReadAsync(timeout.Token));
        await approved.handler.WaitAsync(timeout.Token);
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
        using var agent = new Tp3Agent(services: [serverIdentity]);
        await agent.Init();
        await clientIdentity.EnsureInitializedAsync();
        var request = serverIdentity.PeerApprovals.Request(clientIdentity.PublicKey);
        serverIdentity.PeerApprovals.Approve(request.Fingerprint, PeerTemplate.Min);
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: serverIdentity);
        await agent.AddTransport(transport);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var authenticator = new PgpClientAuthenticator(clientDirectory,
            PeerApprovalRegistry.GetFingerprint(serverIdentity.PublicKey));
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
        Assert.Equal("online\n", response!.ReadResponse.Data.ToStringUtf8());
        await client.DisconnectAsync();
        await handler.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task UnsignedClientCannotAttachOrCreateARequest()
    {
        using var identity = new PgpService(Path.Combine(directory, "server"));
        using var agent = new Tp3Agent(services: [identity]);
        await agent.Init();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 5000, identity: identity);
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
        Assert.Empty(identity.PeerApprovals.List());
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
