using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Service.TailScale;

public class TailScaleService : BaseDirectoryNode, IService, IServiceConfigDefaults
{
    private ITP3Logger logger;
    private TailscaleTransport? transport;
    private BaseDirectoryNode control;
    private IIdentityHandler? identity;
    private IIncommingHandler? incoming;

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
            ["settings.conf"] = $"# Restart to apply changes. Localhost access is disabled.{Environment.NewLine}port=5000{Environment.NewLine}localhost=false{Environment.NewLine}"
        };

    public TailScaleService(ITP3Logger logger, IIdentityHandler? identity = null, IIncommingHandler? incoming = null)
    {
        this.logger = logger;
        this.identity = identity;
        this.incoming = incoming;

        this.Meta(MetaField.Description, "TailScale service");
        this.Meta(MetaField.UTFSymbol, "🌀");

        this.control = new BaseDirectoryNode("control");
        this.AddMetaNodes(control);
    }


    public override IEnumerable<INode>? Children => new List<INode>{ 
        control
    };


    public void Dispose()
    {
        this.transport?.Dispose();
    }

    public async Task Init(IAgent me)
    {
        logger.LogInformation("Initializing TailScale service.");

        await this.EnsureDefaultsAsync(me);
        var configuration = me.Configuration
            ?? throw new InvalidOperationException("Tailscale configuration is unavailable.");
        var settings = ServiceSettings.Parse(await configuration.ReadTextAsync(Name, "settings.conf"), "port", "localhost");
        if (!settings.TryGetValue("localhost", out var localhostText) || !bool.TryParse(localhostText, out var localhost))
            throw new InvalidDataException("Tailscale configuration requires a valid localhost setting.");
        if (localhost)
            throw new InvalidDataException("The unauthenticated localhost listener is no longer supported; set localhost=false.");
        var port = ServiceSettings.Port(settings, 5000);

        var resolvedIdentity = this.identity ?? FindService<IIdentityHandler>(me)
            ?? throw new InvalidOperationException("The identity handler must be provided.");
        var resolvedIncoming = this.incoming ?? FindService<IIncommingHandler>(me)
            ?? throw new InvalidOperationException("The incoming handler must be provided.");
        _ = resolvedIncoming.PeerApprovals;

        this.identity = resolvedIdentity;
        this.incoming = resolvedIncoming;

        var newTransport = new TailscaleTransport(this.logger, port, identity: resolvedIdentity, incoming: resolvedIncoming);
        try
        {
            await me.AddTransport(newTransport);
            this.transport = newTransport;
        }
        catch
        {
            newTransport.Dispose();
            throw;
        }
    }

    public async Task Start()
    {
        var initialized = this.transport ?? throw new InvalidOperationException("Tailscale service is not initialized.");
        (incoming ?? throw new InvalidOperationException("Incoming service is unavailable.")).ValidateTemplates();
        await initialized.Start();
    }

    public async Task Stop()
    {
        if(this.transport != null)
        {
            this.transport.Stop();
            await this.transport.WaitForStopAsync();
        }
    }

    private static T? FindService<T>(IAgent agent) where T : class
    {
        var servicesNode = agent.GetTrunk()?.Children?.FirstOrDefault(c => c.Name == "services");
        return servicesNode?.Children?.OfType<T>().FirstOrDefault();
    }
}
