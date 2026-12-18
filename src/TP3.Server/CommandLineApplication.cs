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

public static class CommandLineApplication
{
    public static Task<int> RunAsync(string[] args, ITP3Logger logger)
    {
        var portOption = new Option<int>(new[] { "--port", "-p" }, () => 5000, "Port to listen on");
        var ipcPortOption = new Option<int?>(new[] { "--ipc-port", "-i" }, () => null, 
        "IPC port to connect to or listen on");
        var tailscalePortOption = new Option<int?>(new[] { "--tailscale-port", "-t" }, () => null, "Tailscale port to connect to or listen on");
        var bootFileOption = new Option<string>("--boot-file",
            () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TP3", "boot"),
            "Bootstrap file containing the configuration directory path");
        var messageArgument = new Argument<string>("message", "Message to send to IPC server");

        var runCommand = new Command("run", "Start the agent host")
        {
            portOption,
            ipcPortOption,
            tailscalePortOption,
            bootFileOption
        };
        runCommand.SetHandler(async (int port, int? ipcPort, int? tailscalePort, string bootFile) =>
            await ExecuteStart(port, ipcPort, tailscalePort, bootFile, logger),
            portOption, ipcPortOption, tailscalePortOption, bootFileOption);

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

    private static async Task ExecuteStart(int port, int? ipcPort, int? tailscalePort, string bootFile, ITP3Logger logger)
    {
        logger.LogInformation("Starting server.");


        var initService = new InitService(bootFile);
        var listOfServices = new List<IService>()
        {
            initService,
            new FileSystemService(),
            new RemotesService(logger),
            new LLMService(),
            //new IpcService(ipcPort, logger),
            //new TailScaleService(logger, tailscalePort),
            new AttachedService(port, logger),
        };

        if(ipcPort.HasValue)
        {
            listOfServices.Add(new IpcService(ipcPort.Value, logger));
            logger.LogInformation("IPC service added on port {IpcPort}.", ipcPort.Value);
        }

        if(tailscalePort.HasValue)
        {
            listOfServices.Add(new TailScaleService(logger, tailscalePort.Value));
            logger.LogInformation("Tailscale service added on port {TailscalePort}.", tailscalePort.Value);
        }

        var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                    listOfServices.ToArray()
        );

        logger.LogInformation("Initializing agent host...");
        await ah.Init();

        logger.LogInformation("Running boot...");
        await initService.RunBoot();
        logger.LogInformation("Running init...");
        await initService.RunInit(Console.Out);

        logger.LogInformation("Starting agent host...");
        await ah.Start();

        logger.LogInformation("Agent service started. Press Ctrl+C to exit.");
    }
}
