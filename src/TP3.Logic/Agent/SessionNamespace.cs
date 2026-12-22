using TP3.Interfaces;
using TP3.Logic.Templates;
using TP3.Messages;

namespace TP3.Agent.Logic.Agent;

internal sealed class SessionNamespace : INode
{
    private readonly Trunk root;
    private readonly NameSpacesService.BindCommand bind;

    public SessionNamespace(INode trunk)
    {
        root = new Trunk(trunk);
        bind = new NameSpacesService.BindCommand(() => root);
    }

    public string Id => root.Id;
    public string Name => root.Name;
    public NodeType NodeType => root.NodeType;
    public ulong Length => root.Length;
    public IEnumerable<INode>? Children => Wrap(root.Children);
    public Task<ITP3DataStream?> Get() => root.Get();
    public IMeta? GetMeta() => ((INode)root).GetMeta();

    private IEnumerable<INode>? Wrap(IEnumerable<INode>? nodes) =>
        nodes?.Select(node => new SessionNode(this, node));

    private sealed class SessionNode(SessionNamespace owner, INode node) : INode
    {
        public string Id => node.Id;
        public string Name => node.Name;
        public NodeType NodeType => node.NodeType;
        public ulong Length => node.Length;
        public IEnumerable<INode>? Children => owner.Wrap(node.Children);
        public Task<ITP3DataStream?> Get() =>
            Trunk.Unwrap(node) is NameSpacesService.BindCommand ? owner.bind.Get() : node.Get();
        public IMeta? GetMeta() => node.GetMeta();
    }
}
