using System.Text;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;

public class InitService : BaseDirectoryNode, IService
{
    private readonly string initFile;
    private readonly bool skipFileSystemInitBind;
    private IAgent? agent;

    public InitService(string? initFile = null, bool skipFileSystemInitBind = false) : base("init-service")
    {
        this.initFile = Path.GetFullPath(initFile ?? Path.Combine(AppContext.BaseDirectory, "init"));
        this.skipFileSystemInitBind = skipFileSystemInitBind;
        this.Meta(MetaField.Description, "Load and run the initialization script. Use control/meta-get to inspect command documentation.");
        var control = new BaseDirectoryNode("control");
        control.Meta(MetaField.Description, "Startup commands. Write input, then read the response to execute.");
        control.AddChild(new InitCommand(this)
            .Meta(MetaField.Description,
                "Execute the host init script selected by boot, available at /config/init when config is bound. " +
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

    public async Task RunInit(TextWriter output)
    {
        var currentAgent = agent ?? throw new InvalidOperationException("Init service must be initialized before init.");
        using var reader = new StringReader(await File.ReadAllTextAsync(initFile, new UTF8Encoding(false, true)));
        var lineNumber = 0;
        while (await reader.ReadLineAsync() is { } line)
        {
            lineNumber++;
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith('#')) continue;
            if (skipFileSystemInitBind && text == $"bind {TP3PathArguments.Escape(TP3.Service.FileSystem.FileSystemService.ToServicePath(initFile))} /config/init")
                continue;
            var separator = text.IndexOfAny([' ', '\t']);
            var commandPath = separator < 0 ? text : text[..separator];
            var arguments = separator < 0 ? "" : text[(separator + 1)..].TrimStart();
            var segments = TP3Path.Split(commandPath == "bind" ? "/services/name-spaces/control/bind" : commandPath);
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
