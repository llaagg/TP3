using System.CommandLine;
using System.CommandLine.Invocation;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using TP3.Agent.Logic.Host;
using TP3.Agent.Logic.Transport;
using TP3.Logic.Templates;
using TP3.Service.Attached;
using TP3.Service.FileSystem;
using TP3.Service.IPC;
using TP3.Service.LLM;
using TP3.Service.Remote;
using TP3.Service.TailScale;
using TP3.Service.Pgp;
using TP3.Service.Incoming;
using TP3.Service.WebDav;

namespace TP3.CLI;

public static class ServerCommandLine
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
        logger.LogInformation("Starting server.");


        logger.LogInformation("Running boot...");
        var boot = BootServices.Load(bootFile,
        [
            ("init-service", true), ("filesystem", true), ("remotes", true), ("llm", true),
            ("attached", false), ("ipc", false), ("tailscale", true), ("pgp", true), ("incoming", true),
            ("webdav", true), ("name-spaces", true)
        ]);
        Boot.Run(boot.InitFile, logger, bindSelf: false);
        var services = new Tp3ServiceProvider([]);
        if (boot.IsEnabled("name-spaces")) services.Add(new NameSpacesService());
        InitService? initService = null;
        if (boot.IsEnabled("init-service"))
        {
            initService = new InitService(boot.InitFile, !boot.IsEnabled("filesystem"));
            services.Add(initService);
        }
        if (boot.IsEnabled("filesystem")) services.Add(new FileSystemService(boot.ConfigDirectory));
        if (boot.IsEnabled("remotes")) services.Add(new RemotesService(logger));
        if (boot.IsEnabled("llm")) services.Add(new LLMService());
        if (boot.IsEnabled("attached") || boot.IsEnabled("ipc"))
            throw new InvalidOperationException("The attached and IPC listeners are disabled; use the Tailscale listener.");
        var pgp = boot.IsEnabled("pgp") ? new PgpService(boot.ConfigDirectory) : null;
        if (pgp is not null) services.Add(pgp);
        var incoming = boot.IsEnabled("incoming") ? new IncomingService() : null;
        if (incoming is not null) services.Add(incoming);
        if (boot.IsEnabled("webdav")) services.Add(new WebDavService(logger: logger));

        if (boot.IsEnabled("tailscale"))
        {
            services.Add(new TailScaleService(logger, pgp ??
                throw new InvalidOperationException("The PGP service must be enabled for Tailscale access."), incoming ??
                throw new InvalidOperationException("Enable service incoming in boot.tp3 for Tailscale access.")));
            logger.LogInformation("Tailscale service added.");
        }

        using var ah = new TP3.Agent.Logic.Agent.Agent(logger,
                    services.Services.ToArray(), new FileSystemServiceConfiguration(boot.ConfigDirectory)
        );

        logger.LogInformation("Initializing agent host...");
        boot.Bind(ah);
        await ah.Init();

        if (initService is not null)
        {
            logger.LogInformation("Running init...");
            await initService.RunInit(Console.Out);
        }

        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            shutdown.TrySetResult();
        };
        Console.CancelKeyPress += onCancel;
        using var sigterm = !OperatingSystem.IsWindows()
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
    }
}
