using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;

namespace TP3.Agent.Logic.Agent;

public partial class Trunk : INode
{
    private readonly IList<IService>? services;
    private readonly INode? sourceRoot;
    private readonly Binding root = new();
    private readonly object sync = new();

    public Trunk(IList<IService> services)
    {
        this.services = services;
    }

    internal Trunk(INode sourceRoot)
    {
        this.sourceRoot = sourceRoot;
    }

    public string Id => "/";
    public string Name => "/";
    public NodeType NodeType => NodeType.Directory;
    public ulong Length => 0;
    public Task<ITP3DataStream?> Get() => Task.FromResult<ITP3DataStream?>(null);

    public IEnumerable<INode>? Children => ProjectChildren(GetBaseChildren(), root);

    private IEnumerable<INode>? GetBaseChildren()
    {
        if (sourceRoot is not null)
            return sourceRoot.Children;

        var serviceDirectory = new BaseDirectoryNode("services", "services", services!.Cast<INode>().ToList());
        return [serviceDirectory];
    }

    public void Bind(string source, string destination, bool writable = true)
    {
        var sourcePath = ParseAbsolutePath(source);
        var destinationPath = ParseAbsolutePath(destination);
        if (destinationPath.Length == 0)
            throw new ArgumentException("Binding over the namespace root is not supported.");

        lock (sync)
        {
            var sourceNode = Resolve(sourcePath)
                ?? throw new InvalidOperationException($"Source '{source}' does not exist.");
            ValidateDestinationParents(destinationPath);
            ValidateDestinationType(destinationPath, sourceNode);

            var binding = GetOrCreateBinding(destinationPath);
            binding.Node = writable ? sourceNode : new PermissionNode(sourceNode, false);
            binding.Children.Clear();
        }
    }

    internal void BindExternal(INode source, string destination, bool writable)
    {
        var destinationPath = ParseAbsolutePath(destination);
        if (destinationPath.Length == 0)
            throw new ArgumentException("Binding over the namespace root is not supported.");
        lock (sync)
        {
            ValidateDestinationParents(destinationPath);
            ValidateDestinationType(destinationPath, source);
            var binding = GetOrCreateBinding(destinationPath);
            binding.Node = new PermissionNode(source, writable);
            binding.Children.Clear();
        }
    }

    private void ValidateDestinationParents(string[] destinationPath)
    {
        INode parent = this;
        for (var i = 0; i < destinationPath.Length - 1; i++)
        {
            var child = FindChild(parent, destinationPath[i]);
            if (child is null)
                break;
            if (child.NodeType != NodeType.Directory)
                throw new InvalidOperationException($"Destination parent '{destinationPath[i]}' is not a directory.");
            parent = child;
        }
    }

    private void ValidateDestinationType(string[] destinationPath, INode sourceNode)
    {
        var existing = Resolve(destinationPath);
        if (existing is not null && (existing.NodeType == NodeType.Directory) != (sourceNode.NodeType == NodeType.Directory))
            throw new InvalidOperationException("Source and destination must both be directories or both be non-directories.");
    }

    private Binding GetOrCreateBinding(IEnumerable<string> path)
    {
        var binding = root;
        foreach (var segment in path)
        {
            if (!binding.Children.TryGetValue(segment, out var next))
            {
                next = new Binding();
                binding.Children.Add(segment, next);
            }
            binding = next;
        }
        return binding;
    }

    private static string[] ParseAbsolutePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith('/'))
            throw new ArgumentException("Namespace paths must be absolute.");
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        _ = TP3Path.Join(segments);
        return segments;
    }

    private INode? Resolve(IEnumerable<string> path)
    {
        INode? node = this;
        foreach (var segment in path)
        {
            node = FindChild(node, segment);
            if (node is null)
                return null;
        }
        return node;
    }

    private static INode? FindChild(INode parent, string name) =>
        parent.Children?.FirstOrDefault(child => child.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private INode[] ProjectChildren(IEnumerable<INode>? children, Binding binding)
    {
        lock (sync)
        {
            var remaining = new Dictionary<string, Binding>(binding.Children, StringComparer.OrdinalIgnoreCase);
            var result = new List<INode>();
            AddExistingChildren(result, children, remaining);
            AddBindingChildren(result, remaining);
            return result.ToArray();
        }
    }

    private void AddExistingChildren(List<INode> result, IEnumerable<INode>? children, Dictionary<string, Binding> remaining)
    {
        foreach (var child in children ?? [])
        {
            if (remaining.Remove(child.Name, out var mount))
                result.Add(new ProjectedNode(this, child.Name, mount.Node ?? child, mount));
            else
                result.Add(child);
        }
    }

    private void AddBindingChildren(List<INode> result, Dictionary<string, Binding> remaining)
    {
        foreach (var (name, mount) in remaining)
            result.Add(new ProjectedNode(this, name, mount.Node ?? mount.Directory(name), mount));
    }
}
