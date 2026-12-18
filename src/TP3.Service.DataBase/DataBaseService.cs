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
        control.Meta(MetaField.Description, "SQLite database commands. Write the request, then read the JSON response to execute.");
        foreach (var (name, description) in new (string, string)[]
        {
            ("list-databases", "List databases. Input: empty text. Output: JSON {\"databases\":[\"name\"]}."),
            ("create-database", "Create a database. Input: database name as text, for example example. Output: JSON {\"created\":true}."),
            ("list-tables", "List tables. Input: database name as text, for example example. Output: JSON {\"tables\":[{\"name\":\"people\"}]}."),
            ("drop-table", "Drop a table. Input: text with database name and table name separated by whitespace, for example example people. Output: JSON affected."),
            ("describe-table-json", "Describe a table. Input: JSON {\"database\":\"example\",\"table\":\"people\"}. Output: JSON name, sql, columns, indexes and foreignKeys."),
            ("create-table-json", "Create a table. Input: JSON {\"database\":\"example\",\"table\":\"people\",\"columns\":[{\"name\":\"id\",\"type\":\"INTEGER\",\"primaryKey\":true}]}. Column types: INTEGER, REAL, TEXT, BLOB, NUMERIC; optional booleans: primaryKey, notNull. Output: JSON affected."),
            ("insert-json", "Insert a row. Input: JSON {\"database\":\"example\",\"table\":\"people\",\"values\":{\"id\":1}}. Output: JSON affected and lastInsertRowId."),
            ("select-json", "Select rows. Input: JSON {\"database\":\"example\",\"table\":\"people\",\"where\":{\"id\":1}}. Optional where, orderBy, limit (1-10000, default 100), offset (default 0). Output: JSON rows."),
            ("update-json", "Update rows. Input: JSON {\"database\":\"example\",\"table\":\"people\",\"values\":{\"name\":\"Ada\"},\"where\":{\"id\":1}}. A non-empty where is required. Output: JSON affected."),
            ("delete-json", "Delete rows. Input: JSON {\"database\":\"example\",\"table\":\"people\",\"where\":{\"id\":1}}. A non-empty where is required. Output: JSON affected.")
        })
        {
            control.AddChild(new DatabaseCommand(name, storage).Meta(MetaField.Description, description));
        }

        this.Meta(MetaField.Description, "SQLite databases, table metadata and row operations. Use control/meta-get to inspect command descriptions.");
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
                result = storage.Execute(name[..^"-json".Length], request.RootElement);
            }
            var typeInfo = DatabaseJsonContext.Default.GetTypeInfo(result.GetType())
                ?? throw new InvalidOperationException("Unsupported database response type.");
            await JsonSerializer.SerializeAsync(output, result, typeInfo);
        }
    }
}
