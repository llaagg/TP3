using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using FakeItEasy;
using Google.Protobuf;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Service.Pgp;

namespace TP3.Tests;

public sealed class PeerHandshakeTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"tp3-handshake-tests-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FingerprintConfirmationGatesClientProof(bool approve)
    {
        using var client = new PgpService(Path.Combine(directory, "client"));
        using var server = new PgpService(Path.Combine(directory, "server"));
        await client.EnsureInitializedAsync();
        await server.EnsureInitializedAsync();
        var registry = PeerApprovalRegistry.Parse($"{PeerApprovalRegistry.GetFingerprint(client.PublicKey)} ro");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var serverSocket = await listener.AcceptTcpClientAsync();
        var serverTask = PeerHandshake.AcceptAsync(serverSocket.GetStream(), server, server.PublicKey, registry);
        var clientTask = PeerHandshake.ConnectAsync(clientSocket.GetStream(), client, client.PublicKey, (fingerprint, _) =>
        {
            Assert.Equal(PeerApprovalRegistry.GetFingerprint(server.PublicKey), fingerprint);
            return Task.FromResult(approve);
        });
        if (approve)
        {
            Assert.NotNull((await clientTask).Session);
            Assert.NotNull((await serverTask).Session);
        }
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => clientTask);
            clientSocket.Close();
            await Assert.ThrowsAsync<EndOfStreamException>(() => serverTask);
        }
    }

    [Fact]
    public async Task UnknownPeerNeedsApprovalBeforeAuthenticatedTraffic()
    {
        using var client = new PgpService(Path.Combine(directory, "client"));
        using var server = new PgpService(Path.Combine(directory, "server"));
        await client.EnsureInitializedAsync();
        await server.EnsureInitializedAsync();
        var clientKey = await PublicKey(client);
        var serverKey = await PublicKey(server);
        var registry = PeerApprovalRegistry.Parse("");
        var fingerprint = PeerApprovalRegistry.GetFingerprint(serverKey);

        var pending = await Exchange(client, clientKey, server, serverKey, registry, fingerprint);
        Assert.Null(pending.client.Session);
        Assert.Null(pending.server.Session);
        registry = PeerApprovalRegistry.Parse($"{PeerApprovalRegistry.GetFingerprint(clientKey)} ro");
        var approved = await Exchange(client, clientKey, server, serverKey, registry, fingerprint);
        Assert.Equal(PeerTemplate.ReadOnly, approved.client.Template);
        Assert.Equal(PeerTemplate.ReadOnly, approved.server.Template);
        var payload = approved.client.Session!.Sign(new TP3Message { AttachRequest = new TP3AttachRequest() });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachRequest, approved.server.Session!.Verify(payload).PayloadCase);
    }

    [Fact]
    public async Task WrongServerPinDoesNotCreatePendingRequest()
    {
        using var client = new PgpService(Path.Combine(directory, "client"));
        using var server = new PgpService(Path.Combine(directory, "server"));
        await client.EnsureInitializedAsync();
        await server.EnsureInitializedAsync();
        var clientKey = await PublicKey(client);
        var serverKey = await PublicKey(server);
        var registry = PeerApprovalRegistry.Parse("");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var serverSocket = await listener.AcceptTcpClientAsync();
        var serverTask = PeerHandshake.AcceptAsync(serverSocket.GetStream(), server, serverKey, registry);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PeerHandshake.ConnectAsync(clientSocket.GetStream(), client, clientKey, "BAD"));
        clientSocket.Close();
        await Assert.ThrowsAsync<EndOfStreamException>(() => serverTask);
        Assert.Null(registry.Find(PeerApprovalRegistry.GetFingerprint(clientKey)));
    }

    [Fact]
    public async Task UnsignedProofDoesNotCreatePendingRequest()
    {
        using var client = new PgpService(Path.Combine(directory, "client"));
        using var server = new PgpService(Path.Combine(directory, "server"));
        await client.EnsureInitializedAsync();
        await server.EnsureInitializedAsync();
        var clientKey = await PublicKey(client);
        var serverKey = await PublicKey(server);
        var registry = PeerApprovalRegistry.Parse("");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var serverSocket = await listener.AcceptTcpClientAsync();
        var serverTask = PeerHandshake.AcceptAsync(serverSocket.GetStream(), server, serverKey, registry);
        var stream = clientSocket.GetStream();
        var hello = new TP3Message
        {
            AuthHello = new TP3AuthHello
            {
                PublicKey = clientKey,
                Nonce = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32))
            }
        };
        await stream.WriteAsync(TP3Serializer.SerializeBytes(hello));
        var header = new byte[8];
        await stream.ReadExactlyAsync(header);
        var challenge = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4))];
        await stream.ReadExactlyAsync(challenge);
        await stream.WriteAsync(TP3Serializer.SerializeBytes(new TP3Message { AuthProof = new TP3AuthProof() }));

        await Assert.ThrowsAsync<InvalidDataException>(() => serverTask);
        Assert.Null(registry.Find(PeerApprovalRegistry.GetFingerprint(clientKey)));
    }

    [Fact]
    public async Task ApprovedChannelsExchangeSignedTrafficAndCloseOnUnsignedTraffic()
    {
        using var client = new PgpService(Path.Combine(directory, "client"));
        using var server = new PgpService(Path.Combine(directory, "server"));
        await client.EnsureInitializedAsync();
        await server.EnsureInitializedAsync();
        var clientKey = await PublicKey(client);
        var serverKey = await PublicKey(server);
        var registry = PeerApprovalRegistry.Parse($"{PeerApprovalRegistry.GetFingerprint(clientKey)} min");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var serverSocket = await listener.AcceptTcpClientAsync();
        var serverTask = PeerHandshake.AcceptAsync(serverSocket.GetStream(), server, serverKey, registry);
        var clientTask = PeerHandshake.ConnectAsync(clientSocket.GetStream(), client, clientKey,
            PeerApprovalRegistry.GetFingerprint(serverKey));
        await Task.WhenAll(serverTask, clientTask);
        using var clientChannel = new SignedPeerChannel(clientSocket.GetStream(), (await clientTask).Session!);
        using var serverChannel = new SignedPeerChannel(serverSocket.GetStream(), (await serverTask).Session!);

        await clientChannel.WriteAsync(new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() });
        Assert.Equal("root", (await serverChannel.ReadAsync()).Tag);
        await serverChannel.WriteAsync(new TP3Message { Tag = "root", AttachResponse = new TP3AttachResponse() });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachResponse, (await clientChannel.ReadAsync()).PayloadCase);

        await clientSocket.GetStream().WriteAsync(TP3Serializer.SerializeBytes(
            new TP3Message { Tag = "root", ReadRequest = new TP3ReadRequest() }));
        await Assert.ThrowsAsync<InvalidDataException>(() => serverChannel.ReadAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => serverChannel.ReadAsync());
    }

    private static async Task<(PeerHandshakeResult client, PeerHandshakeResult server)> Exchange(
        PgpService client, string clientKey, PgpService server, string serverKey,
        PeerApprovalRegistry registry, string pinnedFingerprint)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var serverSocket = await listener.AcceptTcpClientAsync();
        var serverTask = PeerHandshake.AcceptAsync(serverSocket.GetStream(), server, serverKey, registry);
        var clientTask = PeerHandshake.ConnectAsync(clientSocket.GetStream(), client, clientKey, pinnedFingerprint);
        await Task.WhenAll(serverTask, clientTask);
        return (await clientTask, await serverTask);
    }

    private static async Task<string> PublicKey(PgpService service)
    {
        var node = service.Children!.Single(child => child.Name == "state").Children!
            .Single(child => child.Name == "public-key");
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
