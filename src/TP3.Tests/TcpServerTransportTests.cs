using System.Net;
using System.Net.Sockets;
using FakeItEasy;
using TP3.Agent.Logic.Transport;
using TP3.Interfaces;
using TP3.Service.Attached;

namespace TP3.Tests;

public class TcpServerTransportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListenersStartWithoutBlockingAndStop(bool ipc)
    {
        using INetworkTransport transport = ipc ? new IpcTransport(0) : new TcpServerTransport(0);
        await transport.Init(A.Fake<ITP3Transport>());
        try
        {
            await transport.Start().WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<InvalidOperationException>(() => transport.Start());
            var description = ipc ? ((IpcTransport)transport).Describe() : ((TcpServerTransport)transport).Describe();
            var endpoint = IPEndPoint.Parse(description[(description.LastIndexOf(' ') + 1)..]);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, endpoint.Port).WaitAsync(TimeSpan.FromSeconds(5));
            transport.Stop();
            using var replacement = new TcpListener(IPAddress.Loopback, endpoint.Port);
            replacement.Start();
        }
        finally
        {
            transport.Stop();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListenersReportPortConflicts(bool ipc)
    {
        var existing = new TcpListener(IPAddress.Loopback, 0);
        existing.Start();
        try
        {
            var port = ((IPEndPoint)existing.LocalEndpoint).Port;
            using INetworkTransport transport = ipc ? new IpcTransport(port) : new TcpServerTransport(port);
            await transport.Init(A.Fake<ITP3Transport>());
            await Assert.ThrowsAsync<SocketException>(() => transport.Start());
        }
        finally
        {
            existing.Stop();
        }
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.0", false)]
    [InlineData("fd7a:115c:a1e0::1", true)]
    [InlineData("fd7a:115c:a1e1::1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("::ffff:100.64.0.1", true)]
    public void AllowsOnlyLoopbackAndTailscaleAddresses(string address, bool expected)
    {
        Assert.Equal(expected, TcpServerTransport.IsLocalOrTailscaleAddress(IPAddress.Parse(address)));
    }
}
