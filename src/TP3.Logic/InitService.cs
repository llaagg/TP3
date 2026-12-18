using System.Text;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;
using TP3.Service.FileSystem;

public class InitService : BaseDirectoryNode, IService
{
    private readonly string bootFile;
    private IAgent? agent;

    public InitService(string? bootFile = null) : base("init-service")
    {
        this.bootFile = Path.GetFullPath(bootFile ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TP3", "boot"));
        this.Meta(MetaField.Description, "Bootstrap the config namespace and run its initialization script. Use control/meta-get to inspect command documentation.");
        var control = new BaseDirectoryNode("control");
        control.Meta(MetaField.Description, "Startup commands. Write input, then read the response to execute.");
        control.AddChild(new BootCommand(this)
            .Meta(MetaField.Description,
                "Read a bootstrap file containing a config directory path and expose it read-only at /config. " +
                "Create missing bootstrap and init files without overwriting existing files. " +
                "Input: optional bootstrap file path as text; empty uses the configured default. " +
                "Relative config paths are resolved relative to the bootstrap file. " +
                "Running again replaces the /config mount. Output: Boot complete.")
            .Meta(MetaField.Arguments, "[bootstrap file path] (optional; empty uses the configured default)")
            .Meta(MetaField.SampleOutput, "Boot complete."));
        control.AddChild(new InitCommand(this)
            .Meta(MetaField.Description,
                "Execute /config/init after boot. Each nonempty, non-comment line contains a TP3 command path " +
                "followed by optional text input. Commands run in order; an error stops execution. " +
                "Input: empty text. Running again repeats the script. " +
                "Output: command responses followed by Init complete.")
            .Meta(MetaField.Arguments, "(none)")
            .Meta(MetaField.SampleOutput, "Init complete."));
        this.AddMetaNodes(control);
        AddChild(control);
    }

    public Task Init(IAgent me)
    {
        agent = me;
        return Task.CompletedTask;
    }

    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    public async Task RunBoot(string? source = null)
    {
        var currentAgent = agent ?? throw new InvalidOperationException("Init service must be initialized before boot.");
        var path = Path.GetFullPath(string.IsNullOrWhiteSpace(source) ? bootFile : source);
        var parent = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(parent);
        CreateIfMissing(path, "config\n");

        var directory = (await File.ReadAllTextAsync(path, new UTF8Encoding(false, true))).Trim();
        if (directory.Length == 0)
            throw new InvalidOperationException($"Boot file '{path}' does not specify a config directory.");

        var configPath = Path.GetFullPath(directory, parent);
        Directory.CreateDirectory(configPath);
        CreateIfMissing(Path.Combine(configPath, "init"), "");
        var config = new FileSystemNode(configPath, $"fs:{Guid.NewGuid():N}") { Name = "config" };

        var namespaces = currentAgent.GetTrunk().Children?.FirstOrDefault(c => c.Name == "name-spaces") as BaseDirectoryNode
            ?? throw new InvalidOperationException("Namespace directory is not available.");
        lock (namespaces)
        {
            var existing = namespaces.Children!.FirstOrDefault(c => string.Equals(c.Name, "posix", StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                namespaces.AddChild(new PosixNode());
            else if (existing.NodeType != NodeType.Directory)
                throw new InvalidOperationException("The posix namespace is not a directory.");
        }
        currentAgent.MountRoot(config);
    }

    private static void CreateIfMissing(string path, string content)
    {
        FileStream file;
        try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
        catch (IOException) when (File.Exists(path))
        {
            return;
        }
        using (file)
        using (var writer = new StreamWriter(file, new UTF8Encoding(false, true)))
            writer.Write(content);
    }

    public async Task RunInit(TextWriter output)
    {
        var currentAgent = agent ?? throw new InvalidOperationException("Init service must be initialized before init.");
        var config = currentAgent.GetTrunk().Children?.FirstOrDefault(node => node.Name == "config")
            ?? throw new InvalidOperationException("Config is not mounted. Run boot first.");
        var init = config.Children?.SingleOrDefault(node => node.Name == "init")
            ?? throw new InvalidOperationException("The configuration source has no init script.");
        var scriptStream = await init.Get() ?? throw new InvalidOperationException("The init script is not readable.");
        using var script = new MemoryStream();
        try
        {
            await scriptStream.Open();
            ulong offset = 0;
            while (true)
            {
                var bytes = await scriptStream.Read(offset, 16384);
                if (bytes.Length == 0) break;
                await script.WriteAsync(bytes);
                offset += (ulong)bytes.Length;
            }
        }
        finally
        {
            scriptStream.Close();
        }

        script.Position = 0;
        using var reader = new StreamReader(script, new UTF8Encoding(false, true));
        var lineNumber = 0;
        while (await reader.ReadLineAsync() is { } line)
        {
            lineNumber++;
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            var separator = text.IndexOfAny([' ', '\t']);
            var path = separator < 0 ? text : text[..separator];
            var arguments = separator < 0 ? "" : text[(separator + 1)..].TrimStart();
            var segments = TP3Path.Split(path);
            if (segments.Length == 0)
                throw new InvalidOperationException($"Init script line {lineNumber}: command path is empty.");
            var node = currentAgent.GetTrunk();
            foreach (var segment in segments)
                node = node.Children?.FirstOrDefault(child => child.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Init script line {lineNumber}: command '{path}' not found.");
            if (node.NodeType != NodeType.Command)
                throw new InvalidOperationException($"Init script line {lineNumber}: '{path}' is not a command.");
            if (node is InitCommand)
                throw new InvalidOperationException($"Init script line {lineNumber}: init cannot invoke itself.");

            var command = await node.Get() ?? throw new InvalidOperationException($"Init script line {lineNumber}: command '{path}' cannot be opened.");
            try
            {
                await command.Open();
                var input = Encoding.UTF8.GetBytes(arguments);
                if (await command.Write(0, input) != (ulong)input.Length)
                    throw new IOException($"Init script line {lineNumber}: incomplete command write.");
                ulong offset = 0;
                using var response = new MemoryStream();
                while (true)
                {
                    var bytes = await command.Read(offset, 16384);
                    if (bytes.Length == 0) break;
                    await response.WriteAsync(bytes);
                    offset += (ulong)bytes.Length;
                }
                await output.WriteAsync(Encoding.UTF8.GetString(response.ToArray()));
            }
            finally
            {
                command.Close();
            }
        }
    }

    private sealed class BootCommand(InitService service) : BaseControlCommand
    {
        public override string Name => "boot";

        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            var source = (await reader.ReadToEndAsync()).Trim();
            await service.RunBoot(source.Length == 0 ? null : source);
            using var writer = new StreamWriter(output, leaveOpen: true) { AutoFlush = true };
            await writer.WriteAsync("Boot complete.\n");
        }
    }

    private sealed class InitCommand(InitService service) : BaseControlCommand
    {
        public override string Name => "init";

        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            if (!string.IsNullOrWhiteSpace(await reader.ReadToEndAsync()))
                throw new ArgumentException("Init does not accept arguments.");
            using var writer = new StreamWriter(output, leaveOpen: true) { AutoFlush = true };
            await service.RunInit(writer);
            await writer.WriteAsync("Init complete.\n");
        }
    }
}

public class PosixNode : BaseDirectoryNode
{
    public PosixNode() : base("posix")
    {
        AddChild(new BaseDirectoryNode("bin"));
        AddChild(new BaseDirectoryNode("etc"));
        AddChild(new BaseDirectoryNode("home"));
        AddChild(new BaseDirectoryNode("mnt"));
    }
}
