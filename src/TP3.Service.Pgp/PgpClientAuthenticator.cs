using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Service.Pgp;

public sealed class PgpClientAuthenticator : IClientAuthenticator
{
    private readonly string identityDirectory;
    private readonly Func<string, CancellationToken, Task<bool>> confirmServerFingerprint;

    public PgpClientAuthenticator(string identityDirectory, string serverFingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverFingerprint);
        this.identityDirectory = identityDirectory;
        confirmServerFingerprint = (fingerprint, _) =>
        {
            if (!fingerprint.Equals(serverFingerprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Server fingerprint does not match the pinned fingerprint.");
            return Task.FromResult(true);
        };
    }

    public PgpClientAuthenticator(string identityDirectory, Func<string, CancellationToken, Task<bool>> confirmServerFingerprint)
    {
        ArgumentNullException.ThrowIfNull(confirmServerFingerprint);
        this.identityDirectory = identityDirectory;
        this.confirmServerFingerprint = confirmServerFingerprint;
    }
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
            var result = await PeerHandshake.ConnectAsync(stream, identity, identity.PublicKey, confirmServerFingerprint, cancellationToken);
            if (result.Session is null)
                throw new UnauthorizedAccessException(
                    $"Peer is not approved. Ask the server administrator to review the request for fingerprint {PeerApprovalRegistry.GetFingerprint(identity.PublicKey)}.");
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
