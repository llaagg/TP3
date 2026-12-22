using Lyrascale;
using System.Net;
using System.Net.Sockets;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Service.TailScale;

internal class TailscaleTransport : INetworkTransport
{
    private readonly ITP3Logger logger;
    private readonly int port;
    private readonly bool localhost;
    private readonly CancellationTokenSource cancellation = new();
    private ITP3Transport? transport;
    private int started;
    private Task? runTask;

    public TailscaleTransport(ITP3Logger logger, int port, bool localhost = false)
    {
        this.logger = logger;
        this.port = port;
        this.localhost = localhost;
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
                _ = HandleClientAsync(connection);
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

    internal async Task RunLocalAsync(CancellationToken token)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        LocalEndpoint = (IPEndPoint)listener.LocalEndpoint;
        logger.LogInformation("Local TP3 listener started on {Endpoint}", LocalEndpoint);
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                _ = HandleLocalClientAsync(client);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger.LogInformation("Local TP3 listener stopped.");
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task HandleLocalClientAsync(TcpClient client)
    {
        using (client)
            await HandleClientAsync(client.GetStream()).ConfigureAwait(false);
    }

    internal async Task HandleClientAsync(Stream stream)
    {
        var token = cancellation.Token;
        await using (stream.ConfigureAwait(false))
        {
            var session = new TailscaleSession(stream, transport!, this);
            var registered = false;
            try
            {
                transport!.NewUserNetworkConnection(session);
                registered = true;
                while (!token.IsCancellationRequested)
                {
                    var message = await TP3Serializer.ReadMessageAsync(stream, token).ConfigureAwait(false);
                    await transport.Route(session, message).ConfigureAwait(false);
                }
            }
            catch (EndOfStreamException)
            {
                // The peer closed the connection.
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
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
                if (registered)
                    transport!.CloseConnection(session);
            }
        }
    }

    public async Task Send(INetworkPipe session, TP3Message message)
    {
        if (session is not TailscaleSession tailscaleSession || tailscaleSession.Transport != this)
        {
            throw new InvalidOperationException("Invalid session type for Tailscale transport.");
        }

        var payload = TP3Serializer.SerializeBytes(message);
        await tailscaleSession.WriteLock.WaitAsync(cancellation.Token).ConfigureAwait(false);
        try
        {
            await tailscaleSession.Stream.WriteAsync(payload, cancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            tailscaleSession.WriteLock.Release();
        }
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

    private sealed class TailscaleSession : INetworkPipe
    {
        public TailscaleSession(Stream stream, ITP3Transport transport, INetworkTransport networkTransport)
        {
            Stream = stream;
            TP3Transport = transport;
            Transport = networkTransport;
        }

        public Stream Stream { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public INetworkTransport Transport { get; }
        public ITP3Transport TP3Transport { get; }
        public string AgentID { get; } = Guid.NewGuid().ToString("N");
    }
}
