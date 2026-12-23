using System.Text;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Agent.Logic.Agent;

public static class RestrictedNamespace
{
    public static INode CreateMin() => CreateRoot();

    public static INode CreateReadOnly(string publicKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKey);

        var root = CreateRoot();
        var services = new BaseDirectoryNode("services");
        var pgp = new BaseDirectoryNode("pgp");
        var state = new BaseDirectoryNode("state");
        state.AddChild(ReadOnlyText("public-key", publicKey));
        pgp.AddChild(state);
        services.AddChild(pgp);
        root.AddChild(services);
        return root;
    }

    private static BaseDirectoryNode CreateRoot()
    {
        var root = new BaseDirectoryNode("/", "/");
        root.AddChild(ReadOnlyText("status", "online\n"));
        return root;
    }

    private static INode ReadOnlyText(string name, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new StreamNode(() => new MemoryStream(bytes, writable: false), name);
    }
}
