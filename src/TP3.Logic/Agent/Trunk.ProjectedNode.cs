using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Agent.Logic.Agent;

public partial class Trunk
{
    internal static INode Unwrap(INode node)
    {
        while (node is ProjectedNode projected)
            node = projected.Node;
        return node;
    }

    private sealed class ProjectedNode(Trunk trunk, string name, INode node, Binding binding) : INode
    {
        internal INode Node => node;
        public string Id => node.Id;
        public string Name => name;
        public NodeType NodeType => node.NodeType;
        public ulong Length => node.Length;
        public IEnumerable<INode>? Children => NodeType == NodeType.Directory
            ? trunk.ProjectChildren(node.Children, binding)
            : null;
        public Task<ITP3DataStream?> Get() => node.Get();
        public IMeta? GetMeta() => node.GetMeta();
    }
}
