namespace TP3.Interfaces;

public interface IIncommingHandler
{
    IPeerApprovalRegistry PeerApprovals { get; }

    void ValidateTemplates();
    Task RecordRequestAsync(string fingerprint, CancellationToken cancellationToken = default);
    INode CreateRoot(string name);
}

public interface IPeerApprovalRegistry
{
    string? Find(string fingerprint);
}
