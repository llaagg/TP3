using System.Text;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Messages;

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
