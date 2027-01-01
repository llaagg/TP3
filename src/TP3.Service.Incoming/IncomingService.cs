using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Service.Pgp;

namespace TP3.Service.Incoming;

public sealed class IncomingService : BaseDirectoryNode, IService, IServiceConfigDefaults, IIncommingHandler
{
    private PeerApprovalRegistry? approvals;
    private IReadOnlyDictionary<string, IReadOnlyList<RestrictedNamespace.Binding>>? templates;
    private INode? sharedRoot;
    private IServiceConfiguration? configuration;
    private const int MaxPendingRequests = 1024;

    public IncomingService() : base("incoming") =>
        this.Meta(MetaField.Description, "Incoming peer access policies and namespace templates.");

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
            ["peers.list"] = "",
            ["requests.list"] = "",
            ["templates/min"] = "bind /services/pgp/state/status /status ro\n",
            ["templates/ro"] = "bind /services/pgp/state/status /status ro\nbind /services/pgp/state/public-key /services/pgp/state/public-key ro\n"
        };

    public PeerApprovalRegistry PeerApprovals =>
        approvals ?? throw new InvalidOperationException("Incoming peer configuration is not initialized.");

    IPeerApprovalRegistry IIncommingHandler.PeerApprovals => PeerApprovals;

    public async Task Init(IAgent me)
    {
        approvals = null;
        templates = null;
        sharedRoot = null;
        configuration = null;
        await this.EnsureDefaultsAsync(me);
        var config = me.Configuration ?? throw new InvalidOperationException("Incoming configuration is unavailable.");
        var registry = PeerApprovalRegistry.Parse(await config.ReadTextAsync(Name, "peers.list"));
        var loaded = new Dictionary<string, IReadOnlyList<RestrictedNamespace.Binding>>(StringComparer.Ordinal);
        foreach (var template in registry.Templates)
            loaded.Add(template, RestrictedNamespace.ParseTemplate(
                await config.ReadTextAsync(Name, $"templates/{template}")));
        sharedRoot = me.GetTrunk() ?? throw new InvalidOperationException("The shared namespace is unavailable.");
        templates = loaded;
        approvals = registry;
        configuration = config;
    }

    public async Task RecordRequestAsync(string fingerprint, CancellationToken cancellationToken = default)
    {
        var config = configuration ?? throw new InvalidOperationException("Incoming peer configuration is not initialized.");
        _ = PeerApprovalRegistry.Parse($"{fingerprint} min");
        await config.UpdateTextAsync(Name, "requests.list", async text =>
        {
            var requests = PeerApprovalRegistry.Parse(text);
            var peers = PeerApprovalRegistry.Parse(await config.ReadTextAsync(Name, "peers.list"));
            if (requests.Find(fingerprint) is not null || peers.Find(fingerprint) is not null)
                return text;
            if (text.Split('\n').Count(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#')) >= MaxPendingRequests)
                throw new InvalidOperationException("Incoming request limit reached; review or remove pending requests.");
            return text + (text.Length > 0 && !text.EndsWith('\n') ? "\n" : "") + $"{fingerprint} min\n";
        }, cancellationToken);
    }

    public INode CreateRoot(string name)
    {
        var configured = templates ?? throw new InvalidOperationException("Incoming templates are not initialized.");
        if (!configured.TryGetValue(name, out var bindings))
            throw new InvalidDataException($"Incoming template '{name}' is not configured.");
        return RestrictedNamespace.Create(sharedRoot!, bindings);
    }

    public void ValidateTemplates()
    {
        _ = PeerApprovals;
        foreach (var name in templates!.Keys)
            _ = CreateRoot(name);
    }

    public Task Start()
    {
        ValidateTemplates();
        return Task.CompletedTask;
    }

    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }
}
