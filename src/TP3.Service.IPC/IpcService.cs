using TP3.Agent.Logic.Transport;
using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Service.IPC;

public class IpcService : BaseDirectoryNode, IService, IServiceConfigDefaults
{
    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string> { ["settings.conf"] = $"# Restart to apply changes.{Environment.NewLine}port=5001{Environment.NewLine}" };

    public IpcService(ITP3Logger? logger) :
        base()
    {
        this.Port = 5001;
        this.logger = logger;

        this.State = new StateNode(this);
    }

    public int Port { get; private set; }

    private ITP3Logger? logger;
    public IpcTransport? transport = null;

    public override IEnumerable<INode>? Children => new List<INode>{ this.State };

    public StateNode State { get; private set; }

    public async Task Init(IAgent me)
    {
        this.logger?.LogInformation("Initializing IPC service...");

        var configuration = me.Configuration ?? throw new InvalidOperationException("IPC configuration is unavailable.");
        await this.EnsureDefaultsAsync(me);
        var settings = ServiceSettings.Parse(await configuration.ReadTextAsync(Name, "settings.conf"), "port");
        this.Port = ServiceSettings.Port(settings, 5001);

        this.transport = new IpcTransport(this.Port, this.logger);

        await me.AddTransport(this.transport);
    }

    public async Task Start()
    {
        this.logger?.LogInformation("Starting IPC service...");
        if(this.transport!=null)
        {
            await transport.Start();
        }
    }

    public async Task Stop()
    {
        this.logger?.LogInformation("Stopping IPC service...");
        if (this.transport is not null)
        {
            this.transport.Stop();
            await this.transport.WaitForStopAsync();
        }
    }

    public void Dispose()
    {
        this.transport?.Dispose();
    }
}
