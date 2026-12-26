using System.Net;
using System.Net.Sockets;
using TP3.Agent.Logic.Protocol;
using TP3.Messages;
using TP3.Protocol;
using TP3.Interfaces;
using TP3.Service.Pgp;

namespace TP3.Service.Remote;

internal sealed class RemoteTcpClient : IDisposable
{
    private readonly ITP3Logger? logger;
    private readonly TcpClient tcpClient;
    private readonly SemaphoreSlim sendLock = new(1, 1);
    private readonly string rootTag;
    private IAuthenticatedChannel? channel;
    private bool connected;

    public RemoteTcpClient(ITP3Logger? logger, string host, int port)
    {
        this.logger = logger;
        this.Host = host;
        this.Port = port;
        this.rootTag = $"remote-{Guid.NewGuid():N}"[..16];
        this.tcpClient = new TcpClient();
    }

    public string Host { get; }

    public int Port { get; }

    public async Task ConnectAsync()
    {
        if (connected)
        {
            return;
        }

        logger?.LogInformation("Connecting to remote server {Host}:{Port}...", Host, Port);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            TailscaleConnection.ValidateHost(Host);
            TailscaleConnection.Bind(tcpClient.Client);
            await tcpClient.ConnectAsync(Host, Port, timeout.Token).ConfigureAwait(false);
            TailscaleConnection.Validate(tcpClient.Client);
            channel = await PgpClientAuthenticator.FromEnvironment()
                .AuthenticateAsync(tcpClient.GetStream(), timeout.Token).ConfigureAwait(false);
            connected = true;
            await AttachAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"Connecting and attaching to {Host}:{Port} timed out after 10 seconds.");
        }
    }

    public string RootTag => rootTag;

    private async Task AttachAsync(CancellationToken cancellationToken)
    {
        var response = await SendAndWaitOneAsync(new TP3Message
        {
            Tag = rootTag,
            AttachRequest = new TP3AttachRequest()
        }, cancellationToken).ConfigureAwait(false);
        if (response.PayloadCase == TP3Message.PayloadOneofCase.Error)
            throw new InvalidOperationException(response.Error.Message);
        if (response.PayloadCase != TP3Message.PayloadOneofCase.AttachResponse)
            throw new InvalidOperationException("Remote server returned an unexpected attach response.");
    }

    public async Task<TP3Message> WalkAsync(string tag, string newTag, params string[] path)
    {
        var request = new TP3Message
        {
            Tag = tag,
            WalkRequest = new TP3WalkRequest
            {
                NewTag = newTag
            }
        };
        request.WalkRequest.Path.Add(path);

        return await SendAndWaitOneAsync(request).ConfigureAwait(false);
    }

    public async Task<TP3Message> OpenAsync(string tag)
    {
        return await SendAndWaitOneAsync(new TP3Message
        {
            Tag = tag,
            OpenRequest = new TP3OpenRequest()
        }).ConfigureAwait(false);
    }

    public async Task<TP3Message> ReadAsync(string tag, ulong offset, uint maxBytes)
    {
        return await SendAndWaitOneAsync(new TP3Message
        {
            Tag = tag,
            ReadRequest = new TP3ReadRequest
            {
                Offset = offset,
                MaxBytes = maxBytes
            }
        }).ConfigureAwait(false);
    }

    public async Task<TP3Message> WriteAsync(string tag, ulong offset, byte[] data)
    {
        return await SendAndWaitOneAsync(new TP3Message
        {
            Tag = tag,
            WriteRequest = new TP3WriteRequest
            {
                Offset = offset,
                Data = Google.Protobuf.ByteString.CopyFrom(data)
            }
        }).ConfigureAwait(false);
    }

    public async Task<TP3Message> ClunkAsync(string tag)
    {
        return await SendAndWaitOneAsync(new TP3Message
        {
            Tag = tag,
            ClunkRequest = new TP3ClunkRequest()
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TP3StatPayload>> ReadDirectoryAsync(string tag, uint maxBytes)
    {
        var offset = 0UL;
        var result = new List<TP3StatPayload>();

        while (true)
        {
            var response = await ReadAsync(tag, offset, maxBytes).ConfigureAwait(false);
            if (response.PayloadCase == TP3Message.PayloadOneofCase.Error)
            {
                throw new InvalidOperationException(response.Error?.Message ?? "Remote read failed.");
            }

            var bytes = response.ReadResponse.Data.ToByteArray();
            if (bytes.Length == 0)
            {
                break;
            }

            using var memory = new MemoryStream(bytes);
            result.AddRange(TP3StatPayloadExtensions.Deserilize(memory));

            if (bytes.Length < maxBytes)
            {
                break;
            }

            offset += (ulong)bytes.Length;
        }

        return result;
    }

    public string NewTag()
    {
        return $"remote-{Guid.NewGuid():N}"[..16];
    }

    private async Task<TP3Message> SendAndWaitOneAsync(TP3Message request, CancellationToken cancellationToken = default)
    {
        EnsureConnected();

        await sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await channel!.WriteAsync(request, cancellationToken).ConfigureAwait(false);

            while (true)
            {
                var response = await channel.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (response.Tag == request.Tag || response.Tag == request.WalkRequest?.NewTag)
                {
                    return response;
                }
            }
        }
        finally
        {
            sendLock.Release();
        }
    }

    private void EnsureConnected()
    {
        if (!connected || channel is null)
        {
            throw new InvalidOperationException("Remote TCP client is not connected.");
        }
    }

    public void Dispose()
    {
        channel?.Dispose();
        tcpClient.Dispose();
        sendLock.Dispose();
    }
}