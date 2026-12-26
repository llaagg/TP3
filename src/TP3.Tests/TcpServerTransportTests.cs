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
    public async Task UnauthenticatedListenersAreDisabled(bool ipc)
    {
        using INetworkTransport transport = ipc ? new IpcTransport(0) : new TcpServerTransport(0);
        await transport.Init(A.Fake<ITP3Transport>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.Start());
    }

}
