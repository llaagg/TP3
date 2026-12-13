using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Service.TailScale;

public class TailScaleService : BaseDirectoryNode, IService
{
    private ITP3Logger logger;

    public TailScaleService(ITP3Logger logger)
    {
        this.logger = logger;
    }

    public void Dispose()
    {
        throw new NotImplementedException();
    }

    public Task Init(IAgent me)
    {
        throw new NotImplementedException();
    }

    public Task Start()
    {
        throw new NotImplementedException();
    }

    public Task Stop()
    {
        throw new NotImplementedException();
    }
}