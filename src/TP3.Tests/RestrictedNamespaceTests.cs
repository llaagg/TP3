using System.Text;
using FakeItEasy;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Base;
using TP3.Tests.Integration;

namespace TP3.Tests;

public class RestrictedNamespaceTests
{
    [Fact]
    public async Task MinContainsOnlyReadOnlyStatus()
    {
        var root = RestrictedNamespace.CreateMin();

        Assert.Equal(NodeType.Directory, root.NodeType);
        var status = Assert.Single(root.Children!);
        Assert.Equal("status", status.Name);
        Assert.Equal(NodeType.File, status.NodeType);
        await AssertReadOnly(status, "online\n");
    }

    [Fact]
    public async Task ReadOnlyContainsOnlyStatusAndPublicKey()
    {
        var root = RestrictedNamespace.CreateReadOnly("public key");

        Assert.Equal(new[] { "status", "services" }, root.Children!.Select(node => node.Name));
        var status = root.Children!.Single(node => node.Name == "status");
        var services = root.Children!.Single(node => node.Name == "services");
        var pgp = Assert.Single(services.Children!);
        Assert.Equal("pgp", pgp.Name);
        var state = Assert.Single(pgp.Children!);
        Assert.Equal("state", state.Name);
        var key = Assert.Single(state.Children!);
        Assert.Equal("public-key", key.Name);
        Assert.Equal(NodeType.File, key.NodeType);
        await AssertReadOnly(status, "online\n");
        await AssertReadOnly(key, "public key");
    }

    [Fact]
    public void ReadOnlyRequiresPublicKey()
    {
        Assert.Throws<ArgumentException>(() => RestrictedNamespace.CreateReadOnly(" "));
    }

    [Fact]
    public async Task RestrictedSessionUsesItsOwnRootAndRejectsWritesAndRevocation()
    {
        TP3Message? response = null;
        using var agent = new TP3.Agent.Logic.Agent.Agent();
        await agent.Init();
        var network = A.Fake<INetworkTransport>();
        var peer = A.Fake<IRestrictedPeerPipe>();
        var transport = await agent.AddTransport(network);
        A.CallTo(() => peer.AgentID).Returns("restricted");
        A.CallTo(() => peer.TP3Transport).Returns(transport);
        A.CallTo(() => peer.RestrictedRoot).Returns(RestrictedNamespace.CreateReadOnly("public key"));
        A.CallTo(() => peer.IsAccessAllowed).Returns(true);
        A.CallTo(() => network.Send(peer, A<TP3Message>._))
            .Invokes((INetworkPipe _, TP3Message message) => response = message)
            .Returns(Task.CompletedTask);
        transport.NewUserNetworkConnection(peer);

        await agent.Handle(peer, FlowTest.AttachMessage("root"));
        Assert.Equal(TP3Message.PayloadOneofCase.AttachResponse, response!.PayloadCase);
        Assert.DoesNotContain(transport.GetNode(peer, "root").Children!, node => node.Name == "config");
        await agent.Handle(peer, FlowTest.WalkMessage("root", "file", "status"));
        await agent.Handle(peer, FlowTest.OpenMessage("file"));
        await agent.Handle(peer, FlowTest.ReadMessage("file", 0, 100));
        Assert.Equal("online\n", response!.ReadResponse.Data.ToStringUtf8());
        await agent.Handle(peer, FlowTest.WriteMessage("file", "changed"));
        Assert.Equal("access_denied", response!.Error.Message);

        A.CallTo(() => peer.IsAccessAllowed).Returns(false);
        await agent.Handle(peer, FlowTest.ReadMessage("file", 0, 100));
        Assert.Equal("access_revoked", response!.Error.Message);
        transport.CloseConnection(peer);
    }

    [Fact]
    public async Task RestrictedSessionCannotOpenCommandsEvenWhenVisible()
    {
        TP3Message? response = null;
        using var agent = new TP3.Agent.Logic.Agent.Agent();
        await agent.Init();
        var command = A.Fake<INode>();
        A.CallTo(() => command.Name).Returns("command");
        A.CallTo(() => command.NodeType).Returns(NodeType.Command);
        var root = new BaseDirectoryNode("/", "/", [command]);
        var network = A.Fake<INetworkTransport>();
        var peer = A.Fake<IRestrictedPeerPipe>();
        var transport = await agent.AddTransport(network);
        A.CallTo(() => peer.AgentID).Returns("restricted");
        A.CallTo(() => peer.TP3Transport).Returns(transport);
        A.CallTo(() => peer.RestrictedRoot).Returns(root);
        A.CallTo(() => peer.IsAccessAllowed).Returns(true);
        A.CallTo(() => network.Send(peer, A<TP3Message>._))
            .Invokes((INetworkPipe _, TP3Message message) => response = message)
            .Returns(Task.CompletedTask);
        transport.NewUserNetworkConnection(peer);

        await agent.Handle(peer, FlowTest.AttachMessage("root"));
        await agent.Handle(peer, FlowTest.WalkMessage("root", "command", "command"));
        await agent.Handle(peer, FlowTest.OpenMessage("command"));
        Assert.Equal("access_denied", response!.Error.Message);
        A.CallTo(() => command.Get()).MustNotHaveHappened();
        transport.CloseConnection(peer);
    }

    private static async Task AssertReadOnly(INode node, string expected)
    {
        var stream = (await node.Get())!;
        await stream.Open();
        try
        {
            Assert.Equal(expected, Encoding.UTF8.GetString(await stream.Read(0, 4096)));
            await Assert.ThrowsAsync<NotSupportedException>(() => stream.Write(0, "change"u8.ToArray()));
        }
        finally
        {
            stream.Close();
        }
    }
}
