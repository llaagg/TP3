using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace TP3.Service.DataBase;

internal sealed class DatabaseStorage(string directory)
{
    private readonly string directory = Path.GetFullPath(directory);

    public object ExecuteText(string operation, string payload)
    {
        var text = payload.Trim();
        if (operation == "list-databases")
        {
            if (text.Length != 0)
                throw new ArgumentException("list-databases takes no arguments.");
            return ListDatabases();
        }

        if (operation == "drop-table")
        {
            var separator = text.IndexOfAny([' ', '\t', '\r', '\n']);
            if (separator < 0 || string.IsNullOrWhiteSpace(text[(separator + 1)..]))
                throw new ArgumentException("drop-table requires a database name and table name.");
            return DropTable(text[..separator], text[(separator + 1)..].Trim());
        }

        return operation switch
        {
            "create-database" => CreateDatabase(text),
            "list-tables" => ListTables(text),
            _ => throw new ArgumentException($"Unknown database operation: {operation}")
        };
    }

    public object Execute(string operation, JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("The request must be a JSON object.");

        var database = RequiredString(request, "database");
        using var connection = Open(DatabasePath(database));
        var table = RequiredString(request, "table");
        if (table.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("SQLite internal tables are not accessible.");
        var quotedTable = Quote(table);
        if (operation == "create-table")
            return CreateTable(connection, request, quotedTable);

        EnsureTableExists(connection, table);
        return operation switch
        {
            "describe-table" => DescribeTable(connection, table, quotedTable),
            "insert" => Insert(connection, request, quotedTable),
            "select" => Select(connection, request, quotedTable),
            "update" => Update(connection, request, quotedTable),
            "delete" => Delete(connection, request, quotedTable),
            _ => throw new ArgumentException($"Unknown database operation: {operation}")
        };
    }

    private DatabasesResult ListDatabases() => new(Directory.Exists(directory)
        ? Directory.GetFiles(directory, "*.db").Select(Path.GetFileNameWithoutExtension).Order().ToArray()
        : Array.Empty<string>());

    private CreatedResult CreateDatabase(string database)
    {
        var path = DatabasePath(database);
        Directory.CreateDirectory(directory);
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        using var created = Open(path);
        using var initialize = created.CreateCommand();
        initialize.CommandText = "PRAGMA user_version = 0";
        initialize.ExecuteNonQuery();
        return new CreatedResult(true);
    }

    private TablesResult ListTables(string database)
    {
        using var connection = Open(DatabasePath(database));
        return new TablesResult(Query(connection, "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name"));
    }

    private object DropTable(string database, string table)
    {
        if (table.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("SQLite internal tables are not accessible.");
        var quotedTable = Quote(table);
        using var connection = Open(DatabasePath(database));
        EnsureTableExists(connection, table);
        return ExecuteNonQuery(connection, $"DROP TABLE {quotedTable}");
    }

    private string DatabasePath(string name)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,127}\z"))
            throw new ArgumentException("Database names must contain only letters, digits, underscores or hyphens.");
        return Path.Combine(directory, name + ".db");
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static object CreateTable(SqliteConnection connection, JsonElement request, string table)
    {
        if (!request.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() == 0)
            throw new ArgumentException("columns must be a non-empty array.");
        var definitions = new List<string>();
        foreach (var column in columns.EnumerateArray())
        {
            var name = Quote(RequiredString(column, "name"));
            var type = RequiredString(column, "type").ToUpperInvariant();
            if (type is not ("INTEGER" or "REAL" or "TEXT" or "BLOB" or "NUMERIC"))
                throw new ArgumentException("Column type must be INTEGER, REAL, TEXT, BLOB or NUMERIC.");
            var primaryKey = OptionalBoolean(column, "primaryKey");
            var notNull = OptionalBoolean(column, "notNull");
            definitions.Add($"{name} {type}{(primaryKey ? " PRIMARY KEY" : "")}{(notNull ? " NOT NULL" : "")}");
        }
        return ExecuteNonQuery(connection, $"CREATE TABLE {table} ({string.Join(", ", definitions)})");
    }

    private static object DescribeTable(SqliteConnection connection, string name, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_schema WHERE type = 'table' AND name = $name COLLATE NOCASE";
        command.Parameters.AddWithValue("$name", name);
        return new TableDescriptionResult(name, (string)command.ExecuteScalar()!,
            Query(connection, $"PRAGMA table_xinfo({table})"),
            Query(connection, $"PRAGMA index_list({table})"),
            Query(connection, $"PRAGMA foreign_key_list({table})"));
    }

    private static object Insert(SqliteConnection connection, JsonElement request, string table)
    {
        var values = RequiredObject(request, "values", true);
        ValidateColumns(connection, table, values);
        using var command = connection.CreateCommand();
        var names = new List<string>();
        var parameters = new List<string>();
        foreach (var property in values.EnumerateObject())
        {
            names.Add(Quote(property.Name));
            parameters.Add(AddParameter(command, property.Value));
        }
        command.CommandText = $"INSERT INTO {table} ({string.Join(", ", names)}) VALUES ({string.Join(", ", parameters)})";
        var affected = command.ExecuteNonQuery();
        command.CommandText = "SELECT last_insert_rowid()";
        command.Parameters.Clear();
        return new InsertResult(affected, (long)command.ExecuteScalar()!);
    }

    private static object Select(SqliteConnection connection, JsonElement request, string table)
    {
        using var command = connection.CreateCommand();
        ValidateWhere(connection, table, request);
        var where = Where(command, request, false);
        var limit = OptionalInteger(request, "limit", 100, 1, 10000);
        var offset = OptionalInteger(request, "offset", 0, 0, int.MaxValue);
        var order = request.TryGetProperty("orderBy", out _)
            ? $" ORDER BY t.{Quote(RequiredString(request, "orderBy"))}"
            : "";
        command.CommandText = $"SELECT * FROM {table} AS t{where}{order} LIMIT $limit OFFSET $offset";
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        return new RowsResult(ReadRows(command));
    }

    private static object Update(SqliteConnection connection, JsonElement request, string table)
    {
        var values = RequiredObject(request, "values", true);
        ValidateColumns(connection, table, values);
        ValidateWhere(connection, table, request);
        using var command = connection.CreateCommand();
        var assignments = values.EnumerateObject()
            .Select(property => $"{Quote(property.Name)} = {AddParameter(command, property.Value)}").ToArray();
        var where = Where(command, request, true);
        command.CommandText = $"UPDATE {table} AS t SET {string.Join(", ", assignments)}{where}";
        return new AffectedResult(command.ExecuteNonQuery());
    }

    private static object Delete(SqliteConnection connection, JsonElement request, string table)
    {
        using var command = connection.CreateCommand();
        ValidateWhere(connection, table, request);
        var where = Where(command, request, true);
        command.CommandText = $"DELETE FROM {table} AS t{where}";
        return new AffectedResult(command.ExecuteNonQuery());
    }

    private static string Where(SqliteCommand command, JsonElement request, bool required)
    {
        if (!request.TryGetProperty("where", out var where))
        {
            if (required) throw new ArgumentException("where must be a non-empty object.");
            return "";
        }
        if (where.ValueKind != JsonValueKind.Object || !where.EnumerateObject().Any())
            throw new ArgumentException("where must be a non-empty object.");
        var conditions = where.EnumerateObject().Select(property => property.Value.ValueKind == JsonValueKind.Null
            ? $"t.{Quote(property.Name)} IS NULL"
            : $"t.{Quote(property.Name)} = {AddParameter(command, property.Value)}");
        return " WHERE " + string.Join(" AND ", conditions);
    }

    private static string AddParameter(SqliteCommand command, JsonElement value)
    {
        object data = value.ValueKind switch
        {
            JsonValueKind.Null => DBNull.Value,
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.True => 1L,
            JsonValueKind.False => 0L,
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.Object when value.EnumerateObject().Count() == 1
                && value.TryGetProperty("$blob", out var blob) && blob.ValueKind == JsonValueKind.String
                => Convert.FromBase64String(blob.GetString()!),
            _ => throw new ArgumentException("Values must be JSON scalars or a {\"$blob\":\"base64\"} object.")
        };
        var name = "$p" + command.Parameters.Count;
        command.Parameters.AddWithValue(name, data);
        return name;
    }

    private static object ExecuteNonQuery(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return new AffectedResult(command.ExecuteNonQuery());
    }

    private static List<Dictionary<string, object?>> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return ReadRows(command);
    }

