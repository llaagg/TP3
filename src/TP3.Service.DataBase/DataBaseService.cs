using System.Text.Json;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;

namespace TP3.Service.DataBase;

public sealed class DataBaseService : BaseDirectoryNode, IService
{
    public DataBaseService(string? directory = null) : base("database")
    {
        var storage = new DatabaseStorage(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TP3", "databases"));
        var control = new BaseDirectoryNode("control");
        control.Meta(MetaField.Description, "SQLite database commands. Write the request, then read the JSON response to execute.");
        foreach (var (name, description) in new (string, string)[]
        {
            ("list-databases", "List databases. Input: empty text. Output: JSON {\"databases\":[\"name\"]}."),
            ("create-database", "Create a database. Input: database name as text, for example databaseName. Output: JSON {\"created\":true}."),
            ("list-tables", "List tables. Input: database name as text, for example databaseName. Output: JSON {\"tables\":[{\"name\":\"tableName\"}]}."),
            ("drop-table", "Drop a table. Input: text with database name and table name separated by whitespace, for example databaseName tableName. Output: JSON affected."),
            ("describe-table", "Describe a table. Input: JSON {\"database\":\"databaseName\",\"table\":\"tableName\"}. Output: JSON name, sql, columns, indexes and foreignKeys."),
            ("create-table", "Create a table. Input: JSON {\"database\":\"databaseName\",\"table\":\"tableName\",\"columns\":[{\"name\":\"id\",\"type\":\"INTEGER\",\"primaryKey\":true}]}. Column types: INTEGER, REAL, TEXT, BLOB, NUMERIC; optional booleans: primaryKey, notNull. Output: JSON affected."),
            ("insert", "Insert a row. Input: JSON {\"database\":\"databaseName\",\"table\":\"tableName\",\"values\":{\"id\":1}}. Output: JSON affected and lastInsertRowId."),
            ("select", "Select rows. Input: JSON {\"database\":\"databaseName\",\"table\":\"tableName\",\"where\":{\"id\":1}}. Optional where, orderBy, limit (1-10000, default 100), offset (default 0). Output: JSON rows."),
            ("update-where", "Update rows. Input: JSON {\"database\":\"databaseName\",\"table\":\"tableName\",\"values\":{\"name\":\"Ada\"},\"where\":{\"id\":1}}. A non-empty where is required. Output: JSON affected."),
            ("delete-where", "Delete rows. Input: JSON {\"database\":\"databaseName\",\"table\":\"tableName\",\"where\":{\"id\":1}}. A non-empty where is required. Output: JSON affected.")
        })
        {
            var command = new DatabaseCommand(name, storage).Meta(MetaField.Description, description);
            if (Samples.TryGetValue(name, out var sample))
            {
                command.Meta(MetaField.Arguments, sample.Arguments).Meta(MetaField.SampleOutput, sample.Output);
            }
            control.AddChild(command);
        }

        this.Meta(MetaField.Description, "SQLite databases, table metadata and row operations. Use control/meta-get to inspect command descriptions.");
        var crud = new DatabaseCrud(storage);
        control.AddCrudNodes(crud);
        this.AddMetaNodes(control);
        AddChild(new DatabaseNodes(crud).Create());
        AddChild(control);
    }

    private const string Target = "{\"database\":\"databaseName\",\"table\":\"tableName\"";
    private const string Affected = "{\"affected\":1}";

    private static readonly Dictionary<string, (string Arguments, string Output)> Samples = new()
    {
        ["list-databases"] = ("(none)", "{\"databases\":[\"databaseName\"]}"),
        ["create-database"] = ("databaseName", "{\"created\":true}"),
        ["list-tables"] = ("databaseName", "{\"tables\":[{\"name\":\"tableName\"}]}"),
        ["drop-table"] = ("databaseName tableName", Affected),
        ["describe-table"] = (Target + "}", "{\"name\":\"tableName\",\"sql\":\"...\",\"columns\":[],\"indexes\":[],\"foreignKeys\":[]}"),
        ["create-table"] = (Target + ",\n\"columns\":[{\"name\":\"id\",\"type\":\"INTEGER\",\"primaryKey\":true}]}", Affected),
        ["insert"] = (Target + ",\n\"values\":{\"id\":1}}", "{\"affected\":1,\"lastInsertRowId\":1}"),
        ["select"] = (Target + ",\n\"where\":{\"id\":1}}", "{\"rows\":[{\"id\":1}]}"),
        ["update-where"] = (Target + ",\n\"values\":{\"name\":\"Ada\"},\"where\":{\"id\":1}}", Affected),
        ["delete-where"] = (Target + ",\n\"where\":{\"id\":1}}", Affected),
    };

    public Task Init(IAgent me) => Task.CompletedTask;
    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    private sealed class DatabaseCommand(string name, DatabaseStorage storage) : BaseControlCommand
    {
        public override string Name => name;

        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            object result;
            if (name is "list-databases" or "create-database" or "list-tables" or "drop-table")
            {
                using var reader = new StreamReader(input, leaveOpen: true);
                var payload = await reader.ReadToEndAsync();
                result = storage.ExecuteText(name, payload);
            }
            else
            {
                using var request = await JsonDocument.ParseAsync(input);
                result = storage.Execute(name.EndsWith("-where") ? name[..^"-where".Length] : name, request.RootElement);
            }
            var typeInfo = DatabaseJsonContext.Default.GetTypeInfo(result.GetType())
                ?? throw new InvalidOperationException("Unsupported database response type.");
            await JsonSerializer.SerializeAsync(output, result, typeInfo);
        }
    }
}
