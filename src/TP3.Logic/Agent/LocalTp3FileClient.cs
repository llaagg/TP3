using Google.Protobuf;
using TP3.Agent.Logic.Host;
using TP3.Agent.Logic.Transport;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Crud;

namespace TP3.Agent.Logic.Agent;

internal interface IInProcessPipe { }
internal interface ISharedNamespacePipe : IInProcessPipe { }

internal sealed class LocalTp3FileClient(IAgent agent, ITP3Logger? logger) : ITp3FileClient
{
    private const uint ChunkSize = 16 * 1024;

    public Task<byte[]> ReadAllBytesAsync(string path) =>
        WithOpenFile(path, NodeType.File, async (session, tag, iounit) => await ReadAll(session, tag, iounit));

    public Task WriteBytesAsync(string path, byte[] data) =>
        WithOpenFile(path, NodeType.File, async (session, tag, iounit) =>
        {
            ArgumentNullException.ThrowIfNull(data);
            await WriteAll(session, tag, iounit, data);
            return true;
        });

    public Task<byte[]> ExecuteAsync(string path, byte[] input) =>
        WithOpenFile(path, NodeType.Command, async (session, tag, iounit) =>
        {
            ArgumentNullException.ThrowIfNull(input);
            await WriteAll(session, tag, iounit, input);
            return await ReadAll(session, tag, iounit);
        });

    public Task<IReadOnlyList<Tp3DirectoryEntry>> ListDirectoryAsync(string path) =>
        WithOpenFile<IReadOnlyList<Tp3DirectoryEntry>>(path, NodeType.Directory, async (session, tag, iounit) =>
        {
            var entries = new List<Tp3DirectoryEntry>();
            ulong offset = 0;
            while (true)
            {
                var response = await session.Send(new TP3Message
                {
                    Tag = tag,
                    ReadRequest = new TP3ReadRequest { Offset = offset, MaxBytes = GetChunkSize(iounit) }
                }, TP3Message.PayloadOneofCase.ReadResponse);
                var bytes = response.ReadResponse.Data.ToByteArray();
                if (bytes.Length == 0)
                    return entries;
                using var stream = new MemoryStream(bytes);
                var batch = TP3StatPayloadExtensions.Deserilize(stream).ToArray();
                if (batch.Length == 0)
                    throw new InvalidDataException("A directory response contained no entries.");
                entries.AddRange(batch.Select(entry => new Tp3DirectoryEntry(entry.Name, entry.Info.NodeType)));
                offset += (ulong)batch.Length;
            }
        });

    private async Task<T> WithOpenFile<T>(string path, NodeType expectedType, Func<LocalSession, string, uint, Task<T>> action)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith('/'))
            throw new ArgumentException("TP3 paths must be absolute.", nameof(path));
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        _ = TP3Path.Join(segments);
        using var session = await LocalSession.Create(agent, logger);
        var tag = Guid.NewGuid().ToString("N");
        await session.Send(new TP3Message { Tag = tag, AttachRequest = new TP3AttachRequest() },
            TP3Message.PayloadOneofCase.AttachResponse);
        try
        {
            var walk = new TP3WalkRequest();
            walk.Path.Add(segments);
            var walked = await session.Send(new TP3Message { Tag = tag, WalkRequest = walk },
                TP3Message.PayloadOneofCase.WalkResponse);
            if (walked.WalkResponse.Infos.Count != segments.Length)
                throw new FileNotFoundException($"TP3 path not found: {path}", path);
            var opened = await session.Send(new TP3Message { Tag = tag, OpenRequest = new TP3OpenRequest() },
                TP3Message.PayloadOneofCase.OpenResponse);
            if (opened.OpenResponse.Info.NodeType != expectedType)
                throw new InvalidOperationException($"TP3 path '{path}' is not a {expectedType}.");
            return await action(session, tag, opened.OpenResponse.Iounit);
        }
        finally
        {
            await session.Send(new TP3Message { Tag = tag, ClunkRequest = new TP3ClunkRequest() },
                TP3Message.PayloadOneofCase.ClunkResponse);
        }
    }

    private static async Task<byte[]> ReadAll(LocalSession session, string tag, uint iounit)
    {
        using var output = new MemoryStream();
        ulong offset = 0;
        while (true)
        {
            var response = await session.Send(new TP3Message
            {
                Tag = tag,
                ReadRequest = new TP3ReadRequest { Offset = offset, MaxBytes = GetChunkSize(iounit) }
            }, TP3Message.PayloadOneofCase.ReadResponse);
            var data = response.ReadResponse.Data;
            if (data.IsEmpty)
                return output.ToArray();
            data.WriteTo(output);
            offset += (ulong)data.Length;
        }
    }

    private static async Task WriteAll(LocalSession session, string tag, uint iounit, byte[] data)
    {
        var chunkSize = (int)GetChunkSize(iounit);
        var offset = 0;
        do
        {
            var size = Math.Min(chunkSize, data.Length - offset);
            var response = await session.Send(new TP3Message
            {
                Tag = tag,
                WriteRequest = new TP3WriteRequest
                {
                    Offset = (ulong)offset,
                    Data = ByteString.CopyFrom(data, offset, size)
                }
            }, TP3Message.PayloadOneofCase.WriteResponse);
            var written = response.WriteResponse.Count;
            if (written > (ulong)size || (written == 0 && size != 0))
                throw new IOException("TP3 write returned an invalid byte count.");
            offset += (int)written;
        } while (offset < data.Length);
    }

    private static uint GetChunkSize(uint iounit) => Math.Min(iounit == 0 ? ChunkSize : iounit, ChunkSize);

    internal sealed class LocalSession : INetworkTransport, INetworkPipe, ISharedNamespacePipe, IDisposable
    {
        private readonly IAgent agent;
        private readonly NetworkManager manager;
        private TP3Message? response;

        private LocalSession(IAgent agent, ITP3Logger? logger)
        {
            this.agent = agent;
            manager = new NetworkManager(new Router(agent, logger), logger);
        }

        public INetworkTransport Transport => this;
        public ITP3Transport TP3Transport { get; private set; } = null!;
        public string AgentID { get; } = Guid.NewGuid().ToString("N");

        public static async Task<LocalSession> Create(IAgent agent, ITP3Logger? logger)
        {
            var session = new LocalSession(agent, logger);
            session.TP3Transport = await session.manager.AddTransport(session);
            session.TP3Transport.NewUserNetworkConnection(session);
            return session;
        }

        public async Task<TP3Message> Send(TP3Message request, TP3Message.PayloadOneofCase expected)
        {
            var result = await Send(request);
            if (result.PayloadCase == TP3Message.PayloadOneofCase.Error)
                throw new IOException($"TP3 error: {result.Error.Message} {string.Join(" ", result.Error.Args)}");
            if (result.Tag != request.Tag || result.PayloadCase != expected)
                throw new IOException($"Unexpected TP3 response: {result.PayloadCase}.");
            return result;
        }

        public async Task<TP3Message> Send(TP3Message request)
        {
            response = null;
            await agent.Handle(this, request);
            return response ?? throw new IOException("TP3 did not return a response.");
        }

        Task INetworkTransport.Send(INetworkPipe session, TP3Message message)
        {
            response = message;
            return Task.CompletedTask;
        }

        public Task Init(ITP3Transport transport) => Task.CompletedTask;
        public Task Start() => Task.CompletedTask;
        public void Stop() { }
        public void Dispose()
        {
            try { TP3Transport.CloseConnection(this); }
            finally { manager.Dispose(); }
        }
    }
}
