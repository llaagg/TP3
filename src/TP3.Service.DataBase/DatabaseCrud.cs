using System.Text.Json;
using TP3.Protocol.Crud;

namespace TP3.Service.DataBase;

/// <summary>
/// CRUD ids: [] = databases, [databaseName] = database, [databaseName, tableName] = table,
/// [databaseName, tableName, key] = row identified by its single-column primary key.
/// </summary>
internal sealed class DatabaseCrud(DatabaseStorage storage) : ICrudHandler
{
    public CrudDoc Describe(CrudOperation operation) => operation switch
    {
        CrudOperation.Create => new("Create a database, table or row. Id: databaseName, databaseName/tableName or databaseName/tableName/key. " +
            "Body: none for a database; {\"columns\":[{\"name\":\"id\",\"type\":\"INTEGER\",\"primaryKey\":true}]} for a table; the row values object for a row.",
            "databaseName/tableName/key\n{\"columnName\":\"value\"}", "{\"affected\":1,\"lastInsertRowId\":1}"),
        CrudOperation.Read => new("Read a node. Id: empty (databases), databaseName (tables), databaseName/tableName (table definition) or databaseName/tableName/key (row).",
            "databaseName/tableName/key", "{\"rows\":[{\"id\":1}]}"),
        CrudOperation.Update => new("Update a row. Id: databaseName/tableName/key. Body: the values object to change.",
            "databaseName/tableName/key\n{\"columnName\":\"value\"}", "{\"affected\":1}"),
        CrudOperation.Delete => new("Delete a table (databaseName/tableName) or a row (databaseName/tableName/key).",
            "databaseName/tableName/key", "{\"affected\":1}"),
        _ => new("Search. Id: empty (databases), databaseName (tables) or databaseName/tableName (rows). " +
            "Body for rows: optional {\"where\":{\"columnName\":\"value\"},\"orderBy\":\"columnName\",\"limit\":100,\"offset\":0}.",
            "databaseName/tableName\n{\"where\":{\"columnName\":\"value\"}}", "{\"rows\":[{\"id\":1}]}")
    };

    public async Task<string> Execute(CrudOperation operation, string[] id, string body)
    {
        await Task.CompletedTask;
        object result = operation switch
        {
            CrudOperation.Create => Create(id, body),
            CrudOperation.Read => Read(id),
            CrudOperation.Update => Update(id, body),
            CrudOperation.Delete => Delete(id),
            _ => Search(id, body)
        };
        var typeInfo = DatabaseJsonContext.Default.GetTypeInfo(result.GetType())
            ?? throw new InvalidOperationException("Unsupported database response type.");
        return JsonSerializer.Serialize(result, typeInfo);
    }

    private object Create(string[] id, string body)
    {
        switch (id.Length)
        {
            case 1:
                return storage.ExecuteText("create-database", id[0]);
            case 2:
                return storage.Execute("create-table", Request(id, w => CopyProperty(w, Parse(body), "columns")));
            case 3:
                var key = PrimaryKey(id);
                var values = Parse(body);
                return storage.Execute("insert", Request(id, w =>
                {
                    w.WriteStartObject("values");
                    foreach (var p in values.EnumerateObject().Where(p => !p.NameEquals(key.Column)))
                    {
                        p.WriteTo(w);
                    }
                    w.WritePropertyName(key.Column);
                    WriteKey(w, key.Value);
                    w.WriteEndObject();
                }));
            default:
                throw Unsupported("create");
        }
    }

    private object Read(string[] id) => id.Length switch
    {
        0 => storage.ExecuteText("list-databases", ""),
        1 => storage.ExecuteText("list-tables", id[0]),
        2 => storage.Execute("describe-table", Request(id)),
        3 => RowSelect(id),
        _ => throw Unsupported("read")
    };

    private object Update(string[] id, string body)
    {
        if (id.Length != 3) throw Unsupported("update");
        var key = PrimaryKey(id);
        var values = Parse(body);
        return storage.Execute("update", Request(id, w =>
        {
            w.WritePropertyName("values");
            values.WriteTo(w);
            WriteWhere(w, key);
        }));
    }

    private object Delete(string[] id) => id.Length switch
    {
        2 => storage.ExecuteText("drop-table", id[0] + " " + id[1]),
        3 => storage.Execute("delete", Request(id, w => WriteWhere(w, PrimaryKey(id)))),
        _ => throw Unsupported("delete")
    };

    private object Search(string[] id, string body) => id.Length switch
    {
        0 => storage.ExecuteText("list-databases", ""),
        1 => storage.ExecuteText("list-tables", id[0]),
        2 => storage.Execute("select", Request(id, w =>
        {
            if (string.IsNullOrWhiteSpace(body)) return;
            foreach (var p in Parse(body).EnumerateObject())
            {
                p.WriteTo(w);
            }
        })),
        _ => throw Unsupported("search")
    };

    private object RowSelect(string[] id) =>
        storage.Execute("select", Request(id, w => WriteWhere(w, PrimaryKey(id))));

    private (string Column, string Value) PrimaryKey(string[] id)
    {
        var description = storage.Execute("describe-table", Request(id.Take(2).ToArray()));
        var columns = ((TableDescriptionResult)description).Columns
            .Where(c => Convert.ToInt64(c["pk"]) > 0).Select(c => (string)c["name"]!).ToArray();
        if (columns.Length != 1)
            throw new ArgumentException("Row ids require a table with a single-column primary key.");
        return (columns[0], id[2]);
    }

    private static void WriteWhere(Utf8JsonWriter w, (string Column, string Value) key)
    {
        w.WriteStartObject("where");
        w.WritePropertyName(key.Column);
        WriteKey(w, key.Value);
        w.WriteEndObject();
    }

    private static void WriteKey(Utf8JsonWriter w, string value)
    {
        if (long.TryParse(value, out var number)) w.WriteNumberValue(number);
        else w.WriteStringValue(value);
    }

    private static void CopyProperty(Utf8JsonWriter w, JsonElement source, string name)
    {
        if (source.TryGetProperty(name, out var value))
        {
            w.WritePropertyName(name);
            value.WriteTo(w);
        }
    }

    private static JsonElement Parse(string body)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return document.RootElement.Clone();
    }

    private static JsonElement Request(string[] id, Action<Utf8JsonWriter>? extra = null)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("database", id[0]);
            w.WriteString("table", id[1]);
            extra?.Invoke(w);
            w.WriteEndObject();
        }
        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static ArgumentException Unsupported(string operation) =>
        new($"Unsupported id for {operation}. Use a path like databaseName/tableName/key.");
}
