using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.ComponentModel;

namespace TP3.Interfaces;

public static class TailscaleConnection
{
    public static void ValidateHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host, out var address) && !IsTailscaleAddress(address)))
            throw new InvalidOperationException("TP3 connections must use Tailscale addresses.");
    }

    public static void Bind(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (OperatingSystem.IsAndroid())
            return;
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("A verified Tailscale-bound client socket is currently supported only on Linux.");

        var interfaces = TailscaleInterfaces().ToArray();
        if (interfaces.Length != 1)
            throw new InvalidOperationException("Exactly one usable Tailscale interface is required.");
        BindToInterface(socket, interfaces[0].Name);
    }

    public static void Validate(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (OperatingSystem.IsAndroid())
        {
            if (socket.RemoteEndPoint is not IPEndPoint androidRemote || !IsTailscaleAddress(androidRemote.Address))
                throw new InvalidOperationException("TP3 connections must use Tailscale addresses.");
            return;
        }
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("A verified Tailscale-bound client socket is currently supported only on Linux.");
        if (socket.LocalEndPoint is not IPEndPoint local || socket.RemoteEndPoint is not IPEndPoint remote ||
            !IsTailscaleAddress(local.Address) || !IsTailscaleAddress(remote.Address) ||
            Normalize(local.Address).Equals(Normalize(remote.Address)))
            throw new InvalidOperationException("TP3 connections must use Tailscale addresses.");

        var localAddress = Normalize(local.Address);
        var boundInterface = GetBoundInterface(socket);
        var matchingInterface = TailscaleInterfaces().Any(network =>
            network.Name.Equals(boundInterface, StringComparison.Ordinal) &&
            network.GetIPProperties().UnicastAddresses.Any(address =>
                Normalize(address.Address).Equals(localAddress)));
        if (!matchingInterface)
            throw new InvalidOperationException("The connection is not bound to a verified Tailscale interface.");
    }

    public static bool IsTailscaleAddress(IPAddress address)
    {
        var bytes = Normalize(address).GetAddressBytes();
        return bytes.Length == 4
            ? bytes[0] == 100 && bytes[1] is >= 64 and <= 127
            : bytes.Length == 16 && bytes[0] == 0xfd && bytes[1] == 0x7a &&
              bytes[2] == 0x11 && bytes[3] == 0x5c && bytes[4] == 0xa1 && bytes[5] == 0xe0;
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static IEnumerable<NetworkInterface> TailscaleInterfaces() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(network =>
            network.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown &&
            (network.Name.Contains("tailscale", StringComparison.OrdinalIgnoreCase) ||
             network.Description.Contains("tailscale", StringComparison.OrdinalIgnoreCase)) &&
            network.GetIPProperties().UnicastAddresses.Any(address => IsTailscaleAddress(address.Address)));

    internal static void BindToInterface(Socket socket, string interfaceName)
    {
        var name = Encoding.UTF8.GetBytes(interfaceName + "\0");
        if (SetSocketOption(socket.Handle, 1, 25, name, (uint)name.Length) != 0)
            throw new IOException("Unable to bind the TP3 socket to the Tailscale interface.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static string GetBoundInterface(Socket socket)
    {
        var bytes = new byte[256];
        var length = (uint)bytes.Length;
        if (GetSocketOption(socket.Handle, 1, 25, bytes, ref length) != 0)
            throw new IOException("Unable to verify the TP3 socket's bound interface.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        var nameLength = Array.IndexOf(bytes, (byte)0, 0, (int)length);
        return Encoding.UTF8.GetString(bytes, 0, nameLength < 0 ? (int)length : nameLength);
    }

    [DllImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
    private static extern int SetSocketOption(IntPtr socket, int level, int option, byte[] value, uint length);

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    private static extern int GetSocketOption(IntPtr socket, int level, int option, byte[] value, ref uint length);
}
