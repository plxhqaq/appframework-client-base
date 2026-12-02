using System.Net;
using System.Net.Sockets;
using System.Text;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan;
using AppFramework.Hardware.Scan.Ethernet.Plugins;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// 网口扫码枪独立触发通道护栏：描述符默认值/条件显隐，以及客户端角色单发、
/// 服务器角色向全部在线触发连接广播两条链路。
/// </summary>
public sealed class ScanTriggerChannelTests
{
    private static ConnectionPropertyDescriptor Desc(string key) =>
        EthernetScanPlugin.ClientInstance.ConnectionProperties.Single(p => p.Key == key);

    [Fact]
    public void TriggerProperties_DefaultsSharedWithHiddenRoleGroup()
    {
        ConnectionPropertyDescriptor link = Desc("TriggerLink");
        Assert.Equal(PropertyEditorKind.Choice, link.Kind);
        Assert.Equal("Shared", link.DefaultValue);
        Assert.True(link.AutoScanSection);
        Assert.NotNull(link.ChoicesProvider);
        Assert.Contains(link.ChoicesProvider!(), c => c.Value == "Shared");
        Assert.Contains(link.ChoicesProvider!(), c => c.Value == "Separate");

        ConnectionPropertyDescriptor role = Desc("TriggerRole");
        Assert.Equal(PropertyEditorKind.Choice, role.Kind);
        Assert.Equal("Client", role.DefaultValue);
        Assert.Equal("TriggerLink", role.VisibleWhenKey);
        Assert.NotNull(role.VisibleWhenValues);
        Assert.Contains("Separate", role.VisibleWhenValues);
        Assert.True(role.AutoScanSection);
        Assert.Contains("Client", role.ChoicesProvider!().Select(c => c.Value));
        Assert.Contains("Server", role.ChoicesProvider!().Select(c => c.Value));

        ConnectionPropertyDescriptor ip = Desc("TriggerIpAddress");
        Assert.Equal(string.Empty, ip.DefaultValue);
        Assert.Equal("TriggerLink", ip.VisibleWhenKey);
        Assert.Contains("Separate", ip.VisibleWhenValues!);
        Assert.True(ip.AutoScanSection);

        ConnectionPropertyDescriptor port = Desc("TriggerPort");
        Assert.Equal(PropertyEditorKind.Integer, port.Kind);
        Assert.Equal(1d, port.Min);
        Assert.Equal(65535d, port.Max);
        Assert.Equal("TriggerLink", port.VisibleWhenKey);
        Assert.Contains("Separate", port.VisibleWhenValues!);
        Assert.True(port.AutoScanSection);
    }

    [Fact]
    public async Task SeparateTrigger_ClientRole_SendsOnDedicatedConnection()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int triggerPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", 1, SocketConnectType.Client),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Client));
        try
        {
            Task<Socket> accept = listener.AcceptSocketAsync();
            scanner.Send("TRIG");
            using Socket accepted = await accept.WaitAsync(TimeSpan.FromSeconds(5));
            byte[] buffer = new byte[8];
            int received = await accepted
                .ReceiveAsync(buffer, SocketFlags.None)
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("TRIG", Encoding.ASCII.GetString(buffer, 0, received));
        }
        finally
        {
            scanner.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task SeparateTrigger_ServerRole_BroadcastsToAllOnlineClients()
    {
        (int receivePort, int triggerPort) = ReserveFreePorts();
        ScanUtils scanner = new(
            new EthernetIPModel("127.0.0.1", receivePort, SocketConnectType.Server),
            new EthernetIPModel("127.0.0.1", triggerPort, SocketConnectType.Server));
        try
        {
            scanner.Start();

            using TcpClient first = new();
            using TcpClient second = new();
            await first.ConnectAsync(IPAddress.Loopback, triggerPort);
            await second.ConnectAsync(IPAddress.Loopback, triggerPort);

            bool delivered = await SendUntilBothReceiveAsync(scanner, first, second);
            Assert.True(delivered, "触发服务端广播未在超时内送达两个在线客户端");

            Assert.StartsWith("TRIG", await ReadAsciiAsync(first.GetStream()));
            Assert.StartsWith("TRIG", await ReadAsciiAsync(second.GetStream()));
        }
        finally
        {
            scanner.Dispose();
        }
    }

    private static async Task<bool> SendUntilBothReceiveAsync(ScanUtils scanner, TcpClient first, TcpClient second)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            scanner.Send("TRIG");
            if (first.GetStream().DataAvailable && second.GetStream().DataAvailable)
            {
                return true;
            }
            await Task.Delay(20);
        }
        return false;
    }

    private static async Task<string> ReadAsciiAsync(NetworkStream stream)
    {
        byte[] buffer = new byte[64];
        int received = await stream
            .ReadAsync(buffer, 0, buffer.Length)
            .WaitAsync(TimeSpan.FromSeconds(5));
        return Encoding.ASCII.GetString(buffer, 0, received);
    }

    private static (int ReceivePort, int TriggerPort) ReserveFreePorts()
    {
        TcpListener first = new(IPAddress.Loopback, 0);
        TcpListener second = new(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        int receivePort = ((IPEndPoint)first.LocalEndpoint).Port;
        int triggerPort = ((IPEndPoint)second.LocalEndpoint).Port;
        first.Stop();
        second.Stop();
        return (receivePort, triggerPort);
    }
}
