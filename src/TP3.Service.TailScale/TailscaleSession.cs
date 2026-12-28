using TP3.Interfaces;

namespace TP3.Service.TailScale;

internal sealed class TailscaleSession : IRestrictedPeerPipe
{
    public TailscaleSession(IAuthenticatedChannel channel, ITP3Transport transport, INetworkTransport networkTransport,
        INode root)
    {
        Channel = channel;
        TP3Transport = transport;
        Transport = networkTransport;
        RestrictedRoot = root;
    }

    public IAuthenticatedChannel Channel { get; }
    public INode RestrictedRoot { get; }
    public bool IsAccessAllowed => true;
    public INetworkTransport Transport { get; }
    public ITP3Transport TP3Transport { get; }
    public string AgentID { get; } = Guid.NewGuid().ToString("N");
}
