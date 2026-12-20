using TP3.Messages;

namespace TP3.Interfaces;

public interface ITP3Transport : IDisposable
{
    /// <summary>
    /// Uniq tag for all transports
    /// </summary>
    string TransportTag { get; } 
    Task Send(INetworkPipe session, TP3Message message);
    Task Init(INetworkManager agentHost, IRouter router);
    void NewUserNetworkConnection(INetworkPipe session);
    INode GetOrCreateNamespace(INetworkPipe session, Func<INode> createNamespace);
    void CloseConnection(INetworkPipe session);
    INode GetNode(INetworkPipe incomingTransport, string tag);
    void AttachTag(string tag, INode rootNode, INetworkPipe incomingNetworkSession);
    Task<ITP3DataStream> GetData(INetworkPipe incomingTransport, string tag);
    IPointer GetPointer(INetworkPipe incomingTransport, string tag);
    Task Route(INetworkPipe session, TP3Message message);
    Task ClosePointer(INetworkPipe incomingTransport, string tag);
}
