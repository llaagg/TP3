using System.Net;
using System.Net.Sockets;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Service.Attached;

public class TcpServerTransport : INetworkTransport
{
    private readonly CancellationTokenSource cancellationTokenSource = new();
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly TcpListener listener;
    private readonly ITP3Logger? logger;
    private ITP3Transport transport = null!;
    private bool disposed;
    private bool initialized;
    private Task? acceptLoopTask;

    public TcpServerTransport(int port, ITP3Logger? logger = null)
    {
        this.logger = logger;
        listener = new TcpListener(IPAddress.Any, port);
    }

    public string Describe()
    {
        return $"TCP Server Transport on {listener.LocalEndpoint}";
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        cancellationTokenSource.Cancel();
        listener.Stop();
        cancellationTokenSource.Dispose();
        writeLock.Dispose();
    }

    public Task Start()
    {
        if (!initialized)
        {
            throw new InvalidOperationException("Transport is not initialized. Call Init() before Start().");
        }
        if (acceptLoopTask is not null || cancellationTokenSource.IsCancellationRequested)
        {
            throw new InvalidOperationException("Transport has already been started or stopped.");
        }

        listener.Start();
        logger?.LogInformation(
            "TCP server listener started on {Endpoint}; allowing loopback and Tailscale clients.",
            listener.LocalEndpoint);
        acceptLoopTask = AcceptLoopAsync(cancellationTokenSource.Token);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        cancellationTokenSource.Cancel();
        listener.Stop();
        logger?.LogInformation("TCP server listener stopped.");
    }

    internal Task WaitForStopAsync() => acceptLoopTask ?? Task.CompletedTask;

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                var remoteEndpoint = client.Client.RemoteEndPoint;
                if (remoteEndpoint is not IPEndPoint endpoint || !IsLocalOrTailscaleAddress(endpoint.Address))
                {
                    logger?.LogWarning(
                        "Rejected TCP client from {ClientEndpoint}; only loopback and Tailscale clients are allowed.",
                        remoteEndpoint?.ToString() ?? "unknown");
                    client.Dispose();
                    continue;
                }

                _ = Task.Run(() => HandleClientAsync(client, cancellationToken));
            }
        }
        catch (OperationCanceledException)
        {
            logger?.LogInformation("TCP server accept loop canceled.");
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "TCP server accept loop error.");
            Console.WriteLine($"TCP server accept loop error: {ex.Message}");
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        await using var networkStream = client.GetStream();

        var session = new TcpServerSession(client, networkStream, this.transport, this, Guid.NewGuid().ToString("N")[..8]);

        this.transport.NewUserNetworkConnection(session);

        try
        {
            logger?.LogInformation("TCP server client connected: {ClientEndpoint}", client.Client.RemoteEndPoint);
            await ReadLoopAsync(session, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger?.LogInformation("TCP server client handler canceled.");
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "TCP server client handler error.");
            Console.WriteLine($"TCP server client handler error: {ex.Message}");
        }
        finally
        {
            try { this.transport.CloseConnection(session); }
            finally { client.Close(); }
        }
    }

    private async Task ReadLoopAsync(TcpServerSession session, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && session.Client.Connected)
        {
            TP3Message message;
            try
            {
                message = await TP3Serializer.ReadMessageAsync(session.Stream, cancellationToken).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                break;
            }
            catch (IOException ex)
            {
                logger?.LogWarning(ex, "TCP server stream closed unexpectedly.");
                break;
            }
            catch (InvalidDataException ex)
            {
                logger?.LogWarning(ex, "Invalid TP3 packet received from TCP client.");
                break;
            }

            logger?.LogInformation("TCP server RX: {Message}", message);

            await transport.Route(session, message).ConfigureAwait(false);
        }
    }

    public async Task Send(INetworkPipe session, TP3Message message)
    {
        if (session is not TcpServerSession tcpSession)
        {
            throw new InvalidOperationException("Invalid session type for TCP server transport.");
        }

        var payload = TP3Serializer.SerializeBytes(message);
        await writeLock.WaitAsync(cancellationTokenSource.Token).ConfigureAwait(false);
        try
        {
            await tcpSession.Stream.WriteAsync(payload.AsMemory(0, payload.Length), cancellationTokenSource.Token).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    public Task Init(ITP3Transport tp3CommunicationHandler)
    {
        this.transport = tp3CommunicationHandler;
        this.initialized = true;
        return Task.CompletedTask;
    }

    internal static bool IsLocalOrTailscaleAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6
            && bytes[0] == 0xfd
            && bytes[1] == 0x7a
            && bytes[2] == 0x11
            && bytes[3] == 0x5c
            && bytes[4] == 0xa1
            && bytes[5] == 0xe0;
    }
}