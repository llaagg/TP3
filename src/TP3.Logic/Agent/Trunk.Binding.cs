using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Agent.Logic.Agent;

public partial class Trunk
{
    private sealed class Binding
    {
        private readonly string id = Guid.NewGuid().ToString("N");
        public INode? Node { get; set; }
        public Dictionary<string, Binding> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public INode Directory(string name) => new BaseDirectoryNode(name, id);
    }
}
