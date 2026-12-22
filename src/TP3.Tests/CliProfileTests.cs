using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FakeItEasy;
using Google.Protobuf;
using TP3.Agent.Logic.Protocol;
using TP3.CLI;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Service.TailScale;

namespace TP3.Tests;

public class CliProfileTests
{
    [Theory]
    [InlineData("completion")]
    [InlineData("completestion")]
    public async Task CompletionCommandPrintsBashScript(string command)
    {
        var (exitCode, output, error) = await RunCliProcess(command, "--type", "bash");
        Assert.Equal(0, exitCode);
        Assert.Empty(error);
        Assert.Contains("_tp3_complete()", output);
        Assert.Contains("complete -F _tp3_complete tp3", output);
        Assert.DoesNotContain("complete -F _tp3_complete tp3 TP3.CLI", output);
    }

    [Theory]
    [InlineData(null, "--type")]
    [InlineData("zsh", "zsh")]
    public async Task CompletionCommandRejectsMissingOrUnsupportedType(string? type, string expectedError)
    {
        var args = type is null ? new[] { "completion" } : new[] { "completion", "--type", type };
        var (exitCode, output, error) = await RunCliProcess(args);
        Assert.NotEqual(0, exitCode);
        Assert.DoesNotContain("_tp3_complete()", output);
        Assert.Contains(expectedError, error);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunCliProcess(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(TP3.CLI.CLI).Assembly.Location);
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start TP3 CLI.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }

    [Fact]
    public async Task ProfileCommandsPersistAndValidateSelection()
    {
        using var fixture = new ProfileFixture();
        Assert.Null(new ProfileStore(fixture.Path).Resolve(null));
        Assert.Equal(0, await fixture.Run("profile", "set", "phone", "--host", "example", "--port", "1234"));
        Assert.Equal(0, await fixture.Run("profile", "use", "phone"));
        Assert.Equal(0, await fixture.Run("profile", "set", "other"));

        var store = new ProfileStore(fixture.Path);
        Assert.Equal("example", store.Resolve(null)!.Host);
        Assert.Equal(1234, store.Resolve(null)!.Port);
        Assert.Equal("127.0.0.1", store.Resolve("other")!.Host);
        Assert.Equal(5000, store.Resolve("other")!.Port);
        Assert.Equal(0, await fixture.Run("profile", "list"));
        Assert.NotEqual(0, await fixture.Run("profile", "use", "missing"));
        Assert.NotEqual(0, await fixture.Run("profile", "set", "bad", "--port", "65536"));
        Assert.NotEqual(0, await fixture.Run("profile", "set", "bad", "--host", " "));
        Assert.NotEqual(0, await fixture.Run("shell", "--profile", "missing"));
        Assert.Equal("phone", store.Load().CurrentProfile);
        Assert.Equal(0, await fixture.Run("profile", "remove", "phone"));
        Assert.Null(store.Load().CurrentProfile);
        Assert.NotEqual(0, await fixture.Run("profile", "remove", "phone"));
    }

    [Fact]
    public async Task InvalidConfigurationIsReportedWithoutOverwritingIt()
    {
        using var fixture = new ProfileFixture();
        File.WriteAllText(fixture.Path, "{ invalid");
        Assert.NotEqual(0, await fixture.Run("profile", "set", "phone"));
        Assert.NotEqual(0, await fixture.Run("shell"));
        Assert.Equal("{ invalid", File.ReadAllText(fixture.Path));
    }

