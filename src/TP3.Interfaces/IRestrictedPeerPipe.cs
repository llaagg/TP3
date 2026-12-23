namespace TP3.Interfaces;

public interface IRestrictedPeerPipe : INetworkPipe
{
    INode RestrictedRoot { get; }
    bool IsAccessAllowed { get; }
}
