using System.Net;
using System.Net.Sockets;
using FakeItEasy;
using Google.Protobuf;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Client;
using TP3.Service.TailScale;

namespace TP3.Tests;

public class TailscaleTransportTests
{
    [Fact]
    public async Task CliRejectsInvalidHost()
    {
        Assert.NotEqual(0, await TP3.CLI.CLI.RunAsync(new[] { "read", "/file", "--host", " " }));
    }

    [Theory]
    [InlineData("read", true, false)]
    [InlineData("run", true, false)]
    [InlineData("list", true, false)]
    [InlineData("read", false, false)]
    [InlineData("read", true, true)]
    [InlineData("run", true, true)]
    [InlineData("list", true, true)]
    [InlineData("shell", true, true)]
    [InlineData("read", false, true)]
    public async Task CliCommandsConnectAndExchangeMessages(string command, bool specifyHost, bool optionsFirst)
    {
        var protocol = A.Fake<ITP3Transport>();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 1234);
        await transport.Init(protocol);
        var received = new List<TP3Message.PayloadOneofCase>();
        string? commandInput = null;
        A.CallTo(() => protocol.Route(A<INetworkPipe>._, A<TP3Message>._))
            .ReturnsLazily((INetworkPipe session, TP3Message request) =>
            {
                received.Add(request.PayloadCase);
                var response = new TP3Message { Tag = request.Tag };
                switch (request.PayloadCase)
                {
                    case TP3Message.PayloadOneofCase.AttachRequest:
                        response.AttachResponse = new TP3AttachResponse();
                        break;
                    case TP3Message.PayloadOneofCase.WalkRequest:
                        response.Tag = string.IsNullOrEmpty(request.WalkRequest.NewTag) ? request.Tag : request.WalkRequest.NewTag;
                        response.WalkResponse = new TP3WalkResponse();
                        response.WalkResponse.Infos.Add(new NodeInfo { NodeType = NodeType.File });
                        break;
                    case TP3Message.PayloadOneofCase.OpenRequest:
                        response.OpenResponse = new TP3OpenResponse
                        {
                            Info = new NodeInfo { NodeType = command == "list" ? NodeType.Directory : NodeType.File },
                            Iounit = 1024
                        };
                        break;
                    case TP3Message.PayloadOneofCase.ReadRequest:
                        var data = command == "list"
                            ? new TP3StatPayload { Name = "remote-entry" }.Serialize().ToArray()
                            : "remote content"u8.ToArray();
                        response.ReadResponse = new TP3ReadResponse { Data = ByteString.CopyFrom(data) };
                        break;
                    case TP3Message.PayloadOneofCase.WriteRequest:
                        commandInput = request.WriteRequest.Data.ToStringUtf8();
                        response.WriteResponse = new TP3WriteResponse();
                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected request: {request.PayloadCase}");
                }
                return transport.Send(session, response);
            });

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var args = new List<string>();
            var options = new List<string> { specifyHost ? "--port" : "--ipc-port", ((IPEndPoint)listener.LocalEndpoint).Port.ToString(), "--wait-for-server", "3" };
            if (specifyHost)
            {
                options.AddRange(new[] { "--host", "localhost" });
            }
            if (optionsFirst) args.AddRange(options);
            args.Add(command);
            if (command is "read" or "run")
            {
                args.Add("/file");
            }
            if (!optionsFirst) args.AddRange(options);
            if (command == "run") args.AddRange(new[] { "--", "--host", "argument" });
            var cli = TP3.CLI.CLI.RunAsync(args.ToArray());
            using var server = await listener.AcceptTcpClientAsync(timeout.Token);
            var handler = transport.HandleClientAsync(server.GetStream());
            Assert.Equal(0, await cli.WaitAsync(timeout.Token));
            await handler.WaitAsync(timeout.Token);
            Assert.Contains(TP3Message.PayloadOneofCase.AttachRequest, received);
            if (command != "shell")
                Assert.Contains(TP3Message.PayloadOneofCase.ReadRequest, received);
            if (command == "run")
            {
                Assert.Contains(TP3Message.PayloadOneofCase.WriteRequest, received);
                Assert.Equal("--host argument" + Environment.NewLine, commandInput);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task DirectoryReadReturnsFinalShortChunk()
    {
        var protocol = A.Fake<ITP3Transport>();
        using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 1234);
        await transport.Init(protocol);
        var entry = new TP3StatPayload { Name = "remote-entry" };
        A.CallTo(() => protocol.Route(A<INetworkPipe>._, A<TP3Message>._))
            .ReturnsLazily((INetworkPipe session, TP3Message request) =>
                transport.Send(session, new TP3Message
                {
                    Tag = request.Tag,
                    ReadResponse = new TP3ReadResponse { Data = ByteString.CopyFrom(entry.Serialize().ToArray()) }
                }));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var client = new TP3Client(((IPEndPoint)listener.LocalEndpoint).Port, host: "localhost");
            await client.ConnectAsync();
            using var server = await listener.AcceptTcpClientAsync(timeout.Token);
            var handler = transport.HandleClientAsync(server.GetStream());
            var open = new TP3Message { Tag = "dir", OpenResponse = new TP3OpenResponse { Iounit = 1024 } };
            var entries = client.ReadDirectory(open).ToArray();
            Assert.Equal("remote-entry", Assert.Single(entries).Name);
            await client.DisconnectAsync();
            await handler.WaitAsync(timeout.Token);
        }
        finally
        {
            listener.Stop();
        }
    }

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
