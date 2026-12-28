namespace TP3.Interfaces;

public sealed record PeerAcceptResult(
    string Fingerprint,
    string? Template,
    IAuthenticatedChannel? Channel);

public interface IIdentityHandler
{
    string PublicKey { get; }

    Task<PeerAcceptResult> AcceptAsync(
        Stream stream,
        IPeerApprovalRegistry peerApprovals,
        CancellationToken cancellationToken = default);
}
