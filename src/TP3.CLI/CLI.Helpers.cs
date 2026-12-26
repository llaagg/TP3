using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using TP3.Messages;
using TP3.Protocol.Client;
using TP3.Service.Pgp;

namespace TP3.CLI;

public static partial class CLI
{
    private static TP3Client CreateAuthenticatedClient(int port, ITP3Logger logger, int timeout, string host)
    {
        var pin = Environment.GetEnvironmentVariable("TP3_SERVER_FINGERPRINT");
        var identityDirectory = PgpClientAuthenticator.IdentityDirectoryFromEnvironment();
        var knownHosts = new KnownHosts(identityDirectory);
        var authenticator = new PgpClientAuthenticator(identityDirectory, (fingerprint, cancellationToken) =>
        {
            if (!string.IsNullOrWhiteSpace(pin) && !fingerprint.Equals(pin, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Server fingerprint does not match TP3_SERVER_FINGERPRINT.");
            return knownHosts.ConfirmAsync(host, fingerprint, token =>
                string.IsNullOrWhiteSpace(pin)
                    ? ConfirmServerFingerprintAsync(host, port, fingerprint, Console.In, Console.Error,
                        Console.IsInputRedirected, token)
                    : Task.FromResult(true), cancellationToken);
        });
        return new(port, logger, timeout, host, authenticator);
    }

    internal static async Task<bool> ConfirmServerFingerprintAsync(string host, int port, string fingerprint,
        TextReader input, TextWriter output, bool inputRedirected, CancellationToken cancellationToken)
    {
        if (inputRedirected)
            throw new InvalidOperationException("Interactive fingerprint confirmation requires a terminal. Set TP3_SERVER_FINGERPRINT for non-interactive use.");
        await output.WriteLineAsync($"Server {host}:{port} PGP fingerprint: {fingerprint}");
        await output.WriteLineAsync("Verify this fingerprint through a trusted channel before approving.");
        await output.WriteAsync("Approve connection? [Y/n] ");
        await output.FlushAsync(cancellationToken);
        var answer = await input.ReadLineAsync(cancellationToken);
        return answer is not null && (string.IsNullOrWhiteSpace(answer) ||
            answer.Trim().Equals("y", StringComparison.OrdinalIgnoreCase) ||
            answer.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase));
    }

    public static ITP3Logger InitilizeLogger(LogLevel logLevel)
    {
        var loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
        {
            var minloglevel = (Microsoft.Extensions.Logging.LogLevel)logLevel;
            builder
                .AddSimpleConsole(options =>
                {
                    options.SingleLine = true;
                    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff ";
                })
                .SetMinimumLevel(minloglevel);
        });

        var logger = loggerFactory.CreateLogger(Assembly.GetExecutingAssembly().GetName().Name!);
        return new TP3Logger(logger);
    }
    
    public static async Task<TP3Message?> Attach(this TP3Client ipcClient, ITP3Logger logger)
    {
        var attachRequest = new TP3Message()
        {
            Tag = Guid.NewGuid().ToString("N").Substring(0, 8),
            AttachRequest = new TP3AttachRequest()
        };
        var attachResponse = await ipcClient.SendAndWaitOne(attachRequest, logger).ConfigureAwait(false);

        return attachResponse;
    }
    public static async Task<TP3Message?> Walk(this TP3Client ipcClient, string? tag, string[] path, ITP3Logger logger)
    {
        var walkRequest = new TP3Message()
        {
            Tag = tag ,
            WalkRequest = new TP3WalkRequest()
            {
                NewTag = Guid.NewGuid().ToString("N").Substring(0, 8),
                Path = { path }
            }
        };
        var walkResponse = await ipcClient.SendAndWaitOne(walkRequest, logger).ConfigureAwait(false);

        return walkResponse;
    }
    
    public static async Task<TP3Message?> Write(this TP3Client ipcClient, string? tag, byte[] data, ITP3Logger logger)
    {
        var writeRequest = new TP3Message()
        {
            Tag = tag ,
            WriteRequest = new TP3WriteRequest()
            {
                Data =  Google.Protobuf.ByteString.CopyFrom(data)
            }
        };
        var writeResponse = await ipcClient.SendAndWaitOne(writeRequest, logger).ConfigureAwait(false);

        return writeResponse;
    }

    public static async Task<TP3Message?> Open(this TP3Client ipcClient, string? tag, ITP3Logger logger)
    {
        var openRequest = new TP3Message()
        {
            Tag = tag ,
            OpenRequest = new TP3OpenRequest()         
        };
        var openResponse = await ipcClient.SendAndWaitOne(openRequest, logger).ConfigureAwait(false);

        return openResponse;
    }


    public static async Task<TP3Message?> Read(this TP3Client ipcClient, string? tag, ITP3Logger logger)
    {
        var readRequest = new TP3Message()
        {
            Tag = tag,
            ReadRequest = new TP3ReadRequest()
        };
        var readResponse = await ipcClient.SendAndWaitOne(readRequest, logger).ConfigureAwait(false);

        if (readResponse is null)
        {
            throw new InvalidOperationException("Received null response from IPC server.");
        }
        if (readResponse.Error is not null)
        {
            throw new InvalidOperationException($"Error received from IPC server: {readResponse.Error?.Message}");
        }

        return readResponse;
    }

    public static void ThrowIfError(this TP3Message? message)
    {
        if (message is null)
        {
            throw new InvalidOperationException("Received null response from IPC server.");
        }
        if (message.Error is not null)
        {
            throw new InvalidOperationException($"Error received from IPC server: {message.Error?.Message} {message.Error?.Args}");
        }
    }

    public static string[] SplitPathSegments(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Array.Empty<string>();
        }

        return path
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
    }
}
