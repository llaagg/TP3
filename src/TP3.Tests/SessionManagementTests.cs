using Castle.Core.Logging;
using FakeItEasy;
using TP3.Agent.Logic.Agent;
using TP3.Agent.Logic.Transport;
using TP3.Interfaces;
using TP3.Logic.Templates;
using TP3.Messages;
using TP3.Tests.Integration;


namespace TP3.Tests.SessionManagement;

public class SessionManagementTests
{
    [Fact]
    public async Task ConnectionBindingsAreIsolatedAndDiscardedOnDisconnect()
    {
        TP3Message? response = null;
        var state = TP3Helpers.SetupNode("state", NodeType.Directory);
        var (first, agent) = await FlowTest.InitilizeTP3([state], message =>
        {
            response = message;
            return Task.CompletedTask;
        }, [new NameSpacesService()]);
        using (agent)
        {
            var shared = (Trunk)agent.GetTrunk();
            shared.Bind("/services/service1/state", "/default");
            shared.Bind("/services/name-spaces/control/bind", "/bind-alias");
            var transport = first.TP3Transport;
            var second = A.Fake<INetworkPipe>(options => options.Implements<IInProcessPipe>());
            A.CallTo(() => second.AgentID).Returns("second");
            A.CallTo(() => second.TP3Transport).Returns(transport);
            transport.NewUserNetworkConnection(second);

            await agent.Handle(first, FlowTest.AttachMessage("root"));
            await agent.Handle(first, FlowTest.AttachMessage("another-root"));
            await agent.Handle(second, FlowTest.AttachMessage("root"));
            var firstRoot = transport.GetNode(first, "root");
            var secondRoot = transport.GetNode(second, "root");
            Assert.Same(firstRoot, transport.GetNode(first, "another-root"));
            Assert.NotSame(firstRoot, secondRoot);
            Assert.Contains(firstRoot.Children!, node => node.Name == "default");
            Assert.Contains(secondRoot.Children!, node => node.Name == "default");
            Assert.DoesNotContain(firstRoot.Children!, node => node.Name == "name-spaces");

            await agent.Handle(first, FlowTest.WalkMessage("root", "service-bind", "services", "name-spaces", "control", "bind"));
            Assert.Equal(4, response!.WalkResponse.Infos.Count);
            await agent.Handle(first, FlowTest.OpenMessage("service-bind"));
            await agent.Handle(first, FlowTest.WriteMessage("service-bind", "/default /direct-private"));
            await agent.Handle(first, FlowTest.ReadMessage("service-bind", 0, 4096));
            Assert.Equal(TP3Message.PayloadOneofCase.ReadResponse, response!.PayloadCase);
            Assert.Contains(firstRoot.Children!, node => node.Name == "direct-private");
            Assert.DoesNotContain(secondRoot.Children!, node => node.Name == "direct-private");

            await agent.Handle(first, FlowTest.WalkMessage("root", "bind", "bind-alias"));
            Assert.Equal(TP3Message.PayloadOneofCase.WalkResponse, response!.PayloadCase);
            await agent.Handle(first, FlowTest.OpenMessage("bind"));
            Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, response!.PayloadCase);
            await agent.Handle(first, FlowTest.WriteMessage("bind", "/default /private"));
            Assert.Equal(TP3Message.PayloadOneofCase.WriteResponse, response!.PayloadCase);
            await agent.Handle(first, FlowTest.ReadMessage("bind", 0, 4096));
            Assert.Equal(TP3Message.PayloadOneofCase.ReadResponse, response!.PayloadCase);

            Assert.Contains(firstRoot.Children!, node => node.Name == "private");
            Assert.DoesNotContain(secondRoot.Children!, node => node.Name == "private");
            Assert.DoesNotContain(shared.Children!, node => node.Name == "private");

            transport.CloseConnection(first);
            transport.NewUserNetworkConnection(first);
            await agent.Handle(first, FlowTest.AttachMessage("new-root"));
            var reconnected = transport.GetNode(first, "new-root");
            Assert.Contains(reconnected.Children!, node => node.Name == "default");
            Assert.DoesNotContain(reconnected.Children!, node => node.Name == "private");
            Assert.DoesNotContain(reconnected.Children!, node => node.Name == "direct-private");
            transport.CloseConnection(first);
            transport.CloseConnection(second);
        }
    }

    [Fact]
    public async Task DisconnectClosesOpenPointersAndRemovesConnection()
    {
        var sessions = new NetworkSessions();
        var manager = A.Fake<INetworkManager>();
        A.CallTo(() => manager.NetworkSessions).Returns(sessions);
        var transport = new TP3Transport(A.Fake<ITP3Logger>(), A.Fake<INetworkTransport>());
        var pipe = A.Fake<INetworkPipe>();
        A.CallTo(() => pipe.AgentID).Returns("client");
        A.CallTo(() => pipe.TP3Transport).Returns(transport);
        await transport.Init(manager, A.Fake<IRouter>());
        transport.NewUserNetworkConnection(pipe);
        sessions.AttachTagToPointer("open", TP3Helpers.SetupNode("root", NodeType.Directory), pipe);
        var stream = A.Fake<ITP3DataStream>();
        sessions.GetPointer(pipe, "open").Data = stream;

        transport.CloseConnection(pipe);

        A.CallTo(() => stream.Close()).MustHaveHappenedOnceExactly();
        Assert.Empty(sessions.Connections);
    }

    [Fact]
    public async Task AttachCannotReuseTag()
    {
        var tag = Guid.NewGuid().ToString("N").Substring(0, 8);

        var sut = new NetworkSessions();
        var fakeNetworkPipe = A.Fake<INetworkPipe>();
        A.CallTo(() => fakeNetworkPipe.AgentID).Returns("agent1_like_tcp");

        
        sut.AddSession(fakeNetworkPipe);
        sut.AttachTagToPointer(tag, TP3Helpers.SetupNode("root", NodeType.Directory), fakeNetworkPipe);
        
        // act
        Assert.Throws<InvalidOperationException>(() => sut.AttachTagToPointer(tag, TP3Helpers.SetupNode("root", NodeType.Directory), fakeNetworkPipe));
    }

    [Fact]
    public void AttachCanReuseTagAfterClunk()
    {
        var tag = Guid.NewGuid().ToString("N").Substring(0, 8);
        var sut = new NetworkSessions();
        var fakeNetworkPipe = A.Fake<INetworkPipe>();
        A.CallTo(() => fakeNetworkPipe.AgentID).Returns("agent1_like_tcp");
        
        sut.AddSession(fakeNetworkPipe);
        sut.AttachTagToPointer(tag, TP3Helpers.SetupNode("root", NodeType.Directory), fakeNetworkPipe);
        sut.CloseSession(fakeNetworkPipe, tag);
        Assert.Empty(sut.Connections[fakeNetworkPipe.TP3Transport.TransportTag + ":" + fakeNetworkPipe.AgentID].Pointers);

        // act
        sut.AttachTagToPointer(tag, TP3Helpers.SetupNode("root", NodeType.Directory), fakeNetworkPipe);
        Assert.Single(sut.Connections[fakeNetworkPipe.TP3Transport.TransportTag + ":" + fakeNetworkPipe.AgentID].Pointers);
    }

}