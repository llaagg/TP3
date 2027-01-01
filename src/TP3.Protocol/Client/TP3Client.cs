using System.Net.Sockets;
using System.Text;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;

namespace TP3.Protocol.Client;

public class TP3Client : ITP3Client
{
    private int ipcPort = 5001;
    private readonly ITP3Logger? logger;
    private TcpClient? tcpClient;
    private IAuthenticatedChannel? channel;
    private readonly IClientAuthenticator? authenticator;
    private readonly Action<Socket> validateConnection;
    private readonly Action<Socket> bindConnection;
    private readonly Action<string> validateHost;
    private readonly int waitForServer;
    private readonly string host;

    public TP3Client(int ipcPort = 5000, ITP3Logger? logger=null, int waitForServer=0,
        string host = "127.0.0.1", IClientAuthenticator? authenticator = null)
        : this(ipcPort, logger, waitForServer, host, authenticator, TailscaleConnection.ValidateHost,
            TailscaleConnection.Bind, TailscaleConnection.Validate)
    {
    }

    internal TP3Client(int ipcPort, ITP3Logger? logger, int waitForServer,
        string host, IClientAuthenticator? authenticator, Action<string> validateHost,
        Action<Socket> bindConnection, Action<Socket> validateConnection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        this.ipcPort = ipcPort;
        this.logger = logger;
        this.waitForServer = waitForServer;
        this.host = host;
        this.authenticator = authenticator;
        this.validateHost = validateHost ?? throw new ArgumentNullException(nameof(validateHost));
        this.bindConnection = bindConnection ?? throw new ArgumentNullException(nameof(bindConnection));
        this.validateConnection = validateConnection ?? throw new ArgumentNullException(nameof(validateConnection));
    }

    public int IpcPort { get => ipcPort; set => ipcPort = value; }

    public async Task ConnectAsync()
    {
        if (authenticator is null)
            throw new InvalidOperationException("A TP3 client authenticator is required.");
        logger?.LogInformation("Connecting to TP3 server at {Host}:{Port}...", host, IpcPort);

        if (tcpClient?.Connected == true)
        {
            logger?.LogDebug("IPC client is already connected.");
            return;
        }

        tcpClient = new TcpClient();
        try
        {
            validateHost(host);
            bindConnection(tcpClient.Client);
            using var timeout = new CancellationTokenSource();
            if (waitForServer > 0)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(waitForServer));
            }
            try
            {
                await tcpClient.ConnectAsync(host, ipcPort, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out connecting to TP3 server at {host}:{ipcPort}.");
            }
            validateConnection(tcpClient.Client);
            channel = await authenticator.AuthenticateAsync(tcpClient.GetStream(), timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            tcpClient.Dispose();
            tcpClient = null;
            throw;
        }

        logger?.LogInformation("Connected to TP3 server at {Host}:{Port}.", host, ipcPort);
    }

    public async Task SendMessageAsync(TP3Message message)
    {
        EnsureConnected();

        logger?.LogInformation("Sending message to TP3 server: {PayloadCase}", message.PayloadCase);
        await channel!.WriteAsync(message).ConfigureAwait(false);
        
    }

    public Task DisconnectAsync()
    {
        logger?.LogInformation("Disconnecting from IPC server on port {IpcPort}...", ipcPort);

        channel?.Dispose();
        channel = null;

        tcpClient?.Close();
        tcpClient?.Dispose();
        tcpClient = null;

        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<TP3Message> ListenAsync()
    {
        EnsureConnected();

        logger?.LogInformation("Listening for responses from IPC server...");

        while (tcpClient?.Connected == true)
        {
            TP3Message response;
            try
            {
                response = await channel!.ReadAsync().ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                logger?.LogInformation("IPC server closed the connection.");
                break;
            }
            catch (IOException ex)
            {
                logger?.LogWarning(ex, "IPC stream closed unexpectedly.");
                break;
            }

            logger?.LogInformation("Received response from IPC server: {PayloadCase}", response.PayloadCase);
            yield return response;
        }
    }

    private void EnsureConnected()
    {
        if (tcpClient?.Connected != true || channel is null)
        {
            throw new InvalidOperationException("IPC client is not connected.");
        }
    }

}