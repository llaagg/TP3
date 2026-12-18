using System.Text.Json;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Service.DataBase;

public sealed class DataBaseService : BaseDirectoryNode, IService
{
    public DataBaseService(string? directory = null) : base("database")
    {
        var storage = new DatabaseStorage(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TP3", "databases"));
        var control = new BaseDirectoryNode("control");
        foreach (var name in new[] { "list-databases", "create-database", "list-tables", "describe-table",
                     "create-table", "drop-table", "insert", "select", "update", "delete" })
        {
            control.AddChild(new DatabaseCommand(name, storage));
        }

        this.Meta(MetaField.Description, "SQLite databases, table metadata and row operations.");
        this.AddMetaNodes(control);
        AddChild(control);
    }

    public Task Init(IAgent me) => Task.CompletedTask;
    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    private sealed class DatabaseCommand(string name, DatabaseStorage storage) : BaseControlCommand
    {
        public override string Name => name;

        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var request = await JsonDocument.ParseAsync(input);
            var result = storage.Execute(name, request.RootElement);
            var typeInfo = DatabaseJsonContext.Default.GetTypeInfo(result.GetType())
                ?? throw new InvalidOperationException("Unsupported database response type.");
            await JsonSerializer.SerializeAsync(output, result, typeInfo);
        }
    }
}
