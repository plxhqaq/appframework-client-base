using System.Net;
using AppFramework.Hardware.DataAcquisition.FY072;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// Fy072 共享 UDP 端点 Hub 的来源路由判据 <see cref="UdpEndpointHub.MatchesSource"/>。
///
/// 为什么值得测：本机一个 (LocalIp,LocalPort) 只开一个 socket，多设备朝同一端口上行时，
/// Hub 必须按**来源端点 (IP, 端口) 全等**把帧路由给对应采集器——判错即串数据/漏数据。
/// 这是采集器认领数据来源的唯一判据，纯函数、确定性，值得锁定（源端口现在也参与匹配：
/// 同 IP 不同源端口视为不同设备）。sourceKey 为 null 表示未配有效对端 → 通配收全部（兼容广播/回路测试）。
/// </summary>
public sealed class Fy072SourceFilterTests
{
    [Fact]
    public void NullSourceKey_AnySourceIsAccepted()
    {
        // 未配置有效设备端点（DeviceIp 不可解析 / DevicePort 非法）→ 通配接受，兼容广播与回路测试
        IPEndPoint remote = new(IPAddress.Parse("10.0.0.9"), 51234);

        Assert.True(UdpEndpointHub.MatchesSource(null, remote));
    }

    [Fact]
    public void SameIp_SamePort_IsAccepted()
    {
        IPEndPoint sourceKey = new(IPAddress.Parse("192.168.0.2"), 9000);
        IPEndPoint remote = new(IPAddress.Parse("192.168.0.2"), 9000);

        Assert.True(UdpEndpointHub.MatchesSource(sourceKey, remote));
    }

    [Fact]
    public void SameIp_DifferentPort_IsRejected()
    {
        // 与旧"仅 IP 匹配"不同：源端口现参与判别，同 IP 不同源端口属不同设备，不误认领
        IPEndPoint sourceKey = new(IPAddress.Parse("192.168.0.2"), 9000);
        IPEndPoint remote = new(IPAddress.Parse("192.168.0.2"), 51234);

        Assert.False(UdpEndpointHub.MatchesSource(sourceKey, remote));
    }

    [Fact]
    public void DifferentIp_IsRejected()
    {
        IPEndPoint sourceKey = new(IPAddress.Parse("192.168.0.2"), 9000);
        IPEndPoint remote = new(IPAddress.Parse("192.168.0.3"), 9000);

        Assert.False(UdpEndpointHub.MatchesSource(sourceKey, remote));
    }

    [Fact]
    public void TwoDevicesSameLocalPort_OnlyExactSourceEndpointMatches()
    {
        // 现场核心场景：两台设备打同一本地端口，各自 (IP,Port) 唯一，仅来源端点全等者认领
        var devA = new IPEndPoint(IPAddress.Parse("192.168.0.2"), 9001);
        var devB = new IPEndPoint(IPAddress.Parse("192.168.0.3"), 9002);
        IPEndPoint frameFromA = new(IPAddress.Parse("192.168.0.2"), 9001);
        IPEndPoint frameFromB = new(IPAddress.Parse("192.168.0.3"), 9002);

        Assert.True(UdpEndpointHub.MatchesSource(devA, frameFromA));
        Assert.False(UdpEndpointHub.MatchesSource(devA, frameFromB));
        Assert.True(UdpEndpointHub.MatchesSource(devB, frameFromB));
        Assert.False(UdpEndpointHub.MatchesSource(devB, frameFromA));
    }

    [Fact]
    public void NullRemote_WithConfiguredSourceKey_IsRejected()
    {
        IPEndPoint sourceKey = new(IPAddress.Parse("192.168.0.2"), 9000);

        Assert.False(UdpEndpointHub.MatchesSource(sourceKey, null));
    }
}
