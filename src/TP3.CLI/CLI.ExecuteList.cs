using System.CommandLine;
using Microsoft.Extensions.Logging;
using TP3.Messages;
using TP3.Protocol;
using TP3.Protocol.Client;

namespace TP3.CLI;

public static partial class CLI
{

    private static async Task ExecuteList(int ipcPort, string host, int waitForServer, bool enableEmoted, LogLevel logLevel, string? path, bool appendDirectorySlash)
    {
        var logger = InitilizeLogger(logLevel);
        if(enableEmoted)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
        }

        logger.LogInformation("Connecting to TP3 server at {Host}:{Port}", host, ipcPort);
        var ipcClient = CreateAuthenticatedClient(ipcPort, logger, waitForServer, host);
        await ipcClient.ConnectAsync();
        try
        {
            var attachResponse = await ipcClient.Attach(logger).ConfigureAwait(false);
            attachResponse.ThrowIfError();
            var tag = attachResponse?.Tag;

            logger.LogInformation("Preparing to send list request for path: {Path}", path ?? "/");
            var walkRequest = new TP3WalkRequest();
            var segments = SplitPathSegments(path ?? string.Empty);
            if(segments.Length > 0)
            {
                walkRequest.Path.Add(segments);
            }
            var walkResponse1 = await ipcClient.SendAndWaitOne(new TP3Message()
            {
                Tag = tag,
                WalkRequest = walkRequest
            }, logger).ConfigureAwait(false);
            walkResponse1.ThrowIfError();

            var openResponse = await ipcClient.SendAndWaitOne(new TP3Message()
            {
                Tag = tag,
                OpenRequest = new TP3OpenRequest()
            }, logger).ConfigureAwait(false);
            openResponse.ThrowIfError();

            if(openResponse?.Tag is null)
            {
                throw new InvalidOperationException("Failed to open directory for listing.");
            }

            foreach (var item in ipcClient.ReadDirectory(openResponse, logger))
            {
                var name = FormatListName(item.Name, item.Info.NodeType, appendDirectorySlash);
                if(enableEmoted)
                {
                    var empote = item.Info.NodeType == NodeType.Directory ? "📁" : "📄";
                    Console.WriteLine($"{empote} {name}");
                }
                else
                {
                    Console.WriteLine(name);
                }

            }
        }

        finally
        {
            await ipcClient.DisconnectAsync().ConfigureAwait(false);
        }
    }
    internal static string FormatListName(string name, NodeType nodeType, bool appendDirectorySlash) =>
        appendDirectorySlash && nodeType == NodeType.Directory ? name + "/" : name;
    
    

    


    

}
