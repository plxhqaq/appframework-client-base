using System.Reflection;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// G5-5（C2）扫码路由表测试：验证 <see cref="ScanRoutingTable.From"/> 的配置投影与改造前
/// <c>ScanManager.RefreshRouting</c> 内联循环逐字一致，并护栏 <see cref="ScanManager"/> 已脱钩
/// 配置层（构造函数不再接受 <see cref="IConfigManager"/>，路由改经 UpdateRouting 显式注入）。
/// </summary>
public sealed class ScanRoutingTableTests
{
    [Fact]
    public void From_MapsStationRoutes_IdentifyCodeAndScannerName()
    {
        HardwareSettings hardware = new()
        {
            Stations =
            [
                new StationHardwareConfig { StationName = "S1", StationIdentifyCode = "CODE1", ScannerName = "Gun1" },
                new StationHardwareConfig { StationName = "S2", StationIdentifyCode = "", ScannerName = "Gun2" },
            ]
        };

        ScanRoutingTable table = ScanRoutingTable.From(hardware);

        Assert.Equal(2, table.Stations.Count);
        Assert.Equal("CODE1", table.Stations["S1"].IdentifyCode);
        Assert.Equal("Gun1", table.Stations["S1"].ScannerName);
        Assert.Equal("", table.Stations["S2"].IdentifyCode);
        Assert.Equal("Gun2", table.Stations["S2"].ScannerName);
    }

    [Fact]
    public void From_StationLookup_IsCaseInsensitive_AndFirstDuplicateWins()
    {
        HardwareSettings hardware = new()
        {
            Stations =
            [
                new StationHardwareConfig { StationName = "s1", StationIdentifyCode = "first", ScannerName = "A" },
                new StationHardwareConfig { StationName = "S1", StationIdentifyCode = "second", ScannerName = "B" },
            ]
        };

        ScanRoutingTable table = ScanRoutingTable.From(hardware);

        // 同名保留首个（对齐旧 FirstOrDefault），大小写不敏感命中
        Assert.Single(table.Stations);
        Assert.Equal("first", table.Stations["S1"].IdentifyCode);
    }

    [Fact]
    public void From_SkipsStationWithBlankName()
    {
        HardwareSettings hardware = new()
        {
            Stations =
            [
                new StationHardwareConfig { StationName = "  ", StationIdentifyCode = "X", ScannerName = "G" },
                new StationHardwareConfig { StationName = "S1", StationIdentifyCode = "CODE1", ScannerName = "Gun1" },
            ]
        };

        ScanRoutingTable table = ScanRoutingTable.From(hardware);

        Assert.Single(table.Stations);
        Assert.True(table.Stations.ContainsKey("S1"));
    }

    [Fact]
    public void From_MapsScannerModesAndAutoScanConfigsByName()
    {
        ScanInstanceConfig gun1 = new() { Name = "Gun1", CodeRoutingMode = ScanCodeRoutingMode.FirstIdle };
        ScanInstanceConfig gun2 = new() { Name = "Gun2", CodeRoutingMode = ScanCodeRoutingMode.IdentifySwitch };
        ScanInstanceConfig blank = new() { Name = "", CodeRoutingMode = ScanCodeRoutingMode.FirstIdle };
        HardwareSettings hardware = new() { Scanners = [gun1, gun2, blank] };

        ScanRoutingTable table = ScanRoutingTable.From(hardware);

        Assert.Equal(2, table.ScannerRoutingModes.Count);
        Assert.Equal(ScanCodeRoutingMode.FirstIdle, table.ScannerRoutingModes["Gun1"]);
        Assert.Equal(ScanCodeRoutingMode.IdentifySwitch, table.ScannerRoutingModes["Gun2"]);
        Assert.False(table.ScannerRoutingModes.ContainsKey(""));
        // 自动扫码配置按枪名原样携带（同一实例引用）
        Assert.Same(gun1, table.ScannerAutoScanConfigs["Gun1"]);
        Assert.Same(gun2, table.ScannerAutoScanConfigs["Gun2"]);
    }

    [Fact]
    public void ScanManager_Constructor_DoesNotDependOnConfigManager()
    {
        // G5-5 护栏：ScanManager 脱钩配置层——任一公共构造函数都不得再接受 IConfigManager
        ConstructorInfo[] ctors = typeof(ScanManager).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        Assert.NotEmpty(ctors);
        foreach (ConstructorInfo ctor in ctors)
        {
            Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType == typeof(IConfigManager));
        }
    }
}
