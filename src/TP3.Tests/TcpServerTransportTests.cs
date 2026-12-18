using System.Net;
using TP3.Service.Attached;

namespace TP3.Tests;

public class TcpServerTransportTests
{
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
