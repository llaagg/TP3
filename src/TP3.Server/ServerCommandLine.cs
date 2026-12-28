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


    public static List<IServiceDescriptor> ServiceFactories { get; private set; } =
        new List<IServiceDescriptor>();


    public static string InitFile { get; private set; }

    public static (Tp3ServiceProvider, BootServices Boot) ServiceInitizalization(string bootFile,
        ITP3Logger logger)
    {   
        var listOfServiceFactories = new List<IServiceDescriptor>
        {
            new ServiceDescriptor<InitService>(true,
                () => new InitService(Path.Combine(Path.GetDirectoryName(bootFile)!, "init"), false),
                "init-service"),
            new ServiceDescriptor<FileSystemService>(true, () => new FileSystemService(Path.GetDirectoryName(bootFile)!),
                "filesystem"),
            new ServiceDescriptor<PgpService>(true, () => new PgpService(Path.GetDirectoryName(bootFile)!),
                "pgp"),
            new ServiceDescriptor<IncomingService>(true, () => new IncomingService(),
                "incoming"),
            new ServiceDescriptor<NameSpacesService>(true, () => new NameSpacesService(),
                "name-spaces"),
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

        var availbleServiceName = 
            listOfServiceFactories.Select(f => (Name: f.ServiceName, Enabled:f.DefaultEnabled)).ToList();

        var bootResult = Boot.Load(bootFile, availbleServiceName);

        InitFile = bootResult.InitFile;
        Boot.Run(bootResult.InitFile, logger);

        var enabledServices = listOfServiceFactories
            .Where(f => bootResult.IsEnabled(f.ServiceName))
            .Select(f => f.Create())
            .ToArray();

        var services = new Tp3ServiceProvider(enabledServices);

        return (services, bootResult);
    }

    private static async Task ExecuteStart(string bootFile, ITP3Logger logger)
    {
        logger.LogInformation("Starting server.");
        logger.LogInformation("Running boot...");

        var (services, boot) = ServiceInitizalization(bootFile, logger);

        using var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                    services.Services.ToArray(),
                    new FileSystemServiceConfiguration(boot.ConfigDirectory)
        );

        logger.LogInformation("Initializing agent host...");
        boot.Bind(ah);
        await ah.Init();

        var initService = services.Services.FirstOrDefault(s => s is InitService) as InitService;
        if (initService is not null)
        {
            logger.LogInformation("Running init...");
            await initService.RunInit(Console.Out);
        }

        using PosixSignalRegistration? sigterm =
            await MainLoop(logger, ah);

    }

    private static async Task<PosixSignalRegistration?> MainLoop(ITP3Logger logger, Agent.Logic.Agent.Agent ah)
    {
        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            shutdown.TrySetResult();
        };
        Console.CancelKeyPress += onCancel;
        var sigterm = !OperatingSystem.IsWindows()
                    ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                    {
                        context.Cancel = true;
                        shutdown.TrySetResult();
                    })
                    : null;

        try
        {
            logger.LogInformation("Starting agent host...");
            await ah.Start();
            logger.LogInformation("Agent services started; listeners may still be connecting. Press Ctrl+C to exit.");
            await shutdown.Task;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            await ah.Stop();
        }

        return sigterm;
    }
}
