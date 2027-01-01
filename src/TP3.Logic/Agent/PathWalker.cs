using System;
using System.Collections.Generic;
using System.Linq;
using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Agent.Logic.Agent;

public sealed class PathWalker
{
    public PathWalker()
    {
    }

    public async Task<List<INode>> WalkAsync(TP3WalkRequest request, INode startingNode)
    {
        return ResolveNode(startingNode, request.Path).ToList();
    }

    private IEnumerable<INode> ResolveNode(INode startingNode, IList<string> requestPath)
    {
        var segments = requestPath
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        INode? current = startingNode;
        
        foreach (var segment in segments)
        {
            if (current.NodeType != NodeType.Directory)
            {
                yield break;
            }

            current = current.FindChild(segment);

            if (current is null)
            {
                yield break;
            }

            yield return current;
        }
    }

}
