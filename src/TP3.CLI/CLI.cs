using System.CommandLine;
using System.CommandLine.Invocation;
using Microsoft.Extensions.Logging;
using TP3.Service.Pgp;

namespace TP3.CLI;

public static partial class CLI
{
    public static Task<int> RunAsync(string[] args)
        => RunAsync(args, Path.Combine(AppContext.BaseDirectory, "tp3-cli-profiles.json"));

    internal static Task<int> RunAsync(string[] args, string profilePath)
    {
        var profiles = new ProfileStore(profilePath);
        var ipcPortOption = new Option<int>(new[] { "--ipc-port", "-i", "--port", "-p" }, () => 5000, "TP3 server port to connect to");
        var hostOption = new Option<string>("--host", () => "127.0.0.1", "TP3 server address or Tailscale MagicDNS name");
        var profileOption = new Option<string?>("--profile", "Use a named connection profile for this invocation");
        var bePatientAndWaitForServer = new Option<int>(new[] { "--wait-for-server", "-w" }, () => 60, "Connection timeout in seconds (0 disables the timeout)");
        var path = new Argument<string?>("path", () => null, "Path to walk in the IPC server, segments separated by /");
        var singlePath = new Argument<string>("path", "Absolute or relative TP3 path");
        var commandPath = new Argument<string>("command-path", "TP3 command node path");
        var commandArgs = new Argument<string[]>("args", () => Array.Empty<string>(), "Arguments passed to the command node");
        var enableEmoted = new Option<bool>(new[] { "--enable-emoted", "-e" }, () => true, "Enable emoted output for file and directory types");
        var appendDirectorySlash = new Option<bool>("--append-directory-slash", "Append / to directory names");
        var logLevel = new Option<LogLevel>("log-level", () => LogLevel.Error, "Log level for the CLI");
        var argsArgument = new Argument<string[]>("args", "Arguments to pass to the command being executed");
        var commndFile = new Argument<string>("command-file", "File containing the command to execute in the webdav mounted folder");

        var listCommand = ListCommand(ipcPortOption, hostOption, profileOption, profiles, bePatientAndWaitForServer, path, enableEmoted, appendDirectorySlash, logLevel);
        listCommand.AddAlias("ls");

        var readCommand = ReadCommand(ipcPortOption, hostOption, profileOption, profiles, bePatientAndWaitForServer, singlePath, logLevel);
        var runCommand = RunCommand(ipcPortOption, hostOption, profileOption, profiles, bePatientAndWaitForServer, commandPath, commandArgs, logLevel);

        var rootCommand = new RootCommand("TP3 CLI")
        {
            listCommand, // walk and open on dir
            readCommand, // read 
            runCommand,  // run command
            ShellCommand(ipcPortOption, hostOption, profileOption, profiles, bePatientAndWaitForServer, logLevel), // terminal
            ProfileCommand(profiles, hostOption, ipcPortOption),
            CompletionCommand(),
            IdentityCommand(),
        };
        rootCommand.AddGlobalOption(ipcPortOption);
        rootCommand.AddGlobalOption(hostOption);
        rootCommand.AddGlobalOption(profileOption);
        rootCommand.AddGlobalOption(bePatientAndWaitForServer);

        rootCommand.SetHandler(() =>
        {
            Console.WriteLine("Specify a command. Use --help for usage details.");
        });

        return rootCommand.InvokeAsync(args);
    }

    private static Command IdentityCommand()
    {
        var command = new Command("identity", "Show the local PGP identity fingerprint");
        command.SetHandler(async () =>
        {
            using var identity = new PgpService(PgpClientAuthenticator.IdentityDirectoryFromEnvironment());
            await identity.EnsureInitializedAsync();
            Console.WriteLine(PeerApprovalRegistry.GetFingerprint(identity.PublicKey));
        });
        return command;
    }

    private static Command CompletionCommand()
    {
        var type = new Option<string>("--type", "Shell type") { IsRequired = true };
        type.FromAmong("bash");
        var command = new Command("completion", "Print a shell completion script") { type };
        command.SetHandler(() =>
        {
            using var stream = typeof(CLI).Assembly.GetManifestResourceStream("TP3.CLI.BashCompletion")
                ?? throw new InvalidOperationException("The Bash completion script is missing.");
            using var reader = new StreamReader(stream);
            Console.Write(reader.ReadToEnd());
        });
        return command;
    }

    private static Command ShellCommand(
        Option<int> ipcPortOption, 
        Option<string> hostOption,
        Option<string?> profileOption,
        ProfileStore profiles,
        Option<int> bePatientAndWaitForServer, 
        Option<LogLevel> logLevel)
    {
        var termCommand = new Command("shell", "Start a terminal session with the TP3 server")
        {
            logLevel
        };

        termCommand.SetHandler(async (InvocationContext context) =>
        {
            var (host, port) = ResolveConnection(context, profiles, profileOption, hostOption, ipcPortOption);
            await ExecuteShell(port, host, context.ParseResult.GetValueForOption(bePatientAndWaitForServer), context.ParseResult.GetValueForOption(logLevel));
        });

        return termCommand;
    }

    private static Command ListCommand(Option<int> ipcPortOption, 
        Option<string> hostOption,
        Option<string?> profileOption,
        ProfileStore profiles,
        Option<int> bePatientAndWaitForServer, 
        Argument<string?> path, 
        Option<bool> enableEmoted, 
        Option<bool> appendDirectorySlash,
        Option<LogLevel> logLevel)
    {
        var listCommand = new Command("list", "List the contents of a folder in the TP3 server")
        {
            logLevel,
            enableEmoted,
            appendDirectorySlash,
            path,
        };
        listCommand.SetHandler(async (InvocationContext context) =>
        {
            var (host, port) = ResolveConnection(context, profiles, profileOption, hostOption, ipcPortOption);
            await ExecuteList(port, host, context.ParseResult.GetValueForOption(bePatientAndWaitForServer),
                context.ParseResult.GetValueForOption(enableEmoted), context.ParseResult.GetValueForOption(logLevel),
                context.ParseResult.GetValueForArgument(path), context.ParseResult.GetValueForOption(appendDirectorySlash));
        });
        return listCommand;
    }

    private static (string Host, int Port) ResolveConnection(
        InvocationContext context, ProfileStore profiles, Option<string?> profileOption,
        Option<string> hostOption, Option<int> portOption)
    {
        var result = context.ParseResult;
        var profile = profiles.Resolve(result.GetValueForOption(profileOption));
        var host = result.FindResultFor(hostOption) is { IsImplicit: false }
            ? result.GetValueForOption(hostOption)!
            : profile?.Host ?? result.GetValueForOption(hostOption)!;
        var port = result.FindResultFor(portOption) is { IsImplicit: false }
            ? result.GetValueForOption(portOption)
            : profile?.Port ?? result.GetValueForOption(portOption);
        return (host, port);
    }
}
