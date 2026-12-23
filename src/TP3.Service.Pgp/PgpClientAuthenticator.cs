using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Service.Pgp;

public sealed class PgpClientAuthenticator(string identityDirectory, string serverFingerprint) : IClientAuthenticator
{
    public static string IdentityDirectoryFromEnvironment()
    {
        var directory = Environment.GetEnvironmentVariable("TP3_IDENTITY_DIR");
        if (string.IsNullOrWhiteSpace(directory))
            directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TP3", "client");
        return directory;
    }

    public static IClientAuthenticator FromEnvironment() => new EnvironmentAuthenticator();

    public async Task<IAuthenticatedChannel> AuthenticateAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var identity = new PgpService(identityDirectory);
        var success = false;
        try
        {
            await identity.EnsureInitializedAsync();
            var result = await PeerHandshake.ConnectAsync(stream, identity, identity.PublicKey, serverFingerprint, cancellationToken);
            if (result.Session is null)
                throw new UnauthorizedAccessException(
                    $"Peer is not approved. Add fingerprint {PeerApprovalRegistry.GetFingerprint(identity.PublicKey)} to the server's peers.conf and restart.");
            var channel = new OwnedChannel(new SignedPeerChannel(stream, result.Session), identity);
            success = true;
            return channel;
        }
        finally
        {
            if (!success)
                identity.Dispose();
        }
    }

    private sealed class OwnedChannel(SignedPeerChannel channel, PgpService identity) : IAuthenticatedChannel
    {
        public Task<TP3Message> ReadAsync(CancellationToken cancellationToken = default) => channel.ReadAsync(cancellationToken);
        public Task WriteAsync(TP3Message message, CancellationToken cancellationToken = default) => channel.WriteAsync(message, cancellationToken);
        public void Dispose()
        {
            try { channel.Dispose(); }
            finally { identity.Dispose(); }
        }
    }

    private sealed class EnvironmentAuthenticator : IClientAuthenticator
    {
        public Task<IAuthenticatedChannel> AuthenticateAsync(Stream stream, CancellationToken cancellationToken = default)
        {
            var fingerprint = Environment.GetEnvironmentVariable("TP3_SERVER_FINGERPRINT");
            if (string.IsNullOrWhiteSpace(fingerprint))
                throw new InvalidOperationException("Set TP3_SERVER_FINGERPRINT to the verified server public-key fingerprint.");
            return new PgpClientAuthenticator(IdentityDirectoryFromEnvironment(), fingerprint)
                .AuthenticateAsync(stream, cancellationToken);
        }
    }
}
