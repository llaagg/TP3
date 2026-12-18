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
        await Run("create-database", "one");
        await Run("create-database", "two");
        await Run("create-table-json", """{"database":"one","table":"order","columns":[{"name":"id","type":"INTEGER","primaryKey":true},{"name":"name","type":"TEXT","notNull":true},{"name":"data","type":"BLOB"}]}""");
        await Run("create-table-json", """{"database":"two","table":"other","columns":[{"name":"value","type":"TEXT"}]}""");

        var metadata = await Run("describe-table-json", """{"database":"one","table":"ORDER"}""");
        Assert.Equal(3, metadata.GetProperty("columns").GetArrayLength());
        Assert.Contains("CREATE TABLE", metadata.GetProperty("sql").GetString());
        var tables = await Run("list-tables", "two");
        Assert.Equal("other", tables.GetProperty("tables")[0].GetProperty("name").GetString());
        var databases = await Run("list-databases", "");
        Assert.Equal(new[] { "one", "two" }, databases.GetProperty("databases").EnumerateArray().Select(x => x.GetString()));

        var inserted = await Run("insert-json", """{"database":"one","table":"order","values":{"id":1,"name":"O'Reilly","data":{"$blob":"AAEC"}}}""");
        Assert.Equal(1, inserted.GetProperty("affected").GetInt32());
        var selected = await Run("select-json", """{"database":"one","table":"order","where":{"data":{"$blob":"AAEC"}}}""");
        var row = selected.GetProperty("rows")[0];
        Assert.Equal("O'Reilly", row.GetProperty("name").GetString());
        Assert.Equal("AAEC", row.GetProperty("data").GetProperty("$blob").GetString());
        await Run("update-json", """{"database":"one","table":"order","values":{"name":"changed","data":null},"where":{"id":1}}""");
        selected = await Run("select-json", """{"database":"one","table":"order","where":{"data":null}}""");
        Assert.Equal("changed", selected.GetProperty("rows")[0].GetProperty("name").GetString());
        Assert.Equal(1, (await Run("delete-json", """{"database":"one","table":"order","where":{"id":1}}""")).GetProperty("affected").GetInt32());
        await Run("drop-table", "one order");
        Assert.Empty((await Run("list-tables", "one")).GetProperty("tables").EnumerateArray());
        Assert.Single((await Run("list-tables", "two")).GetProperty("tables").EnumerateArray());
    }

    [Fact]
    public async Task RejectsUnsafeOrInvalidRequestsWithoutModifyingRows()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", "../outside"));
        await Assert.ThrowsAsync<SqliteException>(() => Run("list-tables", "missing"));
        await Run("create-database", "safe");
        await Assert.ThrowsAsync<IOException>(() => Run("create-database", "safe"));
        await Run("create-table-json", """{"database":"safe","table":"items","columns":[{"name":"id","type":"INTEGER"}]}""");
        await Run("insert-json", """{"database":"safe","table":"items","values":{"id":1}}""");
        await Run("insert-json", """{"database":"safe","table":"items","values":{"id":2}}""");
        var page = await Run("select-json", """{"database":"safe","table":"items","orderBy":"id","limit":1,"offset":1}""");
        Assert.Equal(2, page.GetProperty("rows")[0].GetProperty("id").GetInt32());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("delete-json", """{"database":"safe","table":"items"}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("delete-json", """{"database":"safe","table":"items","where":{"missing":"missing"}}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("update-json", """{"database":"safe","table":"items","values":{"id":2},"where":{}}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-table-json", """{"database":"safe","table":"bad","columns":[{"name":"a","type":"TEXT); DROP TABLE items;--"}]}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", "safe sqlite_schema"));
        await Assert.ThrowsAsync<SqliteException>(() => Run("select-json", """{"database":"safe","table":"items","orderBy":"missing"}"""));
        Assert.Equal(2, (await Run("select-json", """{"database":"safe","table":"items"}""")).GetProperty("rows").GetArrayLength());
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
        var description = await Run("describe-table-json", """{"database":"existing","table":"child"}""");
        Assert.Single(description.GetProperty("foreignKeys").EnumerateArray());
        await Assert.ThrowsAsync<SqliteException>(() => Run("insert-json", """{"database":"existing","table":"child","values":{"parent_id":99}}"""));
        await Run("insert-json", """{"database":"existing","table":"parent","values":{"id":99}}""");
        await Run("insert-json", """{"database":"existing","table":"child","values":{"parent_id":99}}""");
        using var anotherService = new DataBaseService(directory);
        var rows = await Run("select-json", """{"database":"existing","table":"child"}""", anotherService);
        Assert.Single(rows.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task TextCommandsHandleNamesAndRejectInvalidInput()
    {
        Assert.Empty((await Run("list-databases", "")).GetProperty("databases").EnumerateArray());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("list-databases", "unexpected"));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", "../outside"));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", """{"database":"example"}"""));
        Assert.True((await Run("create-database", "  example\n")).GetProperty("created").GetBoolean());
        Assert.Single((await Run("list-databases", " \n")).GetProperty("databases").EnumerateArray());

        await Run("create-table-json", """{"database":"example","table":"people \"quoted\"","columns":[{"name":"id","type":"INTEGER"}]}""");
        var tables = await Run("list-tables", "example\n");
        Assert.Equal("people \"quoted\"", tables.GetProperty("tables")[0].GetProperty("name").GetString());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("list-tables", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", "example"));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", "example sqlite_schema"));
        await Run("drop-table", "example\tpeople \"quoted\"\n");
        Assert.Empty((await Run("list-tables", "example")).GetProperty("tables").EnumerateArray());
    }

    [Fact]
    public void JsonCommandsHaveExplicitNamesWithoutOldAliases()
    {
        var control = service.Children!.Single(node => node.Name == "control");
        var names = control.Children!.Select(node => node.Name).ToHashSet();
        foreach (var name in new[] { "describe-table", "create-table", "insert", "select", "update", "delete" })
        {
            Assert.Contains(name + "-json", names);
            Assert.DoesNotContain(name, names);
        }
    }

    [Fact]
    public async Task CommandDescriptionsAreAccessibleThroughMetaGet()
    {
        var control = service.Children!.Single(node => node.Name == "control");
        var metaGet = control.Children!.Single(node => node.Name == "meta-get");
        var names = new[] { "list-databases", "create-database", "list-tables", "drop-table",
            "describe-table-json", "create-table-json", "insert-json", "select-json", "update-json", "delete-json" };
        foreach (var name in names)
        {
            var stream = (await metaGet.Get())!;
            try
            {
                await stream.Open();
                await stream.Write(0, Encoding.UTF8.GetBytes($"Description control {name}"));
                var description = Encoding.UTF8.GetString(await stream.Read(0, 4096));
                Assert.Contains("Input:", description);
                Assert.Contains("Output:", description);
                if (name.EndsWith("-json"))
                    Assert.Contains("JSON", description);
                else
                    Assert.Contains("text", description);
            }
            finally
            {
                stream.Close();
            }
        }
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
        await agent.Handle(pipe, FlowTest.WriteMessage("command", "via-protocol"));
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