    [Theory]
    [InlineData("list", "current")]
    [InlineData("read", "selected")]
    [InlineData("run", "override")]
    [InlineData("shell", "selected")]
    [InlineData("shell", "host-override")]
    [InlineData("shell", "port-override")]
    public async Task CommandsUseSelectedProfileAndExplicitOverrides(string command, string mode)
    {
        using var fixture = new ProfileFixture();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
            Assert.Equal(0, await fixture.Run("profile", "set", "working", "--host", "127.0.0.1", "--port", port));
            Assert.Equal(0, await fixture.Run("profile", "set", "wrong", "--host", "invalid.invalid", "--port", "1"));
            Assert.Equal(0, await fixture.Run("profile", "set", "host-wrong", "--host", "invalid.invalid", "--port", port));
            Assert.Equal(0, await fixture.Run("profile", "set", "port-wrong", "--host", "127.0.0.1", "--port", "1"));
            var current = mode switch
            {
                "current" => "working",
                "host-override" => "host-wrong",
                "port-override" => "port-wrong",
                _ => "wrong"
            };
            Assert.Equal(0, await fixture.Run("profile", "use", current));

            var args = new List<string>();
            if (mode == "selected" && command == "shell") args.AddRange(["--profile", "working"]);
            args.Add(command);
            if (command is "read" or "run") args.Add("/file");
            if (mode == "selected" && command != "shell") args.AddRange(["--profile", "working"]);
            if (mode == "override") args.AddRange(["--host", "127.0.0.1", "--ipc-port", port]);
            if (mode == "host-override") args.AddRange(["--host", "127.0.0.1"]);
            if (mode == "port-override") args.AddRange(["--port", port]);
            args.AddRange(["--wait-for-server", "3"]);
            if (command == "run") args.AddRange(["--", "--profile", "argument"]);

            var protocol = A.Fake<ITP3Transport>();
            using var transport = new TailscaleTransport(A.Fake<ITP3Logger>(), 1234);
            await transport.Init(protocol);
            string? commandInput = null;
            A.CallTo(() => protocol.Route(A<INetworkPipe>._, A<TP3Message>._))
                .ReturnsLazily((INetworkPipe session, TP3Message request) =>
                {
                    var response = new TP3Message { Tag = request.Tag };
                    switch (request.PayloadCase)
                    {
                        case TP3Message.PayloadOneofCase.AttachRequest:
                            response.AttachResponse = new TP3AttachResponse();
                            break;
                        case TP3Message.PayloadOneofCase.WalkRequest:
                            response.Tag = request.WalkRequest.NewTag;
                            response.WalkResponse = new TP3WalkResponse();
                            response.WalkResponse.Infos.Add(new NodeInfo { NodeType = NodeType.File });
                            break;
                        case TP3Message.PayloadOneofCase.OpenRequest:
                            response.OpenResponse = new TP3OpenResponse { Info = new NodeInfo { NodeType = command == "list" ? NodeType.Directory : NodeType.File } };
                            break;
                        case TP3Message.PayloadOneofCase.ReadRequest:
                            response.ReadResponse = new TP3ReadResponse { Data = ByteString.Empty };
                            break;
                        case TP3Message.PayloadOneofCase.WriteRequest:
                            commandInput = request.WriteRequest.Data.ToStringUtf8();
                            response.WriteResponse = new TP3WriteResponse();
                            break;
                        default:
                            throw new InvalidOperationException($"Unexpected request: {request.PayloadCase}");
                    }
                    return transport.Send(session, response);
                });

            var cli = fixture.Run(args.ToArray());
            using var server = await listener.AcceptTcpClientAsync(timeout.Token);
            var handler = transport.HandleClientAsync(server.GetStream());
            Assert.Equal(0, await cli.WaitAsync(timeout.Token));
            await handler.WaitAsync(timeout.Token);
            if (command == "run")
                Assert.Equal("--profile argument" + Environment.NewLine, commandInput);
            Assert.Equal(current, new ProfileStore(fixture.Path).Load().CurrentProfile);
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class ProfileFixture : IDisposable
    {
        private readonly string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tp3-profile-test-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(directory, "profiles.json");

        public ProfileFixture() => Directory.CreateDirectory(directory);
        public Task<int> Run(params string[] args) => TP3.CLI.CLI.RunAsync(args, Path);
        public void Dispose() => Directory.Delete(directory, recursive: true);
    }
}
