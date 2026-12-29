using System.CommandLine;
using System.CommandLine.Invocation;
using System.Runtime.InteropServices;
using TP3.Logic.Templates;
using TP3.Service.FileSystem;
using TP3.Service.LLM;
using TP3.Service.Remote;
using TP3.Service.TailScale;
using TP3.Service.Pgp;
using TP3.Service.Incoming;
using TP3.Service.WebDav;
using TP3.Service.Attached;
using TP3.Service.IPC;

namespace TP3.CLI;

public static partial class ServerCommandLine
{
    public static Task<int> RunAsync(string[] args, ITP3Logger logger)
    {
        var bootFileOption = new Option<string>("--boot-file",
            () => Path.Combine(AppContext.BaseDirectory, "config", "boot.tp3"),
            "Host service configuration path");

        var runCommand = new Command("run", "Start the agent host")
        {
            bootFileOption
        };
        runCommand.SetHandler(async (InvocationContext context) =>
        {
            try
            {
                await ExecuteStart(context.ParseResult.GetValueForOption(bootFileOption)!, logger);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Server failed.");
                context.ExitCode = 1;
            }
        });

        var rootCommand = new RootCommand("TP3 CLI")
        {
            runCommand
        };

        rootCommand.SetHandler(() =>
        {
            Console.WriteLine("Specify a command. Use --help for usage details.");
        });

        return rootCommand.InvokeAsync(args);
    }

    private static async Task ExecuteStart(string bootFile, ITP3Logger logger)
    {
        var listOfServiceFactories = new List<IServiceDescriptor>
        {
            // bind - command
            new ServiceDescriptor<NameSpacesService>(true, () => new NameSpacesService(),
                "name-spaces"),
            // filesystem service
            new ServiceDescriptor<FileSystemService>(true, () => new FileSystemService(),
                "filesystem"),
            // load init file
            new ServiceDescriptor<InitService>(true,
                () => new InitService(Path.Combine(Path.GetDirectoryName(bootFile)!, "init")),
                "init-service"),

            
            new ServiceDescriptor<PgpService>(true, () => new PgpService(),
                "pgp"),
            new ServiceDescriptor<IncomingService>(true, () => new IncomingService(),
                "incoming"),
            new ServiceDescriptor<TailScaleService>(true, () => new TailScaleService(logger: logger),
                "tailscale"),

            new ServiceDescriptor<RemotesService>(true, () => new RemotesService(logger),
                "remotes"),
            new ServiceDescriptor<LLMService>(true, () => new LLMService(),
                "llm"),
            
            new ServiceDescriptor<WebDavService>(false, () => new WebDavService(logger: logger),
                "webdav"),
            new ServiceDescriptor<AttachedService>(false, () => new AttachedService(logger: logger),
                "attached"),
            new ServiceDescriptor<IpcService>(false, () => new IpcService(logger: logger),
                "ipc") 
        };

        logger.LogInformation("Starting server.");

        var (services, boot) = Boot.ServiceInitizalization(bootFile, logger, listOfServiceFactories);

        using var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                    services.Services.ToArray(),
                    new FileSystemServiceConfiguration(boot.ConfigDirectory)
        );


        logger.LogInformation("Initializing agent host...");
        await ah.Init();

        using PosixSignalRegistration? sigterm =
            await Boot.MainLoop(logger, ah);
    }
}
