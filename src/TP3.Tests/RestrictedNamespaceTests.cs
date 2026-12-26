using System.Text;
using FakeItEasy;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Base;
using TP3.Protocol;
using TP3.Tests.Integration;

namespace TP3.Tests;

public class RestrictedNamespaceTests
{
    [Theory]
    [InlineData("bind relative /out ro")]
    [InlineData("bind /source /out")]
    [InlineData("bind /source /out maybe")]
    [InlineData("bind /source / ro")]
    [InlineData("run /source /out ro")]
    public void InvalidTemplateCommandsFailClosed(string text) =>
        Assert.ThrowsAny<Exception>(() => RestrictedNamespace.ParseTemplate(text));

    [Fact]
    public void TemplateRequiresExistingSourcesAndBuildsIsolatedRoot()
    {
        var source = new BaseDirectoryNode("/", "/", [new BaseDirectoryNode("service")]);
        var bindings = RestrictedNamespace.ParseTemplate("# comment\nbind /service /export ro\n");
        var root = RestrictedNamespace.Create(source, bindings);
        Assert.Equal("export", Assert.Single(root.Children!).Name);
        Assert.Throws<InvalidDataException>(() =>
            RestrictedNamespace.Create(source, RestrictedNamespace.ParseTemplate("bind /missing /export rw")));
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
        var source = new BaseDirectoryNode("/", "/", [new StreamNode(() => "online\n", "status")]);
        var root = RestrictedNamespace.Create(source, RestrictedNamespace.ParseTemplate("bind /status /status ro"));
        A.CallTo(() => peer.RestrictedRoot).Returns(root);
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

}
