using AppFramework.Core.Utils;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// <see cref="DeviceNameResolver"/> 的空值口径：设备名称留空时上报报文回退机器名。
/// 为什么值得测：MES/IoT/数采三处报文都走这里，口径不一致会让同一台设备在不同接口上出现两个名字。
/// </summary>
public sealed class DeviceNameResolverTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_NotConfigured_FallsBackToMachineName(string? configured)
    {
        Assert.Equal(Environment.MachineName, DeviceNameResolver.Resolve(configured));
    }

    [Fact]
    public void Resolve_Configured_ReturnsTrimmedValue()
    {
        Assert.Equal("MES-01", DeviceNameResolver.Resolve("  MES-01  "));
    }

    [Fact]
    public void Resolve_ConfiguredWithInnerSpaces_IsKeptAsIs()
    {
        // 只剔两端空白，名称内部的空格属于现场命名习惯，不能自作主张压掉
        Assert.Equal("1 # 工位", DeviceNameResolver.Resolve("1 # 工位"));
    }
}
