using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Service.Pgp;

namespace TP3.Service.Incoming;

public sealed class IncomingService : BaseDirectoryNode, IService, IServiceConfigDefaults
{
    private PeerApprovalRegistry? approvals;
    private IReadOnlyDictionary<string, IReadOnlyList<RestrictedNamespace.Binding>>? templates;
    private INode? sharedRoot;

    public IncomingService() : base("incoming") =>
        this.Meta(MetaField.Description, "Incoming peer access policies and namespace templates.");

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
            ["peers.conf"] = "# Approved client fingerprints and template names, one per line: FINGERPRINT TEMPLATE\n# Restart TP3 to apply changes.\n",
            ["template-min.conf"] = "bind /services/pgp/state/status /status ro\n",
            ["template-ro.conf"] = "bind /services/pgp/state/status /status ro\nbind /services/pgp/state/public-key /services/pgp/state/public-key ro\n"
        };

    public PeerApprovalRegistry PeerApprovals =>
        approvals ?? throw new InvalidOperationException("Incoming peer configuration is not initialized.");

    public async Task Init(IAgent me)
    {
        approvals = null;
        templates = null;
        sharedRoot = null;
        await this.EnsureDefaultsAsync(me);
        var config = me.Configuration ?? throw new InvalidOperationException("Incoming configuration is unavailable.");
        var registry = PeerApprovalRegistry.Parse(await config.ReadTextAsync(Name, "peers.conf"));
        var loaded = new Dictionary<string, IReadOnlyList<RestrictedNamespace.Binding>>(StringComparer.Ordinal);
        foreach (var template in registry.Templates)
            loaded.Add(template, RestrictedNamespace.ParseTemplate(
                await config.ReadTextAsync(Name, $"template-{template}.conf")));
        sharedRoot = me.GetTrunk() ?? throw new InvalidOperationException("The shared namespace is unavailable.");
        templates = loaded;
        approvals = registry;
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
