using System.Text.Json.Serialization;

namespace TP3.Service.DataBase;

internal sealed record DatabasesResult(string?[] Databases);
internal sealed record CreatedResult(bool Created);
internal sealed record TablesResult(List<Dictionary<string, object?>> Tables);
internal sealed record AffectedResult(int Affected);
internal sealed record InsertResult(int Affected, long LastInsertRowId);
internal sealed record RowsResult(List<Dictionary<string, object?>> Rows);
internal sealed record TableDescriptionResult(string Name, string Sql,
    List<Dictionary<string, object?>> Columns, List<Dictionary<string, object?>> Indexes,
    List<Dictionary<string, object?>> ForeignKeys);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DatabasesResult))]
[JsonSerializable(typeof(CreatedResult))]
[JsonSerializable(typeof(TablesResult))]
[JsonSerializable(typeof(AffectedResult))]
[JsonSerializable(typeof(InsertResult))]
[JsonSerializable(typeof(RowsResult))]
[JsonSerializable(typeof(TableDescriptionResult))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class DatabaseJsonContext : JsonSerializerContext;
