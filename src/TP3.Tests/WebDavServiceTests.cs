using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
using FakeItEasy;
using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Service.WebDav;

namespace TP3.Tests;

public class WebDavServiceTests
{
    [Theory]
    [InlineData("http://*:19080/")]
    [InlineData("http://+:19080/")]
    [InlineData("http://0.0.0.0:19080/")]
    [InlineData("http://192.168.1.1:19080/")]
    [InlineData("http://example.com:19080/")]
    [InlineData("http://localhost.example.com:19080/")]
    [InlineData("http://user@localhost:19080/")]
    public void NonLocalListenerPrefixesAreRejected(string prefix)
    {
        Assert.Throws<ArgumentException>(() => new WebDavService(prefix));
    }

    [Theory]
    [InlineData("http://localhost:19080/")]
    [InlineData("http://127.0.0.1:19080/")]
    [InlineData("http://[::1]:19080/")]
    public void LoopbackListenerPrefixesAreAccepted(string prefix)
    {
        using var service = new WebDavService(prefix);
    }

    [Fact]
    public async Task DisabledAutomountStillServesTheTree()
    {
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();

        var configuration = A.Fake<IServiceConfiguration>();
        A.CallTo(() => configuration.ReadTextAsync("webdav", "settings.conf")).Returns("automount=false");
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("root"));
        using var service = new WebDavService($"http://localhost:{port}/");
        await service.Init(agent);
        await service.Start();
        try
        {
            using var client = new HttpClient();
            using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod("PROPFIND"), $"http://localhost:{port}/"));
            Assert.Equal((HttpStatusCode)207, response.StatusCode);
            A.CallTo(() => configuration.EnsureDefaultsAsync("webdav", A<IReadOnlyDictionary<string, string>>._))
                .MustHaveHappenedOnceExactly();
        }
        finally
        {
            await service.Stop();
        }
    }

    [Fact]
    public async Task NonLoopbackConnectionCannotAccessTheTree()
    {
        var address = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address)
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip));
        if (address is null)
            return;

        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var configuration = A.Fake<IServiceConfiguration>();
        A.CallTo(() => configuration.ReadTextAsync("webdav", "settings.conf")).Returns("automount=false");
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("root"));
        using var service = new WebDavService($"http://localhost:{port}/");
        await service.Init(agent);
        await service.Start();
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await client.ConnectAsync(address, port, timeout.Token);
            }
            catch (SocketException)
            {
                return;
            }
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"PROPFIND / HTTP/1.1\r\nHost: localhost:{port}\r\nConnection: close\r\n\r\n"), timeout.Token);
            using var reader = new StreamReader(stream);
            var status = await reader.ReadLineAsync(timeout.Token);
            Assert.True(status?.Contains(" 403 ") == true || status?.Contains(" 404 ") == true,
                $"Unexpected response to non-loopback client: {status}");
        }
        finally
        {
            await service.Stop();
        }
    }

    [Theory]
    [InlineData("automount=maybe")]
    [InlineData("automount=true\nwindows-drive=not-a-drive")]
    [InlineData("automount=true\nautomount=false")]
    public async Task InvalidSettingsAreRejected(string settings)
    {
        var configuration = A.Fake<IServiceConfiguration>();
        A.CallTo(() => configuration.ReadTextAsync("webdav", "settings.conf")).Returns(settings);
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        using var service = new WebDavService();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Init(agent));
    }

    [Fact]
    public async Task LinuxRejectsRelativeMountPaths()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var configuration = A.Fake<IServiceConfiguration>();
        A.CallTo(() => configuration.ReadTextAsync("webdav", "settings.conf"))
            .Returns("automount=true\nlinux-mount-path=relative");
        var agent = A.Fake<IAgent>();
        A.CallTo(() => agent.Configuration).Returns(configuration);
        A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("root"));
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        using var service = new WebDavService($"http://localhost:{port}/");
        await service.Init(agent);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.Start());
    }

    [Fact]
    public async Task LinuxDoesNotMountOverExistingFiles()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-webdav-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var existing = Path.Combine(directory, "existing");
        await File.WriteAllTextAsync(existing, "keep");
        try
        {
            var configuration = A.Fake<IServiceConfiguration>();
            A.CallTo(() => configuration.ReadTextAsync("webdav", "settings.conf"))
                .Returns($"automount=true\nlinux-mount-path={directory}");
            var agent = A.Fake<IAgent>();
            A.CallTo(() => agent.Configuration).Returns(configuration);
            A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("root"));
            var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
            reservation.Stop();
            using var service = new WebDavService($"http://localhost:{port}/");
            await service.Init(agent);
            await Assert.ThrowsAsync<IOException>(() => service.Start());
            Assert.Equal("keep", await File.ReadAllTextAsync(existing));
        }
        finally
        {
            File.Delete(existing);
            Directory.Delete(directory);
        }
    }

    [LinuxFuseFact]
    public async Task LinuxRecoversDisconnectedWebDavMount()
    {
        await CheckExistingWebDavMount(disconnect: true);
    }

    [LinuxFuseFact]
    public async Task LinuxDoesNotUnmountLiveWebDavMount()
    {
        await CheckExistingWebDavMount(disconnect: false);
    }

    [LinuxFuseFact]
    public async Task LinuxDoesNotUnmountDisconnectedOtherRcloneMount()
    {
        await CheckExistingWebDavMount(disconnect: true, webDav: false);
    }

    private static async Task CheckExistingWebDavMount(bool disconnect, bool webDav = true)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"tp3-webdav-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();

        var start = new ProcessStartInfo("rclone") { RedirectStandardError = true };
        foreach (var argument in new[] { "mount", webDav ? ":webdav:" : ":local:/tmp", directory })
            start.ArgumentList.Add(argument);
        if (webDav)
        {
            foreach (var argument in new[] { "--webdav-url", $"http://localhost:{port}/", "--webdav-vendor", "other" })
                start.ArgumentList.Add(argument);
        }

        using var rclone = Process.Start(start) ?? throw new InvalidOperationException("Failed to start rclone.");
        var stderr = rclone.StandardError.ReadToEndAsync();
        try
        {
            var timeout = Stopwatch.StartNew();
            while (!IsMounted(directory))
            {
                if (rclone.HasExited)
                    throw new InvalidOperationException($"rclone exited: {await stderr}");
                if (timeout.Elapsed > TimeSpan.FromSeconds(15))
                    throw new TimeoutException("Test mount did not start.");
                await Task.Delay(100);
            }

            if (disconnect)
            {
                rclone.Kill();
                await rclone.WaitForExitAsync();
            }

            var configuration = A.Fake<IServiceConfiguration>();
            A.CallTo(() => configuration.ReadTextAsync("webdav", "settings.conf"))
                .Returns($"automount=true\nlinux-mount-path={directory}");
            var agent = A.Fake<IAgent>();
            A.CallTo(() => agent.Configuration).Returns(configuration);
            A.CallTo(() => agent.GetTrunk()).Returns(new BaseDirectoryNode("root"));
            using var service = new WebDavService($"http://localhost:{port}/");
            await service.Init(agent);
            if (disconnect && webDav)
            {
                await service.Start();
                Assert.True(IsMounted(directory));
                using var client = new HttpClient();
                using var response = await client.SendAsync(
                    new HttpRequestMessage(new HttpMethod("PROPFIND"), $"http://localhost:{port}/"));
                Assert.Equal((HttpStatusCode)207, response.StatusCode);
                await service.Stop();
                Assert.False(IsMounted(directory));
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(() => service.Start());
                Assert.Equal(disconnect, rclone.HasExited);
                Assert.True(IsMounted(directory));
            }
        }
        finally
        {
            if (!rclone.HasExited)
            {
                rclone.Kill();
                await rclone.WaitForExitAsync();
            }
            if (IsMounted(directory))
            {
                var unmountStart = new ProcessStartInfo("fusermount3");
                unmountStart.ArgumentList.Add("-u");
                unmountStart.ArgumentList.Add(directory);
                using var unmount = Process.Start(unmountStart)
                    ?? throw new InvalidOperationException("Failed to start fusermount3.");
                await unmount.WaitForExitAsync();
                Assert.Equal(0, unmount.ExitCode);
            }
            Directory.Delete(directory);
        }
    }

    private static bool IsMounted(string directory) =>
        File.ReadLines("/proc/self/mountinfo").Any(line => line.Split(' ')[4] == directory);
}

public sealed class LinuxFuseFactAttribute : FactAttribute
{
    public LinuxFuseFactAttribute()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TP3_TEST_FUSE") != "1")
            Skip = "Requires Linux, rclone and FUSE; set TP3_TEST_FUSE=1 to run.";
    }
}
