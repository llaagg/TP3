using System.Text;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Service.FileSystem;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public class Tp3FileClientTests
{
    [Fact]
    public async Task ServiceCanReadWriteListAndExecuteDuringInit()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-client-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var original = new string('a', 40000);
            await File.WriteAllTextAsync(Path.Combine(directory, "settings.txt"), original);
            var boot = BootServices.Load(Path.Combine(directory, "boot.tp3"),
                [("filesystem", true), ("client-user", true)]);
            var service = new ClientUser();
            using var agent = new Tp3Agent(services: [new FileSystemService(directory), service]);
            boot.Bind(agent);
            await agent.Init();

            Assert.Equal(original, service.Value);
            Assert.Contains(service.Entries!, entry => entry.Name == "settings.txt" && entry.Type == NodeType.File);
            Assert.Equal("echo: hello", service.CommandResult);
            Assert.Equal(new string('b', 35000), await File.ReadAllTextAsync(Path.Combine(directory, "settings.txt")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingPathsAndProtocolErrorsAreReported()
    {
        using var agent = new Tp3Agent(services: [new FileSystemService()]);
        await agent.Init();
        await Assert.ThrowsAsync<FileNotFoundException>(() => agent.Files.ReadAllTextAsync("/missing/file"));
        await Assert.ThrowsAsync<ArgumentException>(() => agent.Files.ReadAllTextAsync("relative"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.Files.ReadAllTextAsync("/services"));

    }

    [Fact]
    public async Task RegularFilesCanBeModifiedThroughTheClient()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tp3-client-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "longer content");
            using var agent = new Tp3Agent(services: [new FileSystemService()]);
            var tp3Path = FileSystemService.ToServicePath(path);
            await agent.Files.WriteTextAsync(tp3Path, "new");
            Assert.Equal("new", await agent.Files.ReadAllTextAsync(tp3Path));
            await agent.Files.WriteTextAsync(tp3Path, "");
            Assert.Equal("", await File.ReadAllTextAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ReadOnlyHostFilesRemainReadable()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var path = Path.Combine(Path.GetTempPath(), $"tp3-client-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "readable");
            File.SetAttributes(path, FileAttributes.ReadOnly);
            using var agent = new Tp3Agent(services: [new FileSystemService()]);
            var tp3Path = FileSystemService.ToServicePath(path);
            Assert.Equal("readable", await agent.Files.ReadAllTextAsync(tp3Path));
            await Assert.ThrowsAsync<IOException>(() => agent.Files.WriteTextAsync(tp3Path, "change"));
            Assert.Equal("readable", await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task DirectoryListingReadsMultiplePages()
    {
        var service = new ClientUser();
        for (var i = 0; i < 500; i++)
            service.AddChild(new BaseDirectoryNode($"item-{i:D4}"));
        using var agent = new Tp3Agent(services: [service]);
        var entries = await agent.Files.ListDirectoryAsync("/services/client-user");
        Assert.Equal(501, entries.Count);
        Assert.Equal(500, entries.Count(entry => entry.Name.StartsWith("item-")));
    }

    private sealed class ClientUser : BaseDirectoryNode, IService
    {
        public ClientUser() : base("client-user") => AddChild(new EchoCommand());
        public string? Value { get; private set; }
        public string? CommandResult { get; private set; }
        public IReadOnlyList<Tp3DirectoryEntry>? Entries { get; private set; }

        public async Task Init(IAgent me)
        {
            Value = await me.Files.ReadAllTextAsync("/config/settings.txt");
            Entries = await me.Files.ListDirectoryAsync("/config");
            CommandResult = await me.Files.ExecuteTextAsync("/services/client-user/echo", "hello");
            await me.Files.WriteTextAsync("/config/settings.txt", new string('b', 35000));
        }

        public Task Start() => Task.CompletedTask;
        public Task Stop() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class EchoCommand : BaseControlCommand
    {
        public override string Name => "echo";
        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, Encoding.UTF8, leaveOpen: true);
            using var writer = new StreamWriter(output, Encoding.UTF8, leaveOpen: true);
            await writer.WriteAsync("echo: " + await reader.ReadToEndAsync());
        }
    }
}
