using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TP3.Interfaces;
using TP3.Service.DataBase;
using TP3.Tests.Integration;

namespace TP3.Tests;

public sealed class DataBaseServiceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "tp3-database-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DataBaseService service;

    public DataBaseServiceTests() => service = new DataBaseService(directory);

    [Fact]
    public async Task SupportsCrudMetadataAndTableLifecycleAcrossDatabases()
    {
        await Run("create-database", """{"database":"one"}""");
        await Run("create-database", """{"database":"two"}""");
        await Run("create-table", """{"database":"one","table":"order","columns":[{"name":"id","type":"INTEGER","primaryKey":true},{"name":"name","type":"TEXT","notNull":true},{"name":"data","type":"BLOB"}]}""");
        await Run("create-table", """{"database":"two","table":"other","columns":[{"name":"value","type":"TEXT"}]}""");

        var metadata = await Run("describe-table", """{"database":"one","table":"ORDER"}""");
        Assert.Equal(3, metadata.GetProperty("columns").GetArrayLength());
        Assert.Contains("CREATE TABLE", metadata.GetProperty("sql").GetString());
        var tables = await Run("list-tables", """{"database":"two"}""");
        Assert.Equal("other", tables.GetProperty("tables")[0].GetProperty("name").GetString());
        var databases = await Run("list-databases", "{}");
        Assert.Equal(new[] { "one", "two" }, databases.GetProperty("databases").EnumerateArray().Select(x => x.GetString()));

        var inserted = await Run("insert", """{"database":"one","table":"order","values":{"id":1,"name":"O'Reilly","data":{"$blob":"AAEC"}}}""");
        Assert.Equal(1, inserted.GetProperty("affected").GetInt32());
        var selected = await Run("select", """{"database":"one","table":"order","where":{"data":{"$blob":"AAEC"}}}""");
        var row = selected.GetProperty("rows")[0];
        Assert.Equal("O'Reilly", row.GetProperty("name").GetString());
        Assert.Equal("AAEC", row.GetProperty("data").GetProperty("$blob").GetString());
        await Run("update", """{"database":"one","table":"order","values":{"name":"changed","data":null},"where":{"id":1}}""");
        selected = await Run("select", """{"database":"one","table":"order","where":{"data":null}}""");
        Assert.Equal("changed", selected.GetProperty("rows")[0].GetProperty("name").GetString());
        Assert.Equal(1, (await Run("delete", """{"database":"one","table":"order","where":{"id":1}}""")).GetProperty("affected").GetInt32());
        await Run("drop-table", """{"database":"one","table":"order"}""");
        Assert.Empty((await Run("list-tables", """{"database":"one"}""")).GetProperty("tables").EnumerateArray());
        Assert.Single((await Run("list-tables", """{"database":"two"}""")).GetProperty("tables").EnumerateArray());
    }

    [Fact]
    public async Task RejectsUnsafeOrInvalidRequestsWithoutModifyingRows()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", """{"database":"../outside"}"""));
        await Assert.ThrowsAsync<SqliteException>(() => Run("list-tables", """{"database":"missing"}"""));
        await Run("create-database", """{"database":"safe"}""");
        await Assert.ThrowsAsync<IOException>(() => Run("create-database", """{"database":"safe"}"""));
        await Run("create-table", """{"database":"safe","table":"items","columns":[{"name":"id","type":"INTEGER"}]}""");
        await Run("insert", """{"database":"safe","table":"items","values":{"id":1}}""");
        await Run("insert", """{"database":"safe","table":"items","values":{"id":2}}""");
        var page = await Run("select", """{"database":"safe","table":"items","orderBy":"id","limit":1,"offset":1}""");
        Assert.Equal(2, page.GetProperty("rows")[0].GetProperty("id").GetInt32());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("delete", """{"database":"safe","table":"items"}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("delete", """{"database":"safe","table":"items","where":{"missing":"missing"}}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("update", """{"database":"safe","table":"items","values":{"id":2},"where":{}}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-table", """{"database":"safe","table":"bad","columns":[{"name":"a","type":"TEXT); DROP TABLE items;--"}]}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", """{"database":"safe","table":"sqlite_schema"}"""));
        await Assert.ThrowsAsync<SqliteException>(() => Run("select", """{"database":"safe","table":"items","orderBy":"missing"}"""));
        Assert.Equal(2, (await Run("select", """{"database":"safe","table":"items"}""")).GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task ExistingFilesPersistAndForeignKeysAreEnforced()
    {
        Directory.CreateDirectory(directory);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(directory, "existing.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT sqlite_version()";
            Assert.True(Version.Parse((string)command.ExecuteScalar()!) >= new Version(3, 50, 2));
            command.CommandText = "CREATE TABLE parent (id INTEGER PRIMARY KEY); CREATE TABLE child (parent_id INTEGER REFERENCES parent(id));";
            command.ExecuteNonQuery();
        }
        var description = await Run("describe-table", """{"database":"existing","table":"child"}""");
        Assert.Single(description.GetProperty("foreignKeys").EnumerateArray());
        await Assert.ThrowsAsync<SqliteException>(() => Run("insert", """{"database":"existing","table":"child","values":{"parent_id":99}}"""));
        await Run("insert", """{"database":"existing","table":"parent","values":{"id":99}}""");
        await Run("insert", """{"database":"existing","table":"child","values":{"parent_id":99}}""");
        using var anotherService = new DataBaseService(directory);
        var rows = await Run("select", """{"database":"existing","table":"child"}""", anotherService);
        Assert.Single(rows.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task CommandsWorkThroughTp3MessageLifecycle()
    {
        TP3.Messages.TP3Message response = null!;
        var (pipe, agent) = await FlowTest.InitilizeTP3(new List<INode> { service }, message =>
        {
            response = message;
            return Task.CompletedTask;
        });
        await agent.Handle(pipe, FlowTest.AttachMessage("root"));
        await agent.Handle(pipe, FlowTest.WalkMessage("root", "command", "services", "service1", "database", "control", "create-database"));
        Assert.Equal(5, response.WalkResponse.Infos.Count);
        await agent.Handle(pipe, FlowTest.OpenMessage("command"));
        await agent.Handle(pipe, FlowTest.WriteMessage("command", """{"database":"via-protocol"}"""));
        await agent.Handle(pipe, FlowTest.ReadMessage("command", 0, 4096));
        using var result = JsonDocument.Parse(response.ReadResponse.Data.ToStringUtf8());
        Assert.True(result.RootElement.GetProperty("created").GetBoolean());
        await agent.Handle(pipe, FlowTest.ClunkMessage("command"));
    }

    private async Task<JsonElement> Run(string command, string json, DataBaseService? target = null)
    {
        var control = (target ?? service).Children!.Single(node => node.Name == "control");
        var node = control.Children!.Single(child => child.Name == command);
        var stream = (await node.Get())!;
        try
        {
            await stream.Open();
            await stream.Write(0, Encoding.UTF8.GetBytes(json));
            using var output = new MemoryStream();
            ulong offset = 0;
            while (true)
            {
                var bytes = await stream.Read(offset, 4096);
                if (bytes.Length == 0) break;
                await output.WriteAsync(bytes);
                offset += (ulong)bytes.Length;
            }
            using var document = JsonDocument.Parse(output.ToArray());
            return document.RootElement.Clone();
        }
        finally
        {
            stream.Close();
        }
    }

    public void Dispose()
    {
        service.Dispose();
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
