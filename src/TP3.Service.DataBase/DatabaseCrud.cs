using System.Globalization;
using System.Text;
using System.Text.Json;
using TP3.Protocol.Crud;

namespace TP3.Service.DataBase;

/// <summary>
/// Text-oriented CRUD on rows. Row id: databaseName/tableName/key, where key is the value of the table's
/// single-column primary key. Databases and tables are managed by the dedicated commands (create-database, create-table...).
/// Bodies and responses are plain lines: "column=value" for rows.
/// </summary>
internal sealed class DatabaseCrud(DatabaseStorage storage) : ICrudHandler
{
    private const string RowSample = "id=1\nname=Ada";
    private const string RowId = "databaseName/tableName/key";

    public CrudDoc Describe(CrudOperation operation) => operation switch
    {
        CrudOperation.Create => new(
            "Create a row.\n  id: databaseName/tableName/key (key is the primary key value of the new row)\n" +
            "  body: one 'column=value' per line, null means SQL NULL\n\nOutput: affected: 1",
            RowId + "\ncolumnName=value", "affected: 1"),
        CrudOperation.Read => new(
            "Read a row.\n  id: databaseName/tableName/key\n\nOutput: one 'column=value' per line",
            RowId, RowSample),
        CrudOperation.Update => new(
            "Update a row.\n  id: databaseName/tableName/key\n  body: one 'column=value' per line to change\n\nOutput: affected: 1",
            RowId + "\ncolumnName=value", "affected: 1"),
        CrudOperation.Delete => new(
            "Delete a row.\n  id: databaseName/tableName/key\n\nOutput: affected: 1",
            RowId, "affected: 1"),
        _ => new(
            "Search rows.\n  id: databaseName/tableName\n" +
            "  body: optional 'column=value' lines to match, plus @orderBy=column, @limit=100, @offset=0\n\n" +
            "Output: tab separated, first line is the column names",
            "databaseName/tableName\ncolumnName=value", "id\tname\n1\tAda")
    };

    public Task<string> Execute(CrudOperation operation, string[] id, string body) => Task.FromResult(operation switch
    {
        CrudOperation.Create => Create(id, body),
        CrudOperation.Read => Read(id),
        CrudOperation.Update => Update(id, body),
        CrudOperation.Delete => Delete(id),
        _ => Search(id, body)
    });

    private const int MaxListedRows = 1000;

    public string[] Databases() => ((DatabasesResult)storage.ExecuteText("list-databases", "")).Databases.Select(d => d!).ToArray();

    public string[] Tables(string database) => ((TablesResult)storage.ExecuteText("list-tables", database)).Tables
        .Select(row => (string)row["name"]!).ToArray();

    /// <summary>Primary key values of the first rows of a table; empty when the table has no single-column primary key.</summary>
    public string[] Keys(string database, string table)
    {
        string[] id = [database, table];
        var description = (TableDescriptionResult)storage.Execute("describe-table", Request(id));
        var columns = description.Columns.Where(c => Convert.ToInt64(c["pk"]) > 0).Select(c => (string)c["name"]!).ToArray();
        if (columns.Length != 1) return [];
        var rows = ((RowsResult)storage.Execute("select", Request(id, w =>
        {
            w.WriteString("orderBy", columns[0]);
            w.WriteNumber("limit", MaxListedRows);
        }))).Rows;
        return rows.Select(row => Cell(row[columns[0]])).ToArray();
    }

    public string ReadRow(string database, string table, string key) => Read([database, table, key]);

    public string UpdateRow(string database, string table, string key, string body) => Update([database, table, key], body);

    private string Create(string[] id, string body)
    {
        var key = PrimaryKey(id);
        var values = ParsePairs(body).Where(p => !p.Name.Equals(key.Column, StringComparison.OrdinalIgnoreCase))
            .Append((key.Column, key.Value)).ToList();
        return Text(storage.Execute("insert", Request(id, w => WriteValues(w, values))));
    }

    private string Read(string[] id) =>
        Row(((RowsResult)storage.Execute("select", Request(id, w => WriteWhere(w, PrimaryKey(id))))).Rows, id);

