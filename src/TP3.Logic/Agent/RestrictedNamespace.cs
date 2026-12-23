using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;

namespace TP3.Agent.Logic.Agent;

public static class RestrictedNamespace
{
    public sealed record Binding(string Source, string Destination, bool Writable);

    public static IReadOnlyList<Binding> ParseTemplate(string text)
    {
        var result = new List<Binding>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var args = TP3PathArguments.Parse(line);
            if (args.Length != 4 || args[0] != "bind" || args[3] is not ("ro" or "rw"))
                throw new InvalidDataException($"Template line {i + 1} must be: bind <source> <destination> ro|rw.");
            foreach (var path in args[1..3])
            {
                if (!path.StartsWith('/'))
                    throw new InvalidDataException($"Template line {i + 1} requires absolute paths.");
                _ = TP3Path.Split(path);
            }
            if (TP3Path.Split(args[2]).Length == 0)
                throw new InvalidDataException($"Template line {i + 1} cannot bind over the root.");
            result.Add(new Binding(args[1], args[2], args[3] == "rw"));
        }
        return result;
    }

    public static INode Create(INode sharedRoot, IReadOnlyList<Binding> bindings)
    {
        var root = new Trunk(new BaseDirectoryNode("/", "/"));
        foreach (var binding in bindings)
        {
            var node = sharedRoot;
            foreach (var part in TP3Path.Split(binding.Source))
                node = node.Children?.FirstOrDefault(child => child.Name.Equals(part, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"Template source '{binding.Source}' does not exist.");
            root.BindExternal(node, binding.Destination, binding.Writable);
        }
        return root;
    }

}
