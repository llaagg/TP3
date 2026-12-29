using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Runtime.Versioning;
using TP3.Agent.Logic.Agent;
using TP3.Service.FileSystem;

[UnsupportedOSPlatform("browser")]
public class ServerManager : IServerManager
{
    private readonly ITP3Logger logger;
    private readonly string bootFile;
    private readonly List<IServiceDescriptor> serviceFactories;

    public ServerManager(ITP3Logger logger, string bootFile, List<IServiceDescriptor> serviceFactories)
    {
        this.logger = logger;
        this.bootFile = bootFile;
        this.serviceFactories = serviceFactories;
    }

    public Task StartServer()
    {
        var thread = new Thread(async () =>
        {
            await StartServerThread(logger, bootFile, serviceFactories);
        });
        thread.Start();
        return Task.CompletedTask;
    }

    public async Task StartServerCmd()
    {
        string path = "C:\\Work\\Sandbox\\TP3\\publish\\TP3.Server\\TP3.Server.exe";

        var process = new Process();

        process.StartInfo.FileName = path;
        process.StartInfo.Arguments = "run";
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.OutputDataReceived += (sender, args) =>
        {
            logger?.LogInformation("SERVER: " + args.Data);
        };
        process.ErrorDataReceived += (sender, args) =>
        {
            logger?.LogError("SERVER: " + args.Data);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    
    public static async Task StartServerThread(ITP3Logger logger, string bootFile, List<IServiceDescriptor> listOfServiceFactories)
    {
        try
        {
            logger.LogInformation("Starting server.");

            var (services, boot) = Boot.ServiceInitizalization(bootFile, logger, listOfServiceFactories);
            logger.LogInformation("Server services initialized.");

            await TP3.GUI.Maui.MauiProgram.EnsureLocalClientPeerApprovedAsync(boot.ConfigDirectory);

            using var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                        services.Services.ToArray(),
                        new FileSystemServiceConfiguration(boot.ConfigDirectory)
            );

            logger.LogInformation("Initializing agent host...");
            await ah.Init();

            //instead of: await Boot.MainLoop(logger, ah);
            // we go directly... no posix on mobile
            await ah.Start();
            await Task.Delay(Timeout.Infinite);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error starting server: " + ex.Message);
        }
    }

}