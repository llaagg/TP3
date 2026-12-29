using TP3.Protocol;

namespace TP3.Service.Pgp;

class InitializeCommand(PgpService service) : BaseControlCommand
{
    

    public override string Name => "init";

    protected override async Task HandleStreamCommand(Stream input, Stream output)
    {
        using var reader = new StreamReader(input, leaveOpen: true);
        var userId = (await reader.ReadToEndAsync()).Trim();
        var created = await service.Initialize(userId);
        using var writer = new StreamWriter(output, leaveOpen: true);
        await writer.WriteAsync(created ? "PGP initialized." : "PGP already initialized.");
    }
}
