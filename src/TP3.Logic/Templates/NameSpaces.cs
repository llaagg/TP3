using System.Text.Json;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Logic.Templates;

internal class NameSpaces : BaseDirectoryNode, IService
{
    public NameSpaces(IAgent agent) : base()
    {
        this.Meta(MetaField.Description, "Manage the agent's shared namespace.");
        var control = new BaseDirectoryNode("control");
        control.AddChild(new BindCommand(agent)
            .Meta(MetaField.Description,
                "Bind an existing TP3 file or directory to another absolute path in the shared namespace. " +
                "Missing destination directories are created; an existing destination is replaced and must have a compatible type. " +
                "Input: source and destination paths separated by whitespace. Paths containing spaces may be JSON-quoted. " +
                "Output: Bind complete.")
            .Meta(MetaField.Arguments, "<source> <destination>")
            .Meta(MetaField.SampleOutput, "Bind complete."));
        this.AddMetaNodes(control);
        AddChild(control);
        AddChild(new Templates());
    }

    public Task Init(IAgent me) => Task.CompletedTask;
    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    private sealed class BindCommand(IAgent agent) : BaseControlParamsArgsCommand
    {
        public override string Name => "bind";

        protected override async Task HandleParamsArgsCommand(Stream output, params string[]? args)
        {
            if (args is null || args.Length != 2)
                throw new ArgumentException("Bind requires a source and destination path.");
            var trunk = agent.GetTrunk() as Trunk
                ?? throw new InvalidOperationException("The agent does not support shared namespace bindings.");
            trunk.Bind(args[0], args[1]);
            using var writer = new StreamWriter(output, leaveOpen: true) { AutoFlush = true };
            await writer.WriteAsync("Bind complete.\n");
        }

        protected override string[] ParseArgs(string input)
        {
            var result = new List<string>();
            var i = 0;
            while (i < input.Length)
            {
                if (char.IsWhiteSpace(input[i]))
                {
                    i++;
                    continue;
                }

                var start = i;
                if (input[i] == '"')
                {
                    i++;
                    while (i < input.Length && input[i] != '"')
                    {
                        if (input[i] == '\\') i++;
                        i++;
                    }
                    if (i >= input.Length)
                        throw new ArgumentException("Unterminated quoted path.");
                    i++;
                    if (i < input.Length && !char.IsWhiteSpace(input[i]))
                        throw new ArgumentException("Quoted paths must be separated by whitespace.");
                    result.Add(JsonSerializer.Deserialize<string>(input[start..i])
                        ?? throw new ArgumentException("Path cannot be null."));
                }
                else
                {
                    while (i < input.Length && !char.IsWhiteSpace(input[i])) i++;
                    result.Add(input[start..i]);
                }
            }
            return result.ToArray();
        }
    }
}
