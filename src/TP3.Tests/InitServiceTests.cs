using System.Net;
using System.Net.Sockets;
using System.Text;
using FakeItEasy;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Logic.Templates;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;
using TP3.Service.FileSystem;
using TP3.Service.Remote;
using TP3.Tests.Integration;
using Tp3Agent = TP3.Agent.Logic.Agent.Agent;

namespace TP3.Tests;

public class InitServiceTests
{
    [Fact]
    public async Task ServiceProviderIncludesHostAddedServicesInAgent()
    {
        var filesystem = new FileSystemService();
        var provider = new Tp3ServiceProvider([filesystem]);
        var example = new ExampleService();
        provider.Add(example);

        using var agent = new Tp3Agent(services: provider.Services.ToArray());
        await agent.Init();
        Assert.Same(filesystem, agent.Services[0]);
        Assert.Same(example, agent.Services[1]);
        await RunCommand(example, "record", "hello");
        Assert.Equal(new[] { "hello" }, example.Inputs);
    }

    [Fact]
    public async Task BootServicesCreatesConfigAndCommentsDisableServices()
    {
        using var configuration = new TestConfiguration();
        var path = Path.Combine(configuration.Root, "boot.tp3");
        (string Name, bool Enabled)[] services = [("filesystem", true), ("llm", true), ("ipc", false)];
        var boot = BootServices.Load(path, services);
        Assert.True(boot.IsEnabled("filesystem"));
        Assert.True(boot.IsEnabled("llm"));
        Assert.False(boot.IsEnabled("ipc"));
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("service filesystem", text);
        Assert.Contains("# service ipc", text);

        await File.WriteAllTextAsync(path, text.Replace("service llm", "# service llm").Replace("# service ipc", "service ipc"));
        boot = BootServices.Load(path, services);
        Assert.False(boot.IsEnabled("llm"));
        Assert.True(boot.IsEnabled("ipc"));
        Assert.Contains("# service llm", await File.ReadAllTextAsync(path));
        using var agent = new Tp3Agent(services: [new FileSystemService(configuration.Root)]);
        await agent.Init();
        boot.Bind(agent);
        Assert.Contains("# service llm", await ReadFile(agent.GetTrunk(), "config", "boot.tp3"));
    }

