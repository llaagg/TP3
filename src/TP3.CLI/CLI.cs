using System.CommandLine;
using Microsoft.Extensions.Logging;

namespace TP3.CLI;

public static partial class CLI
{
    public static Task<int> RunAsync(string[] args)
    {
        var ipcPortOption = new Option<int>(new[] { "--ipc-port", "-i", "--port", "-p" }, () => 5001, "TP3 server port to connect to");
        var hostOption = new Option<string>("--host", () => "127.0.0.1", "TP3 server address or Tailscale MagicDNS name");
        var bePatientAndWaitForServer = new Option<int>(new[] { "--wait-for-server", "-w" }, () => 60, "Connection timeout in seconds (0 disables the timeout)");
        var path = new Argument<string?>("path", () => null, "Path to walk in the IPC server, segments separated by /");
        var singlePath = new Argument<string>("path", "Absolute or relative TP3 path");
        var commandPath = new Argument<string>("command-path", "TP3 command node path");
        var commandArgs = new Argument<string[]>("args", () => Array.Empty<string>(), "Arguments passed to the command node");
        var enableEmoted = new Option<bool>(new[] { "--enable-emoted", "-e" }, () => true, "Enable emoted output for file and directory types");
        var logLevel = new Option<LogLevel>("log-level", () => LogLevel.Error, "Log level for the CLI");
        var argsArgument = new Argument<string[]>("args", "Arguments to pass to the command being executed");
        var commndFile = new Argument<string>("command-file", "File containing the command to execute in the webdav mounted folder");

        var listCommand = ListCommand(ipcPortOption, hostOption, bePatientAndWaitForServer, path, enableEmoted, logLevel);
        listCommand.AddAlias("ls");

        var readCommand = ReadCommand(ipcPortOption, hostOption, bePatientAndWaitForServer, singlePath, logLevel);
        var runCommand = RunCommand(ipcPortOption, hostOption, bePatientAndWaitForServer, commandPath, commandArgs, logLevel);

        var rootCommand = new RootCommand("TP3 CLI")
        {
            listCommand, // walk and open on dir
            readCommand, // read 
            runCommand,  // run command
            ShellCommand(ipcPortOption, hostOption, bePatientAndWaitForServer, logLevel), // terminal
        };

        rootCommand.SetHandler(() =>
        {
            Console.WriteLine("Specify a command. Use --help for usage details.");
        });

        return rootCommand.InvokeAsync(args);
    }

    private static Command ShellCommand(
        Option<int> ipcPortOption, 
        Option<string> hostOption,
        Option<int> bePatientAndWaitForServer, 
        Option<LogLevel> logLevel)
    {
        var termCommand = new Command("shell", "Start a terminal session with the TP3 server")
        {
            ipcPortOption,
            hostOption,
            bePatientAndWaitForServer,
            logLevel
        };

        termCommand.SetHandler(ExecuteShell, ipcPortOption, hostOption, bePatientAndWaitForServer, logLevel);

        return termCommand;
    }

    private static Command ListCommand(Option<int> ipcPortOption, 
        Option<string> hostOption,
        Option<int> bePatientAndWaitForServer, 
        Argument<string?> path, 
        Option<bool> enableEmoted, 
        Option<LogLevel> logLevel)
    {
        var listCommand = new Command("list", "List the contents of a folder in the TP3 server")
        {
            logLevel,
            ipcPortOption,
            hostOption,
            bePatientAndWaitForServer,
            enableEmoted,
            path,
        };
        listCommand.SetHandler(ExecuteList, ipcPortOption, hostOption, bePatientAndWaitForServer, enableEmoted, logLevel, path);
        return listCommand;
    }
}
