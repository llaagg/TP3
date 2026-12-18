using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Service.Remote;

public class RemotesService : BaseDirectoryNode, IService
{
    public RemotesService(ITP3Logger logger) : base("remotes")
    {
        this.State = new RemoteNodes();
        this.Control = new ControlNodes(this);
        this.logger = logger;
    }

    public async Task Init(IAgent me)
    {

    }

    public async Task Start()
    {
    }

    public async Task Stop()
    {
    }

    public void Dispose()
    {
        foreach (var connection in this.State.Children ?? Array.Empty<INode>())
        {
            if (connection is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    public async Task<AttachRemoteResult> AttachTcpRemote(string host, int port)
    {
        var result = new AttachRemoteResult();
        var client = new RemoteTcpClient(this.logger, host, port);
        
        try
        {
            await client.ConnectAsync().ConfigureAwait(false);

            this.State.AddConnection(new RemoteConnectionNode(client, client.RootTag, $"{host}:{port}"));

            result.Success = true;
            result.Message = $"Connected successfully to {host}:{port}";
        }
        catch (Exception ex)
        {
            client.Dispose();
            result.Success = false;
            result.Message = $"Failed to connect: {ex.Message}";
        }
        return result;
    }

    override public IEnumerable<INode>? Children => new List<INode>() { State, Control };

    public RemoteNodes State { get; }
    public ControlNodes Control { get; }

    private ITP3Logger logger;
}