    [Fact]
    public async Task ConfigDefaultsAreAvailableDuringInitAndNeverOverwriteChanges()
    {
        using var configuration = new TestConfiguration();
        var boot = BootServices.Load(Path.Combine(configuration.Root, "boot.tp3"),
            [("filesystem", true), ("configurable", true)]);
        var service = new ConfigurableService(new Dictionary<string, string> { ["settings.txt"] = "default value" });
        var services = new IService[] { new FileSystemService(configuration.Root), service };
        using var agent = new Tp3Agent(services: services, configuration: new FileSystemServiceConfiguration(configuration.Root));
        boot.Bind(agent);
        Assert.False(Directory.Exists(Path.Combine(configuration.Root, "configurable")));
        await agent.Init();
        Assert.Equal("default value", service.LoadedValue);

        var config = agent.GetTrunk().Children!.Single(node => node.Name == "config");
        var file = config.Children!.Single(node => node.Name == "configurable").Children!.Single(node => node.Name == "settings.txt");
        var stream = (await file.Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes("new"));
        await stream.Write(3, Encoding.UTF8.GetBytes(" value"));
        stream.Close();
        await service.Init(agent);
        Assert.Equal("new value", await ReadFile(agent.GetTrunk(), "config", "configurable", "settings.txt"));

        stream = (await file.Get())!;
        await stream.Open();
        await stream.Write(0, []);
        stream.Close();
        Assert.Equal("", await ReadFile(agent.GetTrunk(), "config", "configurable", "settings.txt"));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("nested/../../outside")]
    [InlineData("/outside")]
    [InlineData("nested//outside")]
    [InlineData("nested\\outside")]
    public async Task ConfigDefaultsRejectPathsOutsideServiceDirectory(string path)
    {
        using var configuration = new TestConfiguration();
        BootServices.Load(Path.Combine(configuration.Root, "boot.tp3"), [("configurable", true)]);
        var service = new ConfigurableService(new Dictionary<string, string> { [path] = "value" });
        using var agent = new Tp3Agent(services: [service], configuration: new FileSystemServiceConfiguration(configuration.Root));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(agent));
        Assert.False(File.Exists(Path.Combine(configuration.Root, "outside")));
    }

    [Fact]
    public async Task NestedConfigDefaultsAreCreatedAndPreserveExistingFiles()
    {
        using var configuration = new TestConfiguration();
        Directory.CreateDirectory(configuration.Root);
        var config = new FileSystemServiceConfiguration(configuration.Root);
        var defaults = new Dictionary<string, string> { ["templates/ro"] = "default" };
        await config.EnsureDefaultsAsync("incoming", defaults);
        Assert.Equal("default", await config.ReadTextAsync("incoming", "templates/ro"));
        await File.WriteAllTextAsync(Path.Combine(configuration.Root, "incoming", "templates", "ro"), "edited");
        await config.EnsureDefaultsAsync("incoming", defaults);
        Assert.Equal("edited", await config.ReadTextAsync("incoming", "templates/ro"));
        await Assert.ThrowsAsync<InvalidDataException>(() => config.ReadTextAsync("incoming", "templates/../peers.conf"));
    }

    [Fact]
    public async Task NestedConfigRejectsSymlinkDirectories()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var configuration = new TestConfiguration();
        var serviceDirectory = Path.Combine(configuration.Root, "incoming");
        var outside = Path.Combine(configuration.Root, "outside");
        Directory.CreateDirectory(serviceDirectory);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(serviceDirectory, "templates"), outside);
        var config = new FileSystemServiceConfiguration(configuration.Root);
        await Assert.ThrowsAsync<IOException>(() => config.EnsureDefaultsAsync("incoming",
            new Dictionary<string, string> { ["templates/ro"] = "default" }));
        await Assert.ThrowsAsync<IOException>(() => config.ReadTextAsync("incoming", "templates/ro"));
        await Assert.ThrowsAsync<IOException>(() => config.EnsureDirectoryAsync("incoming", "templates"));
        await Assert.ThrowsAsync<IOException>(() => config.ListFilesAsync("incoming", "templates"));
        Assert.False(File.Exists(Path.Combine(outside, "ro")));
    }

    [Fact]
    public async Task ConfigFileListingRejectsSubdirectoriesAndLinks()
    {
        using var configuration = new TestConfiguration();
        Directory.CreateDirectory(configuration.Root);
        var config = new FileSystemServiceConfiguration(configuration.Root);
        await config.EnsureDirectoryAsync("incoming", "peers");
        var peers = Path.Combine(configuration.Root, "incoming", "peers");
        await File.WriteAllTextAsync(Path.Combine(peers, "client01"), "entry");
        Assert.Equal(new[] { "client01" }, await config.ListFilesAsync("incoming", "peers"));
        Directory.CreateDirectory(Path.Combine(peers, "nested"));
        await Assert.ThrowsAsync<InvalidDataException>(() => config.ListFilesAsync("incoming", "peers"));
        Directory.Delete(Path.Combine(peers, "nested"));
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(peers, "alias"), Path.Combine(peers, "client01"));
            await Assert.ThrowsAsync<IOException>(() => config.ListFilesAsync("incoming", "peers"));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => config.EnsureDirectoryAsync("incoming", "../outside"));
        await Assert.ThrowsAsync<InvalidDataException>(() => config.ListFilesAsync("incoming", "../outside"));
    }

    [Fact]
    public async Task ConfigDefaultsCanBeCreatedWithoutFilesystemBinding()
    {
        using var configuration = new TestConfiguration();
        var boot = BootServices.Load(Path.Combine(configuration.Root, "boot.tp3"), [("configurable", true)]);
        var service = new ConfigurableService(new Dictionary<string, string> { ["settings.txt"] = "default" }, readConfiguration: false);
        using var agent = new Tp3Agent(services: [service], configuration: new FileSystemServiceConfiguration(configuration.Root));
        boot.Bind(agent);
        await agent.Init();
        Assert.Equal("default", await File.ReadAllTextAsync(Path.Combine(configuration.Root, "configurable", "settings.txt")));
        Assert.DoesNotContain(agent.GetTrunk().Children!, node => node.Name == "config");
    }

    [Fact]
    public async Task ConfigDefaultsInitializationErrorsAreLoggedLikeOtherServiceErrors()
    {
        var service = new ConfigurableService(new Dictionary<string, string> { ["settings.txt"] = "default" });
        var logger = A.Fake<ITP3Logger>();
        var next = A.Fake<IService>();
        A.CallTo(() => next.Init(A<IAgent>._)).Returns(Task.CompletedTask);
        using var agent = new Tp3Agent(logger, [service, next]);
        await agent.Init();
        A.CallTo(() => logger.LogError(A<Exception>.That.Matches(ex => ex is InvalidOperationException),
            "Failed to initialize service: {ServiceName}", A<object[]>._)).MustHaveHappenedOnceExactly();
        A.CallTo(() => next.Init(A<IAgent>._)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task ConfigAndRegularFilesCanBeWrittenThroughTp3()
    {
        using var configuration = new TestConfiguration();
        Directory.CreateDirectory(configuration.Root);
        var path = Path.Combine(configuration.Root, "boot.tp3");
        await File.WriteAllTextAsync(path, "longer content");
        TP3Message response = null!;
        var (pipe, agent) = await FlowTest.InitilizeTP3([new FileSystemService(configuration.Root)], message =>
        {
            response = message;
            return Task.CompletedTask;
        });
        ((TP3.Agent.Logic.Agent.Trunk)agent.GetTrunk()).Bind("/services/service1/filesystem/state/config", "/config");
        await agent.Handle(pipe, FlowTest.AttachMessage("root"));
        await agent.Handle(pipe, FlowTest.WalkMessage("root", "file", "config", "boot.tp3"));
        Assert.Equal(2, response.WalkResponse.Infos.Count);
        await agent.Handle(pipe, FlowTest.OpenMessage("file"));
        await agent.Handle(pipe, FlowTest.WriteMessage("file", "new"));
        Assert.Equal(TP3Message.PayloadOneofCase.WriteResponse, response.PayloadCase);
        await agent.Handle(pipe, FlowTest.ClunkMessage("file"));
        Assert.Equal("new", await File.ReadAllTextAsync(path));

        var segments = TP3Path.Split(FileSystemService.ToServicePath(path)).ToList();
        segments.Insert(1, "service1");
        await agent.Handle(pipe, FlowTest.WalkMessage("root", "regular", segments.ToArray()));
        Assert.Equal(segments.Count, response.WalkResponse.Infos.Count);
        await agent.Handle(pipe, FlowTest.OpenMessage("regular"));
        Assert.Equal(TP3Message.PayloadOneofCase.OpenResponse, response.PayloadCase);
        await agent.Handle(pipe, FlowTest.WriteMessage("regular", "updated"));
        Assert.Equal(TP3Message.PayloadOneofCase.WriteResponse, response.PayloadCase);
        await agent.Handle(pipe, FlowTest.ClunkMessage("regular"));
        Assert.Equal("updated", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task BootServicesReportsInvalidConfigAndSkipsBindWithoutFilesystem()
    {
        using var configuration = new TestConfiguration();
        var path = Path.Combine(configuration.Root, "boot.tp3");
        (string Name, bool Enabled)[] services = [("filesystem", true), ("llm", true)];
        Directory.CreateDirectory(configuration.Root);
        await File.WriteAllTextAsync(path, "service llm\n");
        var boot = BootServices.Load(path, services);
        using var agent = new Tp3Agent();
        await agent.Init();
        boot.Bind(agent);
        Assert.DoesNotContain(agent.GetTrunk().Children!, node => node.Name == "config");

        await File.WriteAllTextAsync(path, "service missing\n");
        Assert.Throws<InvalidDataException>(() => BootServices.Load(path, services));
        await File.WriteAllTextAsync(path, "service llm\nservice llm\n");
        Assert.Throws<InvalidDataException>(() => BootServices.Load(path, services));
    }

    [Fact]
    public async Task InitSkipsDefaultFileBindingWhenFilesystemDisabled()
    {
        using var configuration = new TestConfiguration();
        var path = Boot.Run(configuration.BootPath);
        var init = new InitService(path, skipFileSystemInitBind: true);
        using var agent = new Tp3Agent(services: [init]);
        await agent.Init();
        await init.RunInit(TextWriter.Null);
        Assert.DoesNotContain(agent.GetTrunk().Children!, node => node.Name == "config");
    }

    [Fact]
    public async Task StartupCommandDocumentationIsAvailableThroughMetaGet()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(configuration.BootPath);

        var control = init.Children!.Single(node => node.Name == "control");
        Assert.DoesNotContain(control.Children!, node => node.Name == "boot");

        var initDescription = await RunCommand(init, "meta-get", "Description control init");
        Assert.Contains("/config/init", initDescription);
        Assert.Contains("repeats the script", initDescription);
        Assert.Contains("(none)", await RunCommand(init, "meta-get", "Arguments control init"));
        Assert.Contains("Init complete.", await RunCommand(init, "meta-get", "SampleOutput control init"));
        Assert.False(File.Exists(configuration.BootPath));
    }

    [Fact]
    public async Task BootCreatesScriptAndInitBindsItWritable()
    {
        using var configuration = new TestConfiguration();
        var path = Boot.Run(configuration.BootPath);
        Assert.Equal(Path.GetFullPath(configuration.BootPath), path);
        var init = new InitService(path);
        using var agent = new Tp3Agent(services: [init, new FileSystemService(), new NameSpacesService()]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunInit(TextWriter.Null));
        await agent.Init();

        var script = await File.ReadAllTextAsync(configuration.BootPath);
        Assert.Contains("# TP3", script);
        Assert.Contains("# Selected by server boot.", script);
        Assert.Contains("# Executed by /services/init-service/control/init.", script);
        Assert.Contains("bind ", script);
        Assert.DoesNotContain(agent.GetTrunk().Children!, node => node.Name == "config");
        await init.RunInit(TextWriter.Null);
        var config = agent.GetTrunk().Children!.Single(node => node.Name == "config");
        var file = (await config.Children!.Single(node => node.Name == "init").Get())!;
        try
        {
            await file.Open();
            await file.Write(0, Encoding.UTF8.GetBytes(script));
        }
        finally
        {
            file.Close();
        }

        Boot.Run(configuration.BootPath);
        Assert.Equal(script, await File.ReadAllTextAsync(configuration.BootPath));
        await init.RunInit(TextWriter.Null);
        Assert.Single(agent.GetTrunk().Children!, node => node.Name == "config");
    }

    [Fact]
    public async Task BootCreatesParentsAndPreservesExistingInitFile()
    {
        using var configuration = new TestConfiguration();
        var path = Path.Combine(configuration.Root, "nested", "init");
        Boot.Run(path);
        await File.WriteAllTextAsync(path, "# custom script\n");
        Assert.Equal(path, Boot.Run(path));
        Assert.Equal("# custom script\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task BootUsesPlatformLineEndings()
    {
        using var configuration = new TestConfiguration();
        var path = Boot.Run(configuration.BootPath);
        var script = await File.ReadAllTextAsync(path);
        Assert.EndsWith(Environment.NewLine, script);
        var withoutNewlines = script.Replace(Environment.NewLine, "");
        Assert.DoesNotContain('\r', withoutNewlines);
        Assert.DoesNotContain('\n', withoutNewlines);
    }

    [Fact]
    public void BootLogsOnlyWhenInitFileIsCreated()
    {
        using var configuration = new TestConfiguration();
        var logger = A.Fake<ITP3Logger>();
        Boot.Run(configuration.BootPath, logger);
        Boot.Run(configuration.BootPath, logger);

        A.CallTo(() => logger.LogInformation("Created init file: {InitFile}", configuration.BootPath))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task BootEscapesSpecialCharactersInGeneratedInitScript()
    {
        using var configuration = new TestConfiguration();
        var filename = OperatingSystem.IsWindows() ? "init with spaces" : "init \"quoted\"\nnext";
        var path = Boot.Run(Path.Combine(configuration.Root, filename));
        var script = await File.ReadAllTextAsync(path);
        Assert.Equal(6, script.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        var init = new InitService(path);
        using var agent = new Tp3Agent(services: [init, new FileSystemService(), new NameSpacesService()]);
        await agent.Init();
        await init.RunInit(TextWriter.Null);
        Assert.Equal(script, await ReadFile(agent.GetTrunk(), "config", "init"));
    }

    [Fact]
    public async Task InitExecutesConfigScriptAndManualInitReplaysIt()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(Boot.Run(configuration.BootPath));
        var example = new ExampleService();
        using var agent = new Tp3Agent(services: [init, example, new NameSpacesService()]);
        await agent.Init();
        await File.WriteAllTextAsync(configuration.BootPath, "# startup\n/services/example/control/record hello world\n");
        using var output = new StringWriter();
        await init.RunInit(output);
        Assert.Equal(new[] { "hello world" }, example.Inputs);

        await File.WriteAllTextAsync(configuration.BootPath, "/services/example/control/record updated\n");
        Assert.Contains("Init complete.", await RunCommand(init, "init"));
        Assert.Equal(new[] { "hello world", "updated" }, example.Inputs);
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand(init, "init", "unexpected"));
    }

    [Fact]
    public async Task InitCanBindAndExecuteAServiceCommand()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(Boot.Run(configuration.BootPath));
        var example = new ExampleService();
        using var agent = new Tp3Agent(services: [init, example, new NameSpacesService()]);
        await agent.Init();
        await File.WriteAllTextAsync(configuration.BootPath,
            "bind /services/example/control/record /bin/record\n/bin/record hello");

        await init.RunInit(TextWriter.Null);
        Assert.Equal(new[] { "hello" }, example.Inputs);
    }

    [Fact]
    public async Task ReportsInvalidScriptErrors()
    {
        using var configuration = new TestConfiguration();
        var init = new InitService(Boot.Run(configuration.BootPath));
        using var agent = new Tp3Agent(services: [init]);
        await agent.Init();
        await File.WriteAllTextAsync(configuration.BootPath, "/services/missing/control/run");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunInit(TextWriter.Null));
        Assert.Contains("line 1", error.Message);
        await File.WriteAllTextAsync(configuration.BootPath, "/services/init-service/control/init");
        error = await Assert.ThrowsAsync<InvalidOperationException>(() => init.RunInit(TextWriter.Null));
        Assert.Contains("cannot invoke itself", error.Message);
    }

    [Fact]
    public async Task SharedBindingsExposeFilesAndDirectoriesAndReplaceCompatibleTargets()
    {
        using var configuration = new TestConfiguration();
        var first = Path.Combine(configuration.Root, "first file");
        var second = Path.Combine(configuration.Root, "second file");
        await File.WriteAllTextAsync(first, "one");
        await File.WriteAllTextAsync(second, "two");
        var bind = new NameSpacesService();
        using var agent = new Tp3Agent(services: [new FileSystemService(), bind]);
        await agent.Init();
        var firstPath = FileSystemService.ToServicePath(first);
        var secondPath = FileSystemService.ToServicePath(second);
        var directoryPath = FileSystemService.ToServicePath(configuration.Root);

        Assert.Contains("Bind complete.", await RunCommand(bind, "bind", $"{TP3PathArguments.Escape(firstPath)} /config/init"));
        Assert.Equal("one", await ReadFile(agent.GetTrunk(), "config", "init"));
        await RunCommand(bind, "bind", $"{TP3PathArguments.Escape(secondPath)} /config/init");
        Assert.Equal("two", await ReadFile(agent.GetTrunk(), "config", "init"));
        await RunCommand(bind, "bind", $"{TP3PathArguments.Escape(directoryPath)} /files");
        Assert.Equal("one", await ReadFile(agent.GetTrunk(), "files", "first file"));
        await RunCommand(bind, "bind", $"{TP3PathArguments.Escape(secondPath)} /files/alias");
        Assert.Equal("two", await ReadFile(agent.GetTrunk(), "files", "alias"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(bind, "bind", $"{TP3PathArguments.Escape(directoryPath)} /config/init"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(bind, "bind", $"{TP3PathArguments.Escape(firstPath)} /config/init/child"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(bind, "bind", "/does-not-exist /missing"));
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand(bind, "bind", "relative /missing"));
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand(bind, "bind", "\"/unterminated /missing"));
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand(bind, "bind", "/only-one-path"));
        Assert.Equal("two", await ReadFile(agent.GetTrunk(), "config", "init"));
        Assert.Contains("shared namespace", await RunCommand(bind, "meta-get", "Description control bind"));
    }

    [Fact]
    public async Task BindFlagsRestrictWritesAndCommands()
    {
        using var configuration = new TestConfiguration();
        var path = Path.Combine(configuration.Root, "data");
        await File.WriteAllTextAsync(path, "original");
        var bind = new NameSpacesService();
        var example = new ExampleService();
        using var agent = new Tp3Agent(services: [new FileSystemService(), bind, example]);
        await agent.Init();
        var file = TP3PathArguments.Escape(FileSystemService.ToServicePath(path));
        await RunCommand(bind, "bind", $"{file} /readonly ro");
        await RunCommand(bind, "bind", $"{file} /writable rw");
        await RunCommand(bind, "bind", "/readonly /alias rw");
        Assert.Equal("original", await agent.Files.ReadAllTextAsync("/readonly"));
        await Assert.ThrowsAsync<IOException>(() => agent.Files.WriteTextAsync("/readonly", "denied"));
        await Assert.ThrowsAsync<IOException>(() => agent.Files.WriteTextAsync("/alias", "denied"));
        await agent.Files.WriteTextAsync("/writable", "changed");
        Assert.Equal("changed", await File.ReadAllTextAsync(path));
        await RunCommand(bind, "bind", "/services/example/control /commands ro");
        await Assert.ThrowsAsync<IOException>(() => agent.Files.ExecuteTextAsync("/commands/record", "denied"));
        Assert.Empty(example.Inputs);
        await Assert.ThrowsAsync<ArgumentException>(() => RunCommand(bind, "bind", $"{file} /bad invalid"));
    }

    [Fact]
    public async Task InitRejectsNonTailscaleRemoteAndContinues()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var configuration = new TestConfiguration();
        var remotes = new RemotesService(A.Fake<ITP3Logger>());
        try
        {
            var example = new ExampleService();
            var init = new InitService(Boot.Run(configuration.BootPath));
            using var agent = new Tp3Agent(services: [init, remotes, example]);
            await agent.Init();
            await File.WriteAllTextAsync(configuration.BootPath,
                $"/services/remotes/control/attach tcp 127.0.0.1 {port}\n/services/example/control/record continued");
            using var output = new StringWriter();
            await init.RunInit(output);

            Assert.Contains("NOK: Failed to connect:", output.ToString());
            Assert.Contains("Tailscale", output.ToString());
            Assert.Empty(remotes.State.Children!);
            Assert.Equal(new[] { "continued" }, example.Inputs);
            remotes.Dispose();
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<string> RunCommand(INode service, string name, string input = "")
    {
        var command = service.Children!.Single(node => node.Name == "control").Children!.Single(node => node.Name == name);
        var stream = (await command.Get())!;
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

    private static async Task<string> ReadFile(INode root, params string[] segments)
    {
        var node = root;
        foreach (var segment in segments)
            node = node.Children!.Single(child => child.Name == segment);
        var stream = (await node.Get())!;
        try
        {
            await stream.Open();
            return Encoding.UTF8.GetString(await stream.Read(0, 4096));
        }
        finally { stream.Close(); }
    }

    private sealed class TestConfiguration : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(),
            OperatingSystem.IsWindows() ? $"tp3 config {Guid.NewGuid():N}" : $" tp3 config {Guid.NewGuid():N} ");
        public string BootPath => Path.Combine(Root, "init");
        public TestConfiguration() => Directory.CreateDirectory(Root);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class ExampleService : BaseDirectoryNode, IService
    {
        public List<string> Inputs { get; } = [];
        public ExampleService() : base("example") =>
            AddChild(new BaseDirectoryNode("control", children: [new RecordCommand(Inputs)]));
        public Task Init(IAgent me) => Task.CompletedTask;
        public Task Start() => Task.CompletedTask;
        public Task Stop() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class ConfigurableService(IReadOnlyDictionary<string, string> defaults, bool readConfiguration = true) :
        BaseDirectoryNode("configurable"), IService, IServiceConfigDefaults
    {
        public IReadOnlyDictionary<string, string> DefaultConfigFiles => defaults;
        public string? LoadedValue { get; private set; }
        public async Task Init(IAgent me)
        {
            await this.EnsureDefaultsAsync(me);
            if (readConfiguration)
                LoadedValue = await me.Files.ReadAllTextAsync("/config/configurable/settings.txt");
        }
        public Task Start() => Task.CompletedTask;
        public Task Stop() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class RecordCommand(List<string> inputs) : BaseControlCommand
    {
        public override string Name => "record";
        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            inputs.Add(await reader.ReadToEndAsync());
        }
    }
}