    private static List<Dictionary<string, object?>> ReadRows(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var value = reader.GetValue(i);
                row.Add(reader.GetName(i), value switch
                {
                    DBNull => null,
                    byte[] bytes => new Dictionary<string, string> { ["$blob"] = Convert.ToBase64String(bytes) },
                    _ => value
                });
            }
            rows.Add(row);
        }
        return rows;
    }

    private static void EnsureTableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = $name COLLATE NOCASE";
        command.Parameters.AddWithValue("$name", table);
        if (command.ExecuteScalar() is null)
            throw new ArgumentException($"Table does not exist: {table}");
    }

    private static void ValidateWhere(SqliteConnection connection, string table, JsonElement request)
    {
        if (request.TryGetProperty("where", out var where) && where.ValueKind == JsonValueKind.Object)
            ValidateColumns(connection, table, where);
    }

    private static void ValidateColumns(SqliteConnection connection, string table, JsonElement values)
    {
        var columns = Query(connection, $"PRAGMA table_xinfo({table})")
            .Select(row => (string)row["name"]!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in values.EnumerateObject())
        {
            if (!columns.Contains(property.Name))
                throw new ArgumentException($"Unknown column: {property.Name}");
            if (!seen.Add(property.Name))
                throw new ArgumentException($"Duplicate column: {property.Name}");
        }
    }

    private static string Quote(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Contains('\0'))
            throw new ArgumentException("Identifiers must not be empty or contain NUL.");
        return "\"" + identifier.Replace("\"", "\"\"") + "\"";
    }

    private static string RequiredString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new ArgumentException($"{name} must be a non-empty string.");
        return value.GetString()!;
    }

    private static JsonElement RequiredObject(JsonElement obj, string name, bool nonEmpty)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object
            || (nonEmpty && !value.EnumerateObject().Any()))
            throw new ArgumentException($"{name} must be a non-empty object.");
        return value;
    }

    private static bool OptionalBoolean(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value)) return false;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException($"{name} must be a boolean.");
        return value.GetBoolean();
    }

    private static int OptionalInteger(JsonElement obj, string name, int fallback, int min, int max)
    {
        if (!obj.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min || number > max)
            throw new ArgumentException($"{name} must be an integer between {min} and {max}.");
        return number;
    }
}
