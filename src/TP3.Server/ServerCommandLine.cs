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
            runCommand,
            PeerAccessCommand(logger)
        };

        rootCommand.SetHandler(() =>
        {
            Console.WriteLine("Specify a command. Use --help for usage details.");
        });

        return rootCommand.InvokeAsync(args);
    }

    private static Command PeerAccessCommand(ITP3Logger logger)
    {
        var bootFile = new Option<string>("--boot-file",
            () => Path.Combine(AppContext.BaseDirectory, "config", "boot.tp3"),
            "Host service configuration path");
        var access = new Command("access", "Manage peer approvals");
        access.AddGlobalOption(bootFile);

        var list = new Command("list", "List pending and approved peers");
        list.SetHandler((InvocationContext context) => Execute(context, registry =>
        {
            foreach (var peer in registry.List())
            {
                var template = peer.Template switch
                {
                    PeerTemplate.Min => "min",
                    PeerTemplate.ReadOnly => "ro",
                    null => "-",
                    _ => throw new InvalidDataException("Unsupported peer template.")
                };
                Console.WriteLine($"{peer.Fingerprint} {peer.Status.ToString().ToLowerInvariant()} {template} {peer.RequestedAt:O}");
            }
        }));
        access.AddCommand(list);
        var fingerprintCommand = new Command("fingerprint", "Show the server PGP fingerprint");
        fingerprintCommand.SetHandler(async (InvocationContext context) =>
        {
            try
            {
                var path = Path.GetFullPath(context.ParseResult.GetValueForOption(bootFile)!);
                using var identity = new PgpService(Path.GetDirectoryName(path)!);
                await identity.EnsureInitializedAsync();
                Console.WriteLine(PeerApprovalRegistry.GetFingerprint(identity.PublicKey));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unable to read server fingerprint.");
                context.ExitCode = 1;
            }
        });
        access.AddCommand(fingerprintCommand);
        access.AddCommand(ChangeCommand("approve", "Approve a pending fingerprint", needsTemplate: true,
            (registry, fingerprint, template) => registry.Approve(fingerprint, template!.Value)));
        access.AddCommand(ChangeCommand("template", "Change an approved peer's template", needsTemplate: true,
            (registry, fingerprint, template) => registry.ChangeTemplate(fingerprint, template!.Value)));
        access.AddCommand(ChangeCommand("reject", "Reject a pending fingerprint", needsTemplate: false,
            (registry, fingerprint, _) => registry.Reject(fingerprint)));
        access.AddCommand(ChangeCommand("revoke", "Revoke an approved fingerprint", needsTemplate: false,
            (registry, fingerprint, _) => registry.Revoke(fingerprint)));
        return access;

        Command ChangeCommand(string name, string description, bool needsTemplate,
            Action<PeerApprovalRegistry, string, PeerTemplate?> action)
        {
            var fingerprint = new Argument<string>("fingerprint", "Full PGP public-key fingerprint");
            var template = new Argument<string>("template", "Access template: min or ro");
            var command = new Command(name, description) { fingerprint };
            if (needsTemplate)
                command.AddArgument(template);
            command.SetHandler((InvocationContext context) => Execute(context, registry =>
            {
                PeerTemplate? selected = needsTemplate
                    ? context.ParseResult.GetValueForArgument(template) switch
                    {
                        "min" => PeerTemplate.Min,
                        "ro" => PeerTemplate.ReadOnly,
                        _ => throw new ArgumentException("Template must be min or ro.")
                    }
                    : null;
                action(registry, context.ParseResult.GetValueForArgument(fingerprint), selected);
            }));
            return command;
        }

        void Execute(InvocationContext context, Action<PeerApprovalRegistry> action)
        {
            try
            {
                var path = Path.GetFullPath(context.ParseResult.GetValueForOption(bootFile)!);
                var registry = new PeerApprovalRegistry(Path.GetDirectoryName(path)!);
                action(registry);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Peer access command failed.");
                context.ExitCode = 1;
            }
        }
    }

    private static async Task ExecuteStart(string bootFile, ITP3Logger logger)
    {
        logger.LogInformation("Starting server.");


        logger.LogInformation("Running boot...");
        var boot = BootServices.Load(bootFile,
        [
            ("init-service", true), ("filesystem", true), ("remotes", true), ("llm", true),
            ("attached", false), ("ipc", false), ("tailscale", true), ("pgp", true),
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
        if (boot.IsEnabled("webdav")) services.Add(new WebDavService(logger: logger));

        if (boot.IsEnabled("tailscale"))
        {
            services.Add(new TailScaleService(logger, pgp ??
                throw new InvalidOperationException("The PGP service must be enabled for Tailscale access.")));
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
