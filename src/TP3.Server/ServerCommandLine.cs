using System.CommandLine;
using Microsoft.Extensions.Logging;
using TP3.Agent.Logic.Host;
using TP3.Agent.Logic.Transport;
using TP3.Service.Attached;
using TP3.Service.FileSystem;
using TP3.Service.IPC;
using TP3.Service.LLM;
using TP3.Service.Remote;
using TP3.Service.TailScale;

namespace TP3.CLI;

public static class ServerCommandLine
{
    public static Task<int> RunAsync(string[] args, ITP3Logger logger)
    {
        var portOption = new Option<int>(new[] { "--port", "-p" }, () => 5000, "Port to listen on");
        var ipcPortOption = new Option<int?>(new[] { "--ipc-port", "-i" }, () => null, 
        "IPC port to connect to or listen on");
        var tailscalePortOption = new Option<int?>(new[] { "--tailscale-port", "-t" }, () => null, "Tailscale port to connect to or listen on");
        var initFileOption = new Option<string>("--init-file",
            () => Path.Combine(AppContext.BaseDirectory, "init"),
            "Host init script path");
        var bootFileOption = new Option<string>("--boot-file",
            () => Path.Combine(AppContext.BaseDirectory, "boot.tp3"),
            "Host service configuration path");
        var messageArgument = new Argument<string>("message", "Message to send to IPC server");

        var runCommand = new Command("run", "Start the agent host")
        {
            portOption,
            ipcPortOption,
            tailscalePortOption,
            initFileOption,
            bootFileOption
        };
        runCommand.SetHandler(async (int port, int? ipcPort, int? tailscalePort, string initFile, string bootFile) =>
            await ExecuteStart(port, ipcPort, tailscalePort, initFile, bootFile, logger),
            portOption, ipcPortOption, tailscalePortOption, initFileOption, bootFileOption);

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

    private static async Task ExecuteStart(int port, int? ipcPort, int? tailscalePort, string initFile, string bootFile, ITP3Logger logger)
    {
        logger.LogInformation("Starting server.");


        logger.LogInformation("Running boot...");
        var boot = BootServices.Load(bootFile,
        [
            ("init-service", true), ("filesystem", true), ("remotes", true), ("llm", true),
            ("attached", true), ("ipc", false), ("tailscale", true)
        ]);
        var listOfServices = new List<IService>();
        InitService? initService = null;
        if (boot.IsEnabled("init-service"))
        {
            initService = new InitService(Boot.Run(initFile, logger), !boot.IsEnabled("filesystem"));
            listOfServices.Add(initService);
        }
        if (boot.IsEnabled("filesystem")) listOfServices.Add(new FileSystemService());
        if (boot.IsEnabled("remotes")) listOfServices.Add(new RemotesService(logger));
        if (boot.IsEnabled("llm")) listOfServices.Add(new LLMService());
        if (boot.IsEnabled("attached")) listOfServices.Add(new AttachedService(port, logger));

        if (boot.IsEnabled("ipc"))
        {
            var selectedPort = ipcPort ?? TP3Consts.DefaultIPCPort;
            listOfServices.Add(new IpcService(selectedPort, logger));
            logger.LogInformation("IPC service added on port {IpcPort}.", selectedPort);
        }

        if (boot.IsEnabled("tailscale"))
        {
            var selectedPort = tailscalePort ?? TP3Consts.DefaultServerPort;
            listOfServices.Add(new TailScaleService(logger, selectedPort));
            logger.LogInformation("Tailscale service added on port {TailscalePort}.", selectedPort);
        }

        var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                    listOfServices.ToArray()
        );

        logger.LogInformation("Initializing agent host...");
        await ah.Init();
        boot.Bind(ah);

        if (initService is not null)
        {
            logger.LogInformation("Running init...");
            await initService.RunInit(Console.Out);
        }

        logger.LogInformation("Starting agent host...");
        await ah.Start();

        logger.LogInformation("Agent service started. Press Ctrl+C to exit.");
    }
}
