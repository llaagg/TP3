using Google.Protobuf;
using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Agent.Logic.Agent;

public class MessageHandler
{
    
    public MessageHandler(IAgent agent, IRouter router, ITP3Logger? logger = null)
    {
        
        this.walker = new PathWalker();
        this.agent = agent;
        this.router = router;
        this.logger = logger;
    }

    private readonly PathWalker walker;
    private readonly IAgent agent;
    private readonly IRouter router;
    private readonly ITP3Logger? logger;

    public async Task Handle(INetworkPipe incomingTransport, TP3Message request)
    {
        if (incomingTransport is not IInProcessPipe and not IRestrictedPeerPipe)
        {
            await router.Respond(this.agent, CreateErrorMessage(request.Tag, "authentication_required"), incomingTransport);
            return;
        }
        if (incomingTransport is IRestrictedPeerPipe restricted)
        {
            if (!restricted.IsAccessAllowed)
            {
                await router.Respond(this.agent, CreateErrorMessage(request.Tag, "access_revoked"), incomingTransport);
                return;
            }
            if (request.PayloadCase == TP3Message.PayloadOneofCase.WriteRequest &&
                Trunk.Unwrap(incomingTransport.TP3Transport.GetNode(incomingTransport, request.Tag)) is not PermissionNode { Writable: true })
            {
                await router.Respond(this.agent, CreateErrorMessage(request.Tag, "access_denied"), incomingTransport);
                return;
            }
        }

        if (request.Signature is not null)
        {
            await router.Respond(this.agent, CreateErrorMessage(request.Tag, "signed_messages_not_supported"), incomingTransport);
            return;
        }

        switch (request.PayloadCase)
        {
            case TP3Message.PayloadOneofCase.WalkRequest:
                    await Walk(incomingTransport, request);
                    break;
            case TP3Message.PayloadOneofCase.ReadRequest:
                    await Read(incomingTransport, request);
                    break;
            case TP3Message.PayloadOneofCase.AttachRequest:
                    await Attach(incomingTransport, request);
                    break;
            case TP3Message.PayloadOneofCase.OpenRequest:
                    await Open(incomingTransport, request); 
                    break;
            case TP3Message.PayloadOneofCase.ClunkRequest:
                    await Clunk(incomingTransport, request);
                    break;
            case TP3Message.PayloadOneofCase.WriteRequest:
                    await Write(incomingTransport, request);
                    break;
            default:
                    await Unknown(incomingTransport, request);
                    break;
        }
    }

    /// <summary>
    /// We have incoming data to write
    /// </summary>
    /// <param name="incomingTransport"></param>
    /// <param name="request"></param>
    /// <returns></returns>
    /// <exception cref="NotImplementedException"></exception>
    private async Task Write(INetworkPipe incomingTransport, TP3Message request)
    {
        var tag = request.Tag;
       
        var pointer = incomingTransport.TP3Transport.GetPointer(incomingTransport, tag);
        if (pointer == null)
        {
            // not attched?
            await router.Respond(this.agent, CreateErrorMessage(tag, "not_attached"), incomingTransport);
            return;
        }
        if (pointer.Data == null)
        {
            // not opened?
            await router.Respond(this.agent, CreateErrorMessage(tag, "not_opened"), incomingTransport);
            return;
        }

        try
        {
            var bytes = await pointer.Data.Write(request.WriteRequest.Offset, request.WriteRequest.Data.ToByteArray());
            var response = new TP3WriteResponse();
            response.Count = bytes;
            await router.Respond(this.agent, CreateMessage(tag, m => m.WriteResponse = response), incomingTransport);
        }
        catch (Exception ex)
        {
            await router.Respond(this.agent, CreateErrorMessage(tag, "write_error", ex.Message), incomingTransport);
        }
    }

    private async Task Unknown(INetworkPipe incomingTransport, TP3Message request)
    {
        await router.Respond(this.agent, CreateErrorMessage(request.Tag, $"Unhandled TP3 message: {request.AttachRequest}"), incomingTransport);
    }

    private async Task Clunk(INetworkPipe incomingTransport, TP3Message request)
    {
        var tag = request.Tag;
        var response = await Clunk(incomingTransport, tag, request.ClunkRequest);

        await router.Respond(this.agent, CreateMessage(tag, m => m.ClunkResponse = response), incomingTransport);
    }

    private async Task Open(INetworkPipe incomingTransport, TP3Message request)
    {
        var tag = request.Tag;
        var response = await OpenStream(incomingTransport, tag, request.OpenRequest);

        await router.Respond(this.agent, response, incomingTransport);
    }

    private async Task Attach(INetworkPipe incomingTransport, TP3Message request)
    {
        var tag = request.Tag;
        var response = await AttachTagToConnectionAndGetRootGiq(incomingTransport, tag, request.AttachRequest);

        await router.Respond(this.agent, CreateMessage(tag, m => m.AttachResponse = response), incomingTransport);
    }

    private async Task Read(INetworkPipe incomingTransport, TP3Message request)
    {
        var tag = request.Tag;
        var node = incomingTransport.TP3Transport.GetNode(incomingTransport, tag);

        if (node == null)
        {
            await router.Respond(this.agent, CreateErrorMessage(tag, "Node not found."), incomingTransport);
        }
        else
        {
            await ReadDataAndSend(request.ReadRequest, tag, incomingTransport);
        }
    }

