using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Client;

public static class TP3ClientHelpers
{
    private static readonly SemaphoreSlim semaphoreSlim = new SemaphoreSlim(1, 1);

    public static async Task<TP3Message?> SendAndWaitOne(this ITP3Client ipcClient, TP3Message request, ITP3Logger? logger = null)
    {
        await semaphoreSlim.WaitAsync();
        try
        {
            return await SendAndWaitOneInternal(ipcClient, request, logger);
        }
        finally
        {
            semaphoreSlim.Release();
        }
    }

    private static async Task<TP3Message?> SendAndWaitOneInternal(ITP3Client ipcClient, TP3Message request, ITP3Logger? logger = null)
    {
        logger?.LogInformation("Sending request to IPC server: {Request}", request);
        await ipcClient.SendMessageAsync(request);
        var response = await ReceiveSingleResponseInternal(ipcClient, logger);

        return response;
    }


    
    public static async Task<TP3.Messages.TP3Message?> ReceiveSingleResponse(this ITP3Client ipcClient, ITP3Logger? logger = null)
    {
        await semaphoreSlim.WaitAsync();
        try
        {
            return await ReceiveSingleResponseInternal(ipcClient, logger);
        }
        finally
        {
            semaphoreSlim.Release();
        }
    }

    private static async Task<TP3.Messages.TP3Message?> ReceiveSingleResponseInternal(ITP3Client ipcClient, ITP3Logger? logger = null)
    {
        logger?.LogInformation("Listening for a single response from the IPC server...");
        await foreach (var response in ipcClient.ListenAsync())
        {
            return response;
        }

        return null;
    }

    public static Stream GetStream(this ITP3Client pipe, TP3Message openResponse, ITP3Logger? logger = null)
    {
        IEnumerable<TP3ReadResponse> data = pipe.SynchronousDataProvider(openResponse.Tag, openResponse.OpenResponse.Iounit, logger);
        TP3ReadResponseDataStream stream = new TP3ReadResponseDataStream(data);

        return stream;
    }

    public static IEnumerable<TP3StatPayload> ReadDirectory(this ITP3Client pipe, TP3Message openResponse, ITP3Logger? logger = null)
    {
        ulong offset = 0;
        while (true)
        {
            var request = new TP3Message
            {
                Tag = openResponse.Tag,
                ReadRequest = new TP3ReadRequest { Offset = offset, MaxBytes = openResponse.OpenResponse.Iounit }
            };
            var response = Task.Run(() => pipe.SendAndWaitOne(request, logger)).GetAwaiter().GetResult()
                ?? throw new IOException("TP3 did not return a directory response.");
            if (response.PayloadCase == TP3Message.PayloadOneofCase.Error)
                throw new IOException($"TP3 directory read failed: {response.Error.Message}");
            if (response.PayloadCase != TP3Message.PayloadOneofCase.ReadResponse)
                throw new IOException($"Unexpected TP3 directory response: {response.PayloadCase}.");
            if (response.ReadResponse.Data.IsEmpty)
                yield break;

            using var stream = new MemoryStream(response.ReadResponse.Data.ToByteArray());
            var entries = TP3StatPayloadExtensions.Deserilize(stream).ToArray();
            if (entries.Length == 0)
                throw new InvalidDataException("A directory response contained no entries.");
            foreach (var entry in entries)
                yield return entry;
            offset += (ulong)entries.Length;
        }
    }

    private static IEnumerable<TP3ReadResponse> SynchronousDataProvider(this ITP3Client ipcClient, string tag, uint maxBytes = 0, ITP3Logger? logger = null)
    {
        var offset = 0UL;
        while (true)
        {
            var readRequest = new TP3Message()
            {
                Tag = tag,
                ReadRequest = new TP3ReadRequest()
                {
                    Offset = offset,
                    MaxBytes = maxBytes
                }
            };

            var message = Task.Run(async () =>
            {
                logger?.LogInformation("Sending read request to IPC server: {Request}", readRequest);
                var message = await ipcClient.SendAndWaitOne(readRequest, logger).ConfigureAwait(false);
                return message;
            }).GetAwaiter().GetResult();

            if (message is null)
            {
                throw new InvalidOperationException("Received null response from IPC server.");
            }
            if (message.PayloadCase == TP3Message.PayloadOneofCase.Error)
            {
                logger?.LogError("Error received from TP3 server: {Error}", message.Error.Message);
                throw new InvalidOperationException($"Error received from TP3 server: {message.Error?.Message}");
            }

            var count = message.ReadResponse.Data.Count();

            if (count == 0)
            {
                break;
            }

            yield return message!.ReadResponse;
            if (maxBytes > 0 && count < maxBytes)
            {
                break;
            }
            offset += (ulong)count;
        }
        yield break;
    }
}