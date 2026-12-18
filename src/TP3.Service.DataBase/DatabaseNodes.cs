using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Service.DataBase;

/// <summary>View of the databases: state/databaseName/tableName/key, where a row file holds 'column=value' lines and is saved by writing such lines to it.</summary>
internal sealed class DatabaseNodes
{
    private readonly DatabaseCrud crud;

    public DatabaseNodes(DatabaseCrud crud) => this.crud = crud;

    public INode Create() => new DynamicDirectory("state", () => Safe(crud.Databases).Select(Database))
        .Meta(MetaField.Description, "Databases, their tables and rows (by primary key). The first 1000 rows of each table are listed. Writing 'column=value' lines to a row file updates that row.")
        .Meta(MetaField.UTFSymbol, "🗄");

    private INode Database(string database) => new DynamicDirectory(database, () => Safe(() => crud.Tables(database)).Select(table => Table(database, table)));

    private INode Table(string database, string table) => new DynamicDirectory(table, () => Safe(() => crud.Keys(database, table))
        .Select(key => (INode)new RowFile(crud, database, table, key)));

    // Names containing a path separator cannot be addressed, so they are not listed.
    private static IEnumerable<string> Safe(Func<string[]> names)
    {
        try
        {
            return names().Where(name => name.Length > 0 && !name.Contains('/') && !name.Contains('\\'));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return [];
        }
    }

    private sealed class RowFile(DatabaseCrud crud, string database, string table, string key) : BaseNodeWithMeta
    {
        public override string Id { get; } = Guid.NewGuid().ToString()[..8];
        public override string Name => key;
        public override NodeType NodeType => NodeType.File;
        public override IEnumerable<INode>? Children => null;
        public override ulong Length => 0;

        public override Task<ITP3DataStream?> Get() =>
            Task.FromResult<ITP3DataStream?>(new RowStream(crud, database, table, key));
    }

    // Each write is a complete set of 'column=value' lines saved to the row; errors are reported on the write.
    private sealed class RowStream(DatabaseCrud crud, string database, string table, string key) : ITP3DataStream
    {
        public uint Iounit => 0;
        public ulong Position { get; private set; }

        public Task Open() => Task.CompletedTask;

        public Task<byte[]> Read(ulong offset, ulong maxCount)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(crud.ReadRow(database, table, key));
            if (offset >= (ulong)bytes.Length) return Task.FromResult(Array.Empty<byte>());
            var count = (int)Math.Min(maxCount == 0 ? (ulong)bytes.Length : maxCount, (ulong)bytes.Length - offset);
            return Task.FromResult(bytes.AsSpan((int)offset, count).ToArray());
        }

        public Task<ulong> Write(ulong offset, byte[] data)
        {
            if (offset != 0)
                throw new NotSupportedException("A row is saved with a single write at offset 0.");
            crud.UpdateRow(database, table, key, System.Text.Encoding.UTF8.GetString(data));
            Position = (ulong)data.Length;
            return Task.FromResult((ulong)data.Length);
        }

        public void Close()
        {
        }
    }

    private sealed class DynamicDirectory(string name, Func<IEnumerable<INode>> children) : BaseNodeWithMeta
    {
        public override string Id { get; } = Guid.NewGuid().ToString()[..8];
        public override string Name => name;
        public override NodeType NodeType => NodeType.Directory;
        public override IEnumerable<INode>? Children => children();
        public override ulong Length => 0;
        public override Task<ITP3DataStream?> Get() => Task.FromResult<ITP3DataStream?>(null);
    }
}