    private async Task Walk(INetworkPipe incomingTransport, TP3Message request)
    {
        var tag = request.Tag;

        // if we have new tag, we need to create a new pointer for it, by cloening the current node and attaching it to the new tag
        if (!string.IsNullOrEmpty(request.WalkRequest.NewTag))
        {
            var oldPointer = incomingTransport.TP3Transport.GetPointer(incomingTransport, tag);
            var newTag = request.WalkRequest.NewTag;
            incomingTransport.TP3Transport.AttachTag(newTag, oldPointer.Node, incomingTransport);
            tag = newTag;
        }

        var pointer = incomingTransport.TP3Transport.GetPointer(incomingTransport, tag);
        var nodes = await walker.WalkAsync(request.WalkRequest, pointer.Node).ConfigureAwait(false);

        pointer.Node = nodes.LastOrDefault() ?? pointer.Node;

        var response = new TP3WalkResponse();
        response.Infos.Add(nodes.Select(ToNodeInfo));

        await router.Respond(this.agent, CreateMessage(tag, m => m.WalkResponse = response), incomingTransport);
    }

    private async Task<TP3ClunkResponse> Clunk(INetworkPipe incomingTransport, string tag, TP3ClunkRequest tP3ClunkRequest)
    {
        var pointer = incomingTransport.TP3Transport.GetPointer(incomingTransport, tag);
        if (pointer != null)
        {
            try
            {
                pointer.Data?.Close();
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "Error closing data stream for tag: {Tag}", tag);
            }
            finally
            {
                pointer.Data = null;
            }
        }

        await incomingTransport.TP3Transport.ClosePointer(incomingTransport, tag);

        var response = new TP3ClunkResponse();
        return response;
    }

    public async Task<TP3Message> OpenStream(INetworkPipe incomingTransport, string tag, TP3OpenRequest tP3OpenRequest)
    {
        // let's find the node in this connection
        if (string.IsNullOrEmpty(tag))
        {
            throw new ArgumentException("Tag cannot be null or empty for open request.");
        }

        var node = incomingTransport.TP3Transport.GetNode(incomingTransport, tag);
        if (incomingTransport is IRestrictedPeerPipe && node.NodeType == NodeType.Command &&
            Trunk.Unwrap(node) is not PermissionNode { Writable: true })
            return CreateErrorMessage(tag, "access_denied");
        try{
            var data = await incomingTransport.TP3Transport.GetData(incomingTransport, tag);

            return CreateMessage(tag, m => m.OpenResponse = new TP3OpenResponse
            {
                Info = ToNodeInfo(node),
                Iounit = data.Iounit,
            });
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Error opening data stream for tag: {Tag}", tag);
            return CreateErrorMessage(tag, "open_error", ex.Message);
        }
    }

    public async Task ReadDataAndSend(TP3ReadRequest tP3ReadRequest, string tag, INetworkPipe incomingTransport)
    {
        TP3ReadResponse response = new TP3ReadResponse();

        var pointer = incomingTransport.TP3Transport.GetPointer(incomingTransport, tag);
        if (pointer == null)
        {
            // not attched?
            await router.Respond(this.agent, CreateErrorMessage(tag, "not_attached"), incomingTransport);
            return;
        }
        if (pointer.Data == null)
        {
            // not opened?
            await router.Respond(this.agent, CreateErrorMessage(tag, "not_opened"), incomingTransport);
            return;
        }

        try
        {
            var bytes = await pointer.Data.Read(tP3ReadRequest.Offset, tP3ReadRequest.MaxBytes);
            response.Data = ByteString.CopyFrom(bytes);
            await router.Respond(this.agent, CreateMessage(tag, m => m.ReadResponse = response), incomingTransport);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Error reading data for tag: {Tag}", tag);
            await router.Respond(this.agent, CreateErrorMessage(tag, "read_error", ex.Message), incomingTransport);
        }
    }

    private async Task<TP3AttachResponse> AttachTagToConnectionAndGetRootGiq(INetworkPipe incomingNetworkSession, string tag, TP3AttachRequest tP3AttachRequest)
    {
        var result = new TP3AttachResponse();

        var trunk = incomingNetworkSession switch
        {
            ISharedNamespacePipe => this.agent.GetTrunk(),
            IRestrictedPeerPipe restricted => incomingNetworkSession.TP3Transport.GetOrCreateNamespace(
                incomingNetworkSession, () => restricted.RestrictedRoot),
            _ => incomingNetworkSession.TP3Transport.GetOrCreateNamespace(
                incomingNetworkSession, () => new SessionNamespace(this.agent.GetTrunk()))
        };

        // register Tag
        incomingNetworkSession.TP3Transport.AttachTag(tag, trunk, incomingNetworkSession);

        // get quid
        result.Info = ToNodeInfo(trunk);

        return result;
    }

    private static TP3Message CreateMessage(string tag, Action<TP3Message> payloadSetter)
    {
        var message = new TP3Message
        {
            Tag = tag,
        };

        payloadSetter(message);
        return message;
    }

    public static TP3Message CreateErrorMessage(string tag, string error, params string[] args)
    {
        return new TP3Message
        {
            Tag = tag,
            Error = new TP3Error
            {
                Message = error,
                Args = { args }
            }
        };
    }

    private static NodeInfo ToNodeInfo(INode node)
    {
        return new NodeInfo
        {
            Id = node.Id,
            NodeType = node.NodeType,
        };
    }
}