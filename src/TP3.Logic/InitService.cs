using System.Text;
using System.Text.Json;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;
using TP3.Service.FileSystem;

public class InitService : BaseDirectoryNode, IService
{
    private readonly string defaultInitFile;
    private string? initFile;
    private IAgent? agent;

    public InitService(string? initFile = null) : base("init-service")
    {
        defaultInitFile = Path.GetFullPath(initFile ?? Path.Combine(AppContext.BaseDirectory, "init"));
        this.Meta(MetaField.Description, "Load and run the initialization script. Use control/meta-get to inspect command documentation.");
        var control = new BaseDirectoryNode("control");
        control.Meta(MetaField.Description, "Startup commands. Write input, then read the response to execute.");
        control.AddChild(new BootCommand(this)
            .Meta(MetaField.Description,
                "The standalone server initializes services, runs boot, runs init, then starts services. " +
                "Boot selects a host filesystem init script; it does not execute the script. " +
                "Input: optional init file path as text; empty uses the configured path " +
                "(--init-file on the server, or init next to the executable by default). " +
                "If the file is missing, boot creates its parent directories and a default script " +
                "that binds the file at /config/init when init runs; existing files are not overwritten. " +
                "Running boot again selects a script for the next init. Output: Boot complete.")
            .Meta(MetaField.Arguments, "[init file path] (optional; empty uses the configured default)")
            .Meta(MetaField.SampleOutput, "Boot complete."));
        control.AddChild(new InitCommand(this)
            .Meta(MetaField.Description,
                "Execute the host init script selected by boot. The default script binds itself at /config/init. " +
                "Each nonempty, non-comment line contains a TP3 command path or bind " +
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

    public Task RunBoot(string? source = null)
    {
        _ = agent ?? throw new InvalidOperationException("Init service must be initialized before boot.");
        var path = Path.GetFullPath(string.IsNullOrWhiteSpace(source) ? defaultInitFile : source);
        var parent = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(parent);
        if (!File.Exists(path))
        {
            var sourcePath = FileSystemService.ToServicePath(path);
            CreateIfMissing(path,
                "#####\n# TP3\n#####\n" +
                "# Selected by /services/init-service/control/boot.\n" +
                "# Executed by /services/init-service/control/init.\n" +
                $"bind {JsonSerializer.Serialize(sourcePath)} /config/init\n");
        }
        initFile = path;
        return Task.CompletedTask;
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
        var path = initFile ?? throw new InvalidOperationException("No init script is selected. Run boot first.");
        using var reader = new StringReader(await File.ReadAllTextAsync(path, new UTF8Encoding(false, true)));
        var lineNumber = 0;
        while (await reader.ReadLineAsync() is { } line)
        {
            lineNumber++;
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            var separator = text.IndexOfAny([' ', '\t']);
            var commandPath = separator < 0 ? text : text[..separator];
            var arguments = separator < 0 ? "" : text[(separator + 1)..].TrimStart();
            var segments = TP3Path.Split(commandPath == "bind" ? "/name-spaces/control/bind" : commandPath);
            if (segments.Length == 0)
                throw new InvalidOperationException($"Init script line {lineNumber}: command path is empty.");
            var node = currentAgent.GetTrunk();
            foreach (var segment in segments)
                node = node.Children?.FirstOrDefault(child => child.Name.Equals(segment, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"Init script line {lineNumber}: command '{commandPath}' not found.");
            if (node.NodeType != NodeType.Command)
                throw new InvalidOperationException($"Init script line {lineNumber}: '{commandPath}' is not a command.");
            if (node is InitCommand)
                throw new InvalidOperationException($"Init script line {lineNumber}: init cannot invoke itself.");

            var command = await node.Get() ?? throw new InvalidOperationException($"Init script line {lineNumber}: command '{commandPath}' cannot be opened.");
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
