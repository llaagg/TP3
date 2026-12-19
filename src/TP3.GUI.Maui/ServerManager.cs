using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Runtime.Versioning;
using TP3.Agent.Logic.Agent;

[UnsupportedOSPlatform("browser")]
public class ServerManager : IServerManager
{
    private readonly ITP3Logger logger;
    private readonly Tp3ServiceProvider services;
    private readonly BootServices boot;

    public ServerManager(ITP3Logger logger, Tp3ServiceProvider services, BootServices boot)
    {
        this.logger = logger;
        this.services = services;
        this.boot = boot;
    }

    public async Task StartServer()
    {
        await StartServerTask(this.services.Services.ToArray());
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

    
	public async Task StartServerTask(IService[]? services)
	{
        Thread thread = new Thread(async () =>
        {
            await StartServerThread(logger, services, boot);
        });
        thread.Start();
	}

    public static async Task StartServerThread(ITP3Logger? logger = null, IService[]? services = null, BootServices? boot = null)
    {
        try
        {
            var config = boot is null ? null : new TP3.Service.FileSystem.FileSystemServiceConfiguration(boot.ConfigDirectory);
            var ah = new Agent(logger, services, config);

            logger?.LogInformation("Initializing agent host...");
            boot?.Bind(ah);
            await ah.Init();

            var init = services?.OfType<InitService>().SingleOrDefault();
            if (init is not null)
            {
                using var output = new StringWriter();
                await init.RunInit(output);
                if (output.GetStringBuilder().Length > 0)
                    logger?.LogInformation("Init output: {Output}", output.ToString());
            }

            logger?.LogInformation("Starting agent host...");
            await ah.Start();
        }
        catch (Exception ex)
        {
            logger?.LogError("Error starting server: " + ex.Message);
        }
    }

}