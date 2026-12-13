using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Service.TailScale;

public class TailScaleService : BaseDirectoryNode, IService
{
    private ITP3Logger logger;
    private TailscaleTransport? transport;
    private int port;
    private BaseDirectoryNode control;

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

        this.transport = new TailscaleTransport(this.logger, this.port);
        await me.AddTransport(this.transport);
    }

    public async Task Start()
    {
        if(this.transport != null)
        {
            await this.transport.Start();
        }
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
