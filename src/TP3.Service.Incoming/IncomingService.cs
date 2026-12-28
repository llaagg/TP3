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
    private readonly SemaphoreSlim requestLock = new(1, 1);
    private const int MaxPendingRequests = 1024;

    public IncomingService() : base("incoming") =>
        this.Meta(MetaField.Description, "Incoming peer access policies and namespace templates.");

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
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
        await config.EnsureDirectoryAsync(Name, "peers");
        await config.EnsureDirectoryAsync(Name, "requests");
        var entries = new List<string>();
        foreach (var peer in await config.ListFilesAsync(Name, "peers"))
        {
            var text = await config.ReadTextAsync(Name, $"peers/{peer}");
            var lines = text.Split('\n').Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#')).ToArray();
            if (lines.Length != 1)
                throw new InvalidDataException($"Peer file '{peer}' must contain exactly one fingerprint and template entry.");
            try
            {
                _ = PeerApprovalRegistry.Parse(lines[0]);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"Invalid peer file '{peer}': {ex.Message}", ex);
            }
            entries.Add(lines[0]);
        }
        var registry = PeerApprovalRegistry.Parse(string.Join('\n', entries));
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
        await requestLock.WaitAsync(cancellationToken);
        try
        {
            var requests = await config.ListFilesAsync(Name, "requests");
            var peers = await config.ListFilesAsync(Name, "peers");
            foreach (var (folder, names) in new[] { ("requests", requests), ("peers", peers) })
            {
                foreach (var name in names)
                {
                    var text = await config.ReadTextAsync(Name, $"{folder}/{name}");
                    if (PeerApprovalRegistry.Parse(text).Find(fingerprint) is not null)
                        return;
                }
            }
            if (requests.Count >= MaxPendingRequests)
                throw new InvalidOperationException("Incoming request limit reached; review or remove pending requests.");
            var existing = new HashSet<string>(requests.Concat(peers), StringComparer.OrdinalIgnoreCase);
            for (var number = 1; number <= int.MaxValue; number++)
            {
                var name = $"client{number:D2}";
                if (existing.Contains(name))
                    continue;
                if (await config.CreateTextIfAbsentAsync(Name, $"requests/{name}", $"{fingerprint} min\n"))
                    return;
            }
            throw new InvalidOperationException("No available name for the incoming request.");
        }
        finally
        {
            requestLock.Release();
        }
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
