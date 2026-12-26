using TP3.Messages;
using TP3.Interfaces;

namespace TP3.Service.Pgp;

public sealed class SignedPeerChannel(Stream stream, SignedPeerSession session) : IAuthenticatedChannel
{
    private readonly Stream stream = stream ?? throw new ArgumentNullException(nameof(stream));
    private readonly SignedPeerSession session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly SemaphoreSlim readGate = new(1, 1);
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private int closed;

    public async Task<TP3Message> ReadAsync(CancellationToken cancellationToken = default)
    {
        await readGate.WaitAsync(cancellationToken);
        var success = false;
        try
        {
            EnsureOpen();
            var payload = await PeerHandshake.ReadPacket(stream, cancellationToken);
            var message = session.Verify(payload);
            success = true;
            return message;
        }
        finally
        {
            try
            {
                if (!success)
                    Dispose();
            }
            finally
            {
                readGate.Release();
            }
        }
    }

    public async Task WriteAsync(TP3Message message, CancellationToken cancellationToken = default)
    {
        await writeGate.WaitAsync(cancellationToken);
        var success = false;
        try
        {
            EnsureOpen();
            var payload = session.Sign(message);
            await PeerHandshake.WritePacket(stream, payload, cancellationToken);
            success = true;
        }
        finally
        {
            try
            {
                if (!success)
                    Dispose();
            }
            finally
            {
                writeGate.Release();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) == 0)
            stream.Dispose();
    }

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(Volatile.Read(ref closed) != 0, this);
}
