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
        await Run("create-table", """{"database":"one","table":"order","columns":[{"name":"id","type":"INTEGER","primaryKey":true},{"name":"name","type":"TEXT","notNull":true},{"name":"data","type":"BLOB"}]}""");
        await Run("create-table", """{"database":"two","table":"other","columns":[{"name":"value","type":"TEXT"}]}""");

        var metadata = await Run("describe-table", """{"database":"one","table":"ORDER"}""");
        Assert.Equal(3, metadata.GetProperty("columns").GetArrayLength());
        Assert.Contains("CREATE TABLE", metadata.GetProperty("sql").GetString());
        var tables = await Run("list-tables", "two");
        Assert.Equal("other", tables.GetProperty("tables")[0].GetProperty("name").GetString());
        var databases = await Run("list-databases", "");
        Assert.Equal(new[] { "one", "two" }, databases.GetProperty("databases").EnumerateArray().Select(x => x.GetString()));

        var inserted = await Run("insert", """{"database":"one","table":"order","values":{"id":1,"name":"O'Reilly","data":{"$blob":"AAEC"}}}""");
        Assert.Equal(1, inserted.GetProperty("affected").GetInt32());
        var selected = await Run("select", """{"database":"one","table":"order","where":{"data":{"$blob":"AAEC"}}}""");
        var row = selected.GetProperty("rows")[0];
        Assert.Equal("O'Reilly", row.GetProperty("name").GetString());
        Assert.Equal("AAEC", row.GetProperty("data").GetProperty("$blob").GetString());
        await Run("update-where", """{"database":"one","table":"order","values":{"name":"changed","data":null},"where":{"id":1}}""");
        selected = await Run("select", """{"database":"one","table":"order","where":{"data":null}}""");
        Assert.Equal("changed", selected.GetProperty("rows")[0].GetProperty("name").GetString());
        Assert.Equal(1, (await Run("delete-where", """{"database":"one","table":"order","where":{"id":1}}""")).GetProperty("affected").GetInt32());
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
        await Run("create-table", """{"database":"safe","table":"items","columns":[{"name":"id","type":"INTEGER"}]}""");
        await Run("insert", """{"database":"safe","table":"items","values":{"id":1}}""");
        await Run("insert", """{"database":"safe","table":"items","values":{"id":2}}""");
        var page = await Run("select", """{"database":"safe","table":"items","orderBy":"id","limit":1,"offset":1}""");
        Assert.Equal(2, page.GetProperty("rows")[0].GetProperty("id").GetInt32());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("delete-where", """{"database":"safe","table":"items"}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("delete-where", """{"database":"safe","table":"items","where":{"missing":"missing"}}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("update-where", """{"database":"safe","table":"items","values":{"id":2},"where":{}}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-table", """{"database":"safe","table":"bad","columns":[{"name":"a","type":"TEXT); DROP TABLE items;--"}]}"""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", "safe sqlite_schema"));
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
    public async Task TextCommandsHandleNamesAndRejectInvalidInput()
    {
        Assert.Empty((await Run("list-databases", "")).GetProperty("databases").EnumerateArray());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("list-databases", "unexpected"));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", "../outside"));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("create-database", """{"database":"example"}"""));
        Assert.True((await Run("create-database", "  example\n")).GetProperty("created").GetBoolean());
        Assert.Single((await Run("list-databases", " \n")).GetProperty("databases").EnumerateArray());

        await Run("create-table", """{"database":"example","table":"people \"quoted\"","columns":[{"name":"id","type":"INTEGER"}]}""");
        var tables = await Run("list-tables", "example\n");
        Assert.Equal("people \"quoted\"", tables.GetProperty("tables")[0].GetProperty("name").GetString());
        await Assert.ThrowsAsync<ArgumentException>(() => Run("list-tables", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", "example"));
        await Assert.ThrowsAsync<ArgumentException>(() => Run("drop-table", "example sqlite_schema"));
        await Run("drop-table", "example\tpeople \"quoted\"\n");
        Assert.Empty((await Run("list-tables", "example")).GetProperty("tables").EnumerateArray());
    }

    [Fact]
    public void JsonCommandsHaveNoSuffixAndWhereCommandsDoNotClashWithCrud()
    {
        var control = service.Children!.Single(node => node.Name == "control");
        var names = control.Children!.Select(node => node.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "describe-table", "create-table", "insert", "select", "update-where", "delete-where",
            "create", "read", "update", "delete", "search" }, names);
        Assert.DoesNotContain(names, name => name.EndsWith("-json"));
    }

    [Fact]
    public async Task CommandDescriptionsAreAccessibleThroughMetaGet()
    {
        var control = service.Children!.Single(node => node.Name == "control");
        var metaGet = control.Children!.Single(node => node.Name == "meta-get");
        var names = new[] { "list-databases", "create-database", "list-tables", "drop-table",
            "describe-table", "create-table", "insert", "select", "update-where", "delete-where" };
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
                if (!name.Contains("database") && name is not ("list-tables" or "drop-table"))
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

    [Fact]
    public async Task GenericCrudCommandsWorkOnRowsWithSlashSeparatedIdsAndText()
    {
        await Run("create-database", "db1");
        await Run("create-table", """{"database":"db1","table":"people","columns":[{"name":"id","type":"INTEGER","primaryKey":true},{"name":"name","type":"TEXT"}]}""");
        Assert.Equal("affected: 1", await RunText("create", "db1/people/7\nname=Ada"));
        Assert.Equal("id=7\nname=Ada", await RunText("read", "db1/people/7"));

        Assert.Equal("affected: 1", await RunText("update", "db1/people/7\nname=Grace"));
        Assert.Equal("id\tname\n7\tGrace", await RunText("search", "db1/people\nname=Grace\n@limit=5"));

        Assert.Equal("affected: 1", await RunText("delete", "db1/people/7"));
        Assert.Equal("", await RunText("search", "db1/people"));
        await Assert.ThrowsAsync<ArgumentException>(() => RunText("create", "db1/people"));
    }

    [Fact]
    public async Task StateNodeExposesDatabasesTablesAndRows()
    {
        await Run("create-database", "db1");
        await Run("create-table", """{"database":"db1","table":"people","columns":[{"name":"id","type":"INTEGER","primaryKey":true},{"name":"name","type":"TEXT"}]}""");
        await RunText("create", "db1/people/7\nname=Ada");

        var state = service.Children!.Single(node => node.Name == "state");
        var database = state.Children!.Single(node => node.Name == "db1");
        var table = database.Children!.Single(node => node.Name == "people");
        var row = table.Children!.Single(node => node.Name == "7");
        var stream = (await row.Get())!;
        Assert.Equal("id=7\nname=Ada", Encoding.UTF8.GetString(await stream.Read(0, 4096)));

        await stream.Write(0, Encoding.UTF8.GetBytes("name=Grace"));
        Assert.Equal("id=7\nname=Grace", Encoding.UTF8.GetString(await stream.Read(0, 4096)));
        await Assert.ThrowsAsync<ArgumentException>(() => stream.Write(0, Encoding.UTF8.GetBytes("missing=1")));
    }

    private async Task<string> RunText(string command, string input)
    {
        var control = service.Children!.Single(node => node.Name == "control");
        var stream = (await control.Children!.Single(child => child.Name == command).Get())!;
        try
        {
            await stream.Open();
            await stream.Write(0, Encoding.UTF8.GetBytes(input));
            return Encoding.UTF8.GetString(await stream.Read(0, 4096));
        }
        finally
        {
            stream.Close();
        }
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
