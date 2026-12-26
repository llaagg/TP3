using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Agent.Logic.Transport;

public class IpcTransport : INetworkTransport
{
    private readonly int port;
    public IpcTransport(int port, ITP3Logger? logger = null) => this.port = port;

    public string Describe() => $"Disabled IPC transport on port {port}";

    public Task Init(ITP3Transport tp3CommunicationHandler) => Task.CompletedTask;

    public Task Start() =>
        throw new InvalidOperationException("The unauthenticated IPC listener is disabled.");

    public Task Send(INetworkPipe session, TP3Message message) =>
        throw new InvalidOperationException("The IPC listener is disabled.");

    public void Stop() { }
    public void Dispose() { }
    internal Task WaitForStopAsync() => Task.CompletedTask;
}
