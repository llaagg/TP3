using TP3.Messages;

namespace TP3.Interfaces;

public interface IAuthenticatedChannel : IDisposable
{
    Task<TP3Message> ReadAsync(CancellationToken cancellationToken = default);
    Task WriteAsync(TP3Message message, CancellationToken cancellationToken = default);
}

public interface IClientAuthenticator
{
    Task<IAuthenticatedChannel> AuthenticateAsync(Stream stream, CancellationToken cancellationToken = default);
}
