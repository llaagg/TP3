using System.Net;
using System.Net.Sockets;
using FakeItEasy;
using TP3.Interfaces;
using TP3.Protocol.Base;
using TP3.Service.WebDav;

namespace TP3.Tests;

public class WebDavServiceTests
{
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
}
