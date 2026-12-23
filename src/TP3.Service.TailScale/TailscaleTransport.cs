using Lyrascale;
using System.Net;
using System.Net.Sockets;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Agent.Logic.Agent;
using TP3.Service.Pgp;

namespace TP3.Service.TailScale;

internal class TailscaleTransport : INetworkTransport
{
    private readonly ITP3Logger logger;
    private readonly int port;
    private readonly bool localhost;
    private readonly PgpService? identity;
    private readonly CancellationTokenSource cancellation = new();
    private ITP3Transport? transport;
    private int started;
    private Task? runTask;

    public TailscaleTransport(ITP3Logger logger, int port, bool localhost = false, PgpService? identity = null)
    {
        this.logger = logger;
        this.port = port;
        this.localhost = localhost;
        this.identity = identity;
    }

    internal IPEndPoint? LocalEndpoint { get; private set; }
    internal bool LocalhostEnabled => localhost;
    internal int Port => port;

    public Task Init(ITP3Transport transport)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        return Task.CompletedTask;
    }

    public Task Start()
    {
        if (transport == null)
        {
            throw new InvalidOperationException("Transport is not initialized. Call Init() before Start().");
        }
        if (localhost)
            throw new InvalidOperationException("The localhost TP3 listener is disabled.");
        if (identity is null)
            throw new InvalidOperationException("A PGP identity is required for Tailscale access.");
        _ = identity.PublicKey;

        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            throw new InvalidOperationException("Tailscale transport has already been started.");
        }

        runTask = Task.Run(RunAsync);
        return Task.CompletedTask;
    }

    private async Task RunAsync()
    {
        try
        {
            var tailscaleTask = RunTailscaleAsync(cancellation.Token);
            if (!localhost)
            {
                await tailscaleTask;
                return;
            }

            var localTask = RunLocalAsync(cancellation.Token);
            try
            {
                await await Task.WhenAny(tailscaleTask, localTask);
            }
            finally
            {
                cancellation.Cancel();
                await Task.WhenAll(tailscaleTask, localTask);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tailscale transport failed.");
        }
    }

    private async Task RunTailscaleAsync(CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            //linux.. windows...
            string os = Environment.OSVersion.Platform.ToString();
            string hostname = Environment.MachineName;
            var tailscaleHostname = $"tp3-{hostname}".ToLowerInvariant();
            await using var server = new TailscaleServer(new TailscaleServerOptions
            {
                Hostname = tailscaleHostname,
                Log = message => logger.LogDebug("Tailscale: {Message}", message)
            });
            await server.UpAsync(token).ConfigureAwait(false);
            using var listener = server.Listen(port);
            logger.LogInformation("Tailscale listener started on port {Port}", listener.Port);

            while (!token.IsCancellationRequested)
            {
                var connection = await listener.AcceptAsync(token).ConfigureAwait(false);
                _ = HandleAcceptedClientAsync(connection);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger.LogInformation("Tailscale listener stopped.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tailscale listener failed.");
            throw;
        }
    }

    internal Task RunLocalAsync(CancellationToken token) =>
        throw new InvalidOperationException("The localhost TP3 listener is disabled.");

    private async Task HandleAcceptedClientAsync(Stream stream)
    {
        try
        {
            await HandleClientAsync(stream).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tailscale authentication or session failed.");
        }
    }

    internal async Task HandleClientAsync(Stream stream)
    {
        var token = cancellation.Token;
        await using (stream.ConfigureAwait(false))
        {
            var pgp = identity ?? throw new InvalidOperationException("A PGP identity is required.");
            using var connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var authentication = await PeerHandshake.AcceptAsync(stream, pgp, pgp.PublicKey,
                pgp.PeerApprovals, connectionCancellation.Token).ConfigureAwait(false);
            if (authentication.Session is null || authentication.GrantId is null || authentication.Template is null)
                return;
            using var channel = new SignedPeerChannel(stream, authentication.Session);
            var root = authentication.Template switch
            {
                PeerTemplate.Min => RestrictedNamespace.CreateMin(),
                PeerTemplate.ReadOnly => RestrictedNamespace.CreateReadOnly(pgp.PublicKey),
                _ => throw new InvalidDataException("Unsupported peer template.")
            };
            var session = new TailscaleSession(channel, transport!, this, root, pgp.PeerApprovals,
                authentication.Fingerprint, authentication.GrantId.Value, authentication.Template.Value);
            var registered = false;
            Task? monitor = null;
            try
            {
                transport!.NewUserNetworkConnection(session);
                registered = true;
                monitor = MonitorAccessAsync(session, connectionCancellation, channel);
                while (!connectionCancellation.IsCancellationRequested)
                {
                    var message = await channel.ReadAsync(connectionCancellation.Token).ConfigureAwait(false);
                    if (!session.IsAccessAllowed)
                        break;
                    await transport.Route(session, message).ConfigureAwait(false);
                }
            }
            catch (EndOfStreamException)
            {
                // The peer closed the connection.
            }
            catch (OperationCanceledException) when (connectionCancellation.IsCancellationRequested)
            {
            }
            catch (IOException ex) when (token.IsCancellationRequested)
            {
                logger.LogDebug("Tailscale connection closed during shutdown: {Message}", ex.Message);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Tailscale connection closed unexpectedly.");
            }
            catch (InvalidDataException ex)
            {
                logger.LogWarning(ex, "Invalid TP3 packet received from Tailscale client.");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Tailscale client handler failed.");
            }
            finally
            {
                connectionCancellation.Cancel();
                if (monitor is not null)
                    await monitor.ConfigureAwait(false);
                if (registered)
                    transport!.CloseConnection(session);
            }
        }
    }

    private async Task MonitorAccessAsync(TailscaleSession session, CancellationTokenSource cancellationSource,
        SignedPeerChannel channel)
    {
        try
        {
            while (!cancellationSource.IsCancellationRequested)
            {
                if (!session.IsAccessAllowed)
                {
                    cancellationSource.Cancel();
                    channel.Dispose();
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationSource.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationSource.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unable to verify peer approval; closing connection.");
            cancellationSource.Cancel();
            channel.Dispose();
        }
    }

    public async Task Send(INetworkPipe session, TP3Message message)
    {
        if (session is not TailscaleSession tailscaleSession || tailscaleSession.Transport != this)
        {
            throw new InvalidOperationException("Invalid session type for Tailscale transport.");
        }

        if (!tailscaleSession.IsAccessAllowed)
            throw new UnauthorizedAccessException("Peer access has been revoked.");
        await tailscaleSession.Channel.WriteAsync(message, cancellation.Token).ConfigureAwait(false);
    }

    public void Stop()
    {
        cancellation.Cancel();
    }

    internal Task WaitForStopAsync() => runTask ?? Task.CompletedTask;

    public void Dispose()
    {
        Stop();
    }

    private sealed class TailscaleSession : IRestrictedPeerPipe
    {
        private readonly PeerApprovalRegistry registry;
        private readonly string fingerprint;
        private readonly Guid grantId;
        private readonly PeerTemplate template;

        public TailscaleSession(SignedPeerChannel channel, ITP3Transport transport, INetworkTransport networkTransport,
            INode root, PeerApprovalRegistry registry, string fingerprint, Guid grantId, PeerTemplate template)
        {
            Channel = channel;
            TP3Transport = transport;
            Transport = networkTransport;
            RestrictedRoot = root;
            this.registry = registry;
            this.fingerprint = fingerprint;
            this.grantId = grantId;
            this.template = template;
        }

        public SignedPeerChannel Channel { get; }
        public INode RestrictedRoot { get; }
        public bool IsAccessAllowed => registry.List().Any(peer => peer.Fingerprint == fingerprint &&
            peer.Status == PeerApprovalStatus.Approved && peer.GrantId == grantId && peer.Template == template);
        public INetworkTransport Transport { get; }
        public ITP3Transport TP3Transport { get; }
        public string AgentID { get; } = Guid.NewGuid().ToString("N");
    }
}
