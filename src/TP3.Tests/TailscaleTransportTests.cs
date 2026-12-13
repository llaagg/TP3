using System.Net;
using System.Net.Sockets;
using FakeItEasy;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Service.TailScale;

namespace TP3.Tests;

public class TailscaleTransportTests
{
    [Fact]
    public async Task ConnectionsRouteMessagesAndReceiveTheirOwnResponses()
    {
        var logger = A.Fake<ITP3Logger>();
        var protocol = A.Fake<ITP3Transport>();
        using var transport = new TailscaleTransport(logger, 1234);
        await transport.Init(protocol);
        var sessions = new List<INetworkPipe>();
        A.CallTo(() => protocol.NewUserNetworkConnection(A<INetworkPipe>._))
            .Invokes((INetworkPipe session) => sessions.Add(session));
        A.CallTo(() => protocol.Route(A<INetworkPipe>._, A<TP3Message>._))
            .ReturnsLazily((INetworkPipe session, TP3Message message) =>
                transport.Send(session, new TP3Message { Tag = message.Tag, AttachResponse = new TP3AttachResponse() }));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            using var client1 = new TcpClient();
            await client1.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            using var server1 = await listener.AcceptTcpClientAsync(timeout.Token);
            var handler1 = transport.HandleClientAsync(server1.GetStream());

            using var client2 = new TcpClient();
            await client2.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            using var server2 = await listener.AcceptTcpClientAsync(timeout.Token);
            var handler2 = transport.HandleClientAsync(server2.GetStream());

            Assert.Equal(2, sessions.Count);
            Assert.NotEqual(sessions[0].AgentID, sessions[1].AgentID);
            Assert.All(sessions, session => Assert.Same(transport, session.Transport));

            await client1.GetStream().WriteAsync(TP3Serializer.SerializeBytes(
                new TP3Message { Tag = "first", AttachRequest = new TP3AttachRequest() }), timeout.Token);
            await client2.GetStream().WriteAsync(TP3Serializer.SerializeBytes(
                new TP3Message { Tag = "second", AttachRequest = new TP3AttachRequest() }), timeout.Token);

            var response1 = await TP3Serializer.ReadMessageAsync(client1.GetStream(), timeout.Token);
            var response2 = await TP3Serializer.ReadMessageAsync(client2.GetStream(), timeout.Token);
            Assert.Equal("first", response1.Tag);
            Assert.NotNull(response1.AttachResponse);
            Assert.Equal("second", response2.Tag);
            Assert.NotNull(response2.AttachResponse);

            transport.Stop();
            await Task.WhenAll(handler1, handler2).WaitAsync(timeout.Token);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ServiceInitPropagatesRegistrationFailure()
    {
        var agent = A.Fake<IAgent>();
        var error = new InvalidOperationException("registration failed");
        A.CallTo(() => agent.AddTransport(A<INetworkTransport>._))
            .Returns(Task.FromException<ITP3Transport>(error));
        using var service = new TailScaleService(A.Fake<ITP3Logger>(), 1234);

        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => service.Init(agent)));
    }
}
