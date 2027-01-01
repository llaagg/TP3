using TP3.Messages;

namespace TP3.Protocol.Client;

public interface ITP3Client
{
    Task ConnectAsync();
    Task DisconnectAsync();
    Task SendMessageAsync(TP3Message message);
    IAsyncEnumerable<TP3Message> ListenAsync();
}
