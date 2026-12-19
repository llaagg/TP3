using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Runtime.Versioning;
using TP3.Agent.Logic.Agent;

[UnsupportedOSPlatform("browser")]
public class ServerManager : IServerManager
{
    private readonly ITP3Logger logger;
    private readonly IService[] services;
    private readonly BootServices boot;

    public ServerManager(ITP3Logger logger, IEnumerable<IService> services, BootServices boot)
    {
        this.logger = logger;
        this.services = services.ToArray();
        this.boot = boot;
    }

    public async Task StartServer()
    {
        await StartServerTask(this.services);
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
            var ah = new Agent(logger, services);

            logger?.LogInformation("Initializing agent host...");
            await ah.Init();
            boot?.Bind(ah);

            logger?.LogInformation("Starting agent host...");
            await ah.Start();
        }
        catch (Exception ex)
        {
            logger?.LogError("Error starting server: " + ex.Message);
        }
    }

}