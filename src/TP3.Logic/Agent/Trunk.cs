using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Base;

namespace TP3.Agent.Logic.Agent;

/// <summary>
/// this is the place where all streams will be availble
/// covering:
///  storage 
///  events (incl. events that allow to start compute) like bus of events
///  stream (incl. multimedia streams)
/// each stream should provide metadata, 
///  r or w what is there, where is it, what is the transport
///  is 
///  
/// </summary>
public class Trunk : INode
{
    private IList<IService> services;

    private INode nameSpaces;
    private readonly Dictionary<string, INode> mounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object sync = new();

    public Trunk(IList<IService> services, INode nameSpaces)
    {
        this.services = services;
        this.nameSpaces = nameSpaces;
    }

    public string Id => "/";

    public string Name => "/";

    public NodeType NodeType => NodeType.Directory;

    public IEnumerable<INode>? Children
    {
        get
        {
            lock (sync)
            {
                return new INode[] { new BaseDirectoryNode("services", "services", services.Cast<INode>().ToList()), nameSpaces }
                    .Concat(mounts.Values).ToArray();
            }
        }
    }

    public void Mount(INode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (string.IsNullOrWhiteSpace(node.Name) || node.Name is "." or ".." || node.Name.Contains('/') || node.Name.Contains('\\'))
            throw new ArgumentException("Invalid root node name.", nameof(node));
        if (node.Name.Equals("services", StringComparison.OrdinalIgnoreCase) || node.Name.Equals(nameSpaces.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Root node '{node.Name}' is reserved.");
        lock (sync)
            mounts[node.Name] = node;
    }

    public ulong Length => throw new NotImplementedException();

    public async Task<ITP3DataStream?> Get()
    {
        return null;
    }
}