    private string Update(string[] id, string body)
    {
        var key = PrimaryKey(id);
        var values = ParsePairs(body);
        return Text(storage.Execute("update", Request(id, w =>
        {
            WriteValues(w, values);
            WriteWhere(w, key);
        })));
    }

    private string Delete(string[] id) =>
        Text(storage.Execute("delete", Request(id, w => WriteWhere(w, PrimaryKey(id)))));

    private string Search(string[] id, string body)
    {
        RequireLength(id, 2, "search", "databaseName/tableName");
        var pairs = ParsePairs(body);
        var filters = pairs.Where(p => !p.Name.StartsWith('@')).ToList();
        var options = pairs.Where(p => p.Name.StartsWith('@')).ToDictionary(p => p.Name[1..], p => p.Value!, StringComparer.OrdinalIgnoreCase);
        var rows = ((RowsResult)storage.Execute("select", Request(id, w =>
        {
            if (filters.Count > 0)
            {
                w.WriteStartObject("where");
                foreach (var (name, value) in filters) WriteValue(w, name, value);
                w.WriteEndObject();
            }
            if (options.TryGetValue("orderBy", out var order)) w.WriteString("orderBy", order);
            if (options.TryGetValue("limit", out var limit)) w.WriteNumber("limit", int.Parse(limit, CultureInfo.InvariantCulture));
            if (options.TryGetValue("offset", out var offset)) w.WriteNumber("offset", int.Parse(offset, CultureInfo.InvariantCulture));
        }))).Rows;
        return Table(rows);
    }

    private (string Column, string Value) PrimaryKey(string[] id)
    {
        RequireLength(id, 3, "row operations", RowId);
        var description = (TableDescriptionResult)storage.Execute("describe-table", Request(id.Take(2).ToArray()));
        var columns = description.Columns.Where(c => Convert.ToInt64(c["pk"]) > 0).Select(c => (string)c["name"]!).ToArray();
        if (columns.Length != 1)
            throw new ArgumentException("Row ids require a table with a single-column primary key.");
        return (columns[0], id[2]);
    }

    private static List<(string Name, string? Value)> ParsePairs(string body)
    {
        var result = new List<(string, string?)>();
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var index = line.IndexOf('=');
            if (index <= 0)
                throw new ArgumentException($"Expected 'column=value', got: {line}");
            var value = line[(index + 1)..];
            result.Add((line[..index].Trim(), value == "null" ? null : value));
        }
        return result;
    }

    private static void WriteValues(Utf8JsonWriter w, IEnumerable<(string Name, string? Value)> values)
    {
        w.WriteStartObject("values");
        foreach (var (name, value) in values) WriteValue(w, name, value);
        w.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name);
        else w.WriteString(name, value);
    }

    private static void WriteWhere(Utf8JsonWriter w, (string Column, string Value) key)
    {
        w.WriteStartObject("where");
        w.WriteString(key.Column, key.Value);
        w.WriteEndObject();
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

    private static string Row(List<Dictionary<string, object?>> rows, string[] id) => rows.Count == 0
        ? throw new ArgumentException($"Not found: {string.Join('/', id)}")
        : string.Join('\n', rows[0].Select(pair => $"{pair.Key}={Cell(pair.Value)}"));

    private static string Table(List<Dictionary<string, object?>> rows)
    {
        if (rows.Count == 0) return "";
        var text = new StringBuilder(string.Join('\t', rows[0].Keys));
        foreach (var row in rows)
            text.Append('\n').Append(string.Join('\t', row.Values.Select(Cell)));
        return text.ToString();
    }

    private static string Cell(object? value) => value switch
    {
        null => "null",
        Dictionary<string, string> blob when blob.TryGetValue("$blob", out var base64) => "blob:" + base64,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static string Text(object result) => result switch
    {
        AffectedResult a => $"affected: {a.Affected}",
        InsertResult i => $"affected: {i.Affected}",
        _ => "ok"
    };

    private static void RequireLength(string[] id, int length, string operation, string expected)
    {
        if (id.Length != length)
            throw new ArgumentException($"Unsupported id for {operation}. Use a path like {expected}.");
    }
}
