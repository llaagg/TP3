using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Service.TailScale;

public class TailScaleService : BaseDirectoryNode, IService, IServiceConfigDefaults
{
    private ITP3Logger logger;
    private TailscaleTransport? transport;
    private int port;
    private BaseDirectoryNode control;

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
            ["settings.conf"] = $"# Enable unauthenticated localhost traffic (restart to apply).{Environment.NewLine}localhost=false{Environment.NewLine}"
        };

    public TailScaleService(ITP3Logger logger, int port)
    {
        this.logger = logger;
        this.port = port;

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
        var settings = await configuration.ReadTextAsync(Name, "settings.conf");
        var localhost = ParseLocalhostSetting(settings);

        var newTransport = new TailscaleTransport(this.logger, this.port, localhost);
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

    private static bool ParseLocalhostSetting(string settings)
    {
        bool? localhost = null;
        using var reader = new StringReader(settings);
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#'))
                continue;
            var parts = text.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !parts[0].Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                !bool.TryParse(parts[1], out var value) || localhost.HasValue)
                throw new InvalidDataException($"Invalid Tailscale configuration line {lineNumber}: {line}");
            localhost = value;
        }
        return localhost ?? throw new InvalidDataException("Tailscale configuration requires a localhost setting.");
    }

    public async Task Start()
    {
        var initialized = this.transport ?? throw new InvalidOperationException("Tailscale service is not initialized.");
        await initialized.Start();
    }

    public async Task Stop()
    {
        if(this.transport != null)
        {
            this.transport.Stop();
        }
        await Task.CompletedTask;
    }
}
