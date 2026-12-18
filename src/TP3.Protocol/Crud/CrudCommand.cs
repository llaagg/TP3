using TP3.Interfaces;
using TP3.Protocol.Base;

namespace TP3.Protocol.Crud;

public enum CrudOperation
{
    Create,
    Read,
    Update,
    Delete,
    Search
}

public sealed record CrudDoc(string Description, string Arguments, string SampleOutput);

public interface ICrudHandler
{
    CrudDoc Describe(CrudOperation operation);

    /// <summary>Executes an operation on the node identified by <paramref name="id"/> (path segments); returns the response text.</summary>
    Task<string> Execute(CrudOperation operation, string[] id, string body);
}

/// <summary>
/// Input: first line is the id, a "/" separated path (empty for the service root); the remaining lines are the body.
/// </summary>
public sealed class CrudCommand(CrudOperation operation, ICrudHandler handler) : BaseControlCommand
{
    public override string Name => operation.ToString().ToLowerInvariant();

    protected override async Task HandleStreamCommand(Stream input, Stream output)
    {
        using var reader = new StreamReader(input, leaveOpen: true);
        var id = await reader.ReadLineAsync();
        var body = await reader.ReadToEndAsync();
        var result = await handler.Execute(operation, TP3Path.Split(id), body);
        await using var writer = new StreamWriter(output, leaveOpen: true) { AutoFlush = true };
        await writer.WriteAsync(result);
    }
}

public static class CrudExtensions
{
    public static void AddCrudNodes(this BaseDirectoryNode control, ICrudHandler handler)
    {
        foreach (var operation in Enum.GetValues<CrudOperation>())
        {
            var doc = handler.Describe(operation);
            var command = new CrudCommand(operation, handler);
            command.Meta(Base.MetaField.Description, doc.Description)
                .Meta(Base.MetaField.Arguments, doc.Arguments)
                .Meta(Base.MetaField.SampleOutput, doc.SampleOutput);
            control.AddChild(command);
        }
    }
}
