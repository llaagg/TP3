using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Service.Pgp;
using TP3.Service.Incoming;

namespace TP3.Service.TailScale;

public class TailScaleService : BaseDirectoryNode, IService, IServiceConfigDefaults
{
    private ITP3Logger logger;
    private TailscaleTransport? transport;
    private BaseDirectoryNode control;
    private readonly PgpService? identity;
    private readonly IncomingService? incoming;

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
            ["settings.conf"] = $"# Restart to apply changes. Localhost access is disabled.{Environment.NewLine}port=5000{Environment.NewLine}localhost=false{Environment.NewLine}"
        };

    public TailScaleService(ITP3Logger logger, PgpService? identity = null, IncomingService? incoming = null)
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

        var pgp = identity ?? throw new InvalidOperationException("The PGP service must be enabled for Tailscale access.");
        var policy = incoming ?? throw new InvalidOperationException("The incoming service must be enabled for Tailscale access.");
        _ = policy.PeerApprovals;
        var newTransport = new TailscaleTransport(this.logger, port, identity: pgp,
            incoming: policy);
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
}
