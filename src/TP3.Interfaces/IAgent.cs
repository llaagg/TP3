using TP3.Messages;

namespace TP3.Interfaces;

public interface IAgent : IDisposable
{    
    IServiceConfiguration? Configuration => null;
    ITp3FileClient Files => throw new NotSupportedException("This agent does not provide a TP3 file client.");
    INode GetTrunk();
    Task<ITP3Transport> AddTransport(INetworkTransport transport);
    Task Handle(INetworkPipe incomingTransport, TP3Message request);
    Task Init();
    Task Start();
    Task Stop();
}