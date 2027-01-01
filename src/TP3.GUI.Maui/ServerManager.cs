using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Runtime.Versioning;
using TP3.Agent.Logic.Agent;
using TP3.Interfaces;
using TP3.Service.FileSystem;

[UnsupportedOSPlatform("browser")]
public class ServerManager : IServerManager
{
    private readonly ITP3Logger logger;
    private readonly string bootFile;
    private readonly List<IServiceDescriptor> serviceFactories;
    private readonly TaskCompletionSource<IAgent> agentReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ServerManager(ITP3Logger logger, string bootFile, List<IServiceDescriptor> serviceFactories)
    {
        this.logger = logger;
        this.bootFile = bootFile;
        this.serviceFactories = serviceFactories;
    }

    public Task StartServer()
    {
        _ = Task.Run(StartServerThread);
        return Task.CompletedTask;
    }

    public Task<IAgent> GetAgentAsync() => agentReady.Task;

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

    
    private async Task StartServerThread()
    {
        try
        {
            logger.LogInformation("Starting server.");

            var (services, boot) = Boot.ServiceInitizalization(bootFile, logger, serviceFactories);
            logger.LogInformation("Server services initialized.");

            using var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                        services.Services.ToArray(),
                        new FileSystemServiceConfiguration(boot.ConfigDirectory)
            );

            logger.LogInformation("Initializing agent host...");
            await ah.Init();

            //instead of: await Boot.MainLoop(logger, ah);
            // we go directly... no posix on mobile
            try
            {
                await ah.Start();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Server services failed to start; local access remains available.");
            }
            agentReady.TrySetResult(ah);
            await Task.Delay(Timeout.Infinite);
        }
        catch (Exception ex)
        {
            agentReady.TrySetException(ex);
            logger.LogError(ex, "Error starting server: " + ex.Message);
        }
    }

}