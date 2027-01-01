using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Agent.Logic.Agent;

internal sealed class PermissionNode(INode node, bool writable) : INode
{
    public bool Writable => writable;
    public string Id => node.Id;
    public string Name => node.Name;
    public NodeType NodeType => node.NodeType;
    public ulong Length => node.Length;
    public IEnumerable<INode>? Children => node.Children?.Select(child => new PermissionNode(child, writable));
    public INode? FindChild(string name) => node.FindChild(name) is { } child ? new PermissionNode(child, writable) : null;
    public IMeta? GetMeta() => node.GetMeta();

    public async Task<ITP3DataStream?> Get()
    {
        if (!writable && NodeType == NodeType.Command)
            throw new UnauthorizedAccessException("Commands cannot be opened through a read-only binding.");
        var stream = await node.Get();
        return stream is null || writable ? stream : new ReadOnlyStream(stream);
    }

    private sealed class ReadOnlyStream(ITP3DataStream stream) : ITP3DataStream
    {
        public uint Iounit => stream.Iounit;
        public ulong Position => stream.Position;
        public Task Open() => stream.Open();
        public Task<byte[]> Read(ulong offset, ulong maxCount) => stream.Read(offset, maxCount);
        public Task<ulong> Write(ulong offset, byte[] data) =>
            throw new UnauthorizedAccessException("Binding is read-only.");
        public void Close() => stream.Close();
    }
}
