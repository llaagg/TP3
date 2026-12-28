using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;
using TP3.Protocol.Crud;

namespace TP3.Logic.Templates;

public class NameSpacesService : BaseDirectoryNode, IService
{
    private IAgent? agent;

    public NameSpacesService() : base("name-spaces")
    {
        this.Meta(MetaField.Description, "Manage namespace bindings.");
        var control = new BaseDirectoryNode("control");
        control.AddChild(new BindCommand(() => agent?.GetTrunk() as Trunk
                ?? throw new InvalidOperationException("The agent does not support namespace bindings."))
            .Meta(MetaField.Description,
                "Bind an existing TP3 file or directory to another absolute path in the session namespace " +
                "(or the shared namespace when run locally by the agent). " +
                "Missing destination directories are created; an existing destination is replaced and must have a compatible type. " +
                "Input: source and destination paths followed by optional ro or rw (default rw). Paths may be double-quoted with backslash escapes. " +
                "Output: Bind complete.")
            .Meta(MetaField.Arguments, "<source> <destination> [ro|rw]")
            .Meta(MetaField.SampleOutput, "Bind complete."));
        this.AddMetaNodes(control);
        AddChild(control);
        AddChild(new Templates());
    }

    public Task Init(IAgent me)
    {
        agent = me;
        return Task.CompletedTask;
    }
    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    internal sealed class BindCommand(Func<Trunk> getNamespace) : BaseControlParamsArgsCommand
    {
        public override string Name => "bind";

        protected override async Task HandleParamsArgsCommand(Stream output, params string[]? args)
        {
            if (args is null || args.Length is < 2 or > 3)
                throw new ArgumentException("Bind requires a source, destination and optional ro or rw.");
            var writable = args.Length == 2 ? true : args[2] switch
            {
                "ro" => false,
                "rw" => true,
                _ => throw new ArgumentException("Bind mode must be ro or rw.")
            };
            getNamespace().Bind(args[0], args[1], writable);
            using var writer = new StreamWriter(output, leaveOpen: true) { AutoFlush = true };
            await writer.WriteAsync("Bind complete.\n");
        }

        protected override string[] ParseArgs(string input) => TP3PathArguments.Parse(input);
    }
}
