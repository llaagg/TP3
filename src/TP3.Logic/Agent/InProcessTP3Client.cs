using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Client;

namespace TP3.Agent.Logic.Agent;

public sealed class InProcessTP3Client(Func<Task<IAgent>> getAgent, ITP3Logger? logger = null) : ITP3Client
{
    private LocalTp3FileClient.LocalSession? session;
    private TP3Message? response;

    public async Task ConnectAsync()
    {
        if (session is not null)
            return;

        var agent = await getAgent().ConfigureAwait(false);
        session = await LocalTp3FileClient.LocalSession.Create(agent, logger).ConfigureAwait(false);
    }

    public Task DisconnectAsync()
    {
        session?.Dispose();
        session = null;
        response = null;
        return Task.CompletedTask;
    }

    public async Task SendMessageAsync(TP3Message message)
    {
        var current = session ?? throw new InvalidOperationException("Local TP3 client is not connected.");
        if (response is not null)
            throw new InvalidOperationException("The previous TP3 response has not been received.");
        response = await current.Send(message).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<TP3Message> ListenAsync()
    {
        if (session is null)
            throw new InvalidOperationException("Local TP3 client is not connected.");
        var result = response ?? throw new InvalidOperationException("No TP3 response is available.");
        response = null;
        yield return result;
        await Task.CompletedTask;
    }
}
