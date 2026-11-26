using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.VirtualPosition.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 虚位测试 PLC 地址权限表 <see cref="VirtualPositionPlcAddressTable.Create"/> 的拓扑不变量。
///
/// 为什么只测拓扑不逐字测地址值：权限表的物理地址来自配置驱动的 CreateForStation，
/// 字面值随现场配置而变。但「有哪些逻辑键、各自标什么读写权限、数据Kind」是模块代码内
/// 的固定声明，与配置无关——正是守卫（PlcAccessGuard）据以放行/拦截的授权面，值得锁定。
/// 本用例独立成文，不引用扭力测试工程（R1：模块逻辑完全隔离）。
/// </summary>
public sealed class VirtualPositionPlcAddressTableTests
{
    [Fact]
    public void Create_DeclaresExpectedLogicalKeys()
    {
        IPlcAddressTable table = VirtualPositionPlcAddressTable.Create(1);

        string[] expectedKeys =
        [
            nameof(VirtualPositionPlcAddresses.TestBackPauseTimeAddr),
            nameof(VirtualPositionPlcAddresses.TestWaitTimeAddr),
            nameof(VirtualPositionPlcAddresses.SpaceTimesAddr),
            nameof(VirtualPositionPlcAddresses.TestStartPositionAddr),
            nameof(VirtualPositionPlcAddresses.TestEndPositionAddr),
            nameof(VirtualPositionPlcAddresses.PositionChangeSetPositionAddr),
            nameof(VirtualPositionPlcAddresses.ZeroPointSetAddr),
            nameof(VirtualPositionPlcAddresses.ManualSpeedAddr),
            nameof(VirtualPositionPlcAddresses.TestReturnSpeedAddr),
            nameof(VirtualPositionPlcAddresses.TestGoSpeedAddr),
            nameof(VirtualPositionPlcAddresses.TestSpaceReturnSpeedAddr),
            nameof(VirtualPositionPlcAddresses.TestSpaceGoSpeedAddr),
            nameof(VirtualPositionPlcAddresses.CollectFlagAddr),
            nameof(VirtualPositionPlcAddresses.ScanFlagAddr),
            nameof(VirtualPositionPlcAddresses.TestEndFlagAddr),
            nameof(VirtualPositionPlcAddresses.PositionChangeFlagAddr),
            nameof(VirtualPositionPlcAddresses.TestRunNegFlagAddr),
            nameof(VirtualPositionPlcAddresses.AutoSwitchAddr),
            nameof(VirtualPositionPlcAddresses.GratingShieldingAddr),
            nameof(VirtualPositionPlcAddresses.ScanShieldingAddr),
            nameof(VirtualPositionPlcAddresses.AxisResetAddr),
            nameof(VirtualPositionPlcAddresses.FaultSilencingAddr),
            nameof(VirtualPositionPlcAddresses.JogPosAddr),
            nameof(VirtualPositionPlcAddresses.JogNegAddr),
            nameof(VirtualPositionPlcAddresses.NowPositionAddr),
            nameof(VirtualPositionPlcAddresses.ServoAlarmAddr),
            nameof(VirtualPositionPlcAddresses.GratingShieldingAlarmAddr),
            nameof(VirtualPositionPlcAddresses.BackToOriginAlarmAddr),
            nameof(VirtualPositionPlcAddresses.EmergencyStopAlarmAddr),
            nameof(VirtualPositionPlcAddresses.MaterialNotRemovedAlarmAddr),
        ];

        Assert.Equal(expectedKeys.Length, table.Count);
        foreach (string key in expectedKeys)
        {
            Assert.True(table.TryResolve(key, out _), $"缺少逻辑键 {key}");
        }
    }

    [Fact]
    public void Create_AccessTopology_IsFixedRegardlessOfConfig()
    {
        IPlcAddressTable table = VirtualPositionPlcAddressTable.Create(2);

        // 读写握手/模式切换（8）
        foreach (string key in new[]
        {
            nameof(VirtualPositionPlcAddresses.CollectFlagAddr),
            nameof(VirtualPositionPlcAddresses.ScanFlagAddr),
            nameof(VirtualPositionPlcAddresses.TestEndFlagAddr),
            nameof(VirtualPositionPlcAddresses.PositionChangeFlagAddr),
            nameof(VirtualPositionPlcAddresses.TestRunNegFlagAddr),
            nameof(VirtualPositionPlcAddresses.AutoSwitchAddr),
            nameof(VirtualPositionPlcAddresses.GratingShieldingAddr),
            nameof(VirtualPositionPlcAddresses.ScanShieldingAddr),
        })
        {
            Assert.Equal(AddressAccess.ReadWrite, Resolve(table, key).Address.Access);
        }

        // 只读监视（6）
        foreach (string key in new[]
        {
            nameof(VirtualPositionPlcAddresses.NowPositionAddr),
            nameof(VirtualPositionPlcAddresses.ServoAlarmAddr),
            nameof(VirtualPositionPlcAddresses.GratingShieldingAlarmAddr),
            nameof(VirtualPositionPlcAddresses.BackToOriginAlarmAddr),
            nameof(VirtualPositionPlcAddresses.EmergencyStopAlarmAddr),
            nameof(VirtualPositionPlcAddresses.MaterialNotRemovedAlarmAddr),
        })
        {
            Assert.Equal(AddressAccess.Read, Resolve(table, key).Address.Access);
        }

        // 只写命令/参数（16）
        foreach (string key in new[]
        {
            nameof(VirtualPositionPlcAddresses.TestBackPauseTimeAddr),
            nameof(VirtualPositionPlcAddresses.AxisResetAddr),
            nameof(VirtualPositionPlcAddresses.JogPosAddr),
            nameof(VirtualPositionPlcAddresses.JogNegAddr),
            nameof(VirtualPositionPlcAddresses.ZeroPointSetAddr),
        })
        {
            Assert.Equal(AddressAccess.Write, Resolve(table, key).Address.Access);
        }
    }

    [Fact]
    public void Create_EveryPoint_HasNonEmptyPhysicalAddress()
    {
        // 无论配置是否命中，解析后的地址表每键都应有非空物理地址（缺失会被默认公式兜底）
        IPlcAddressTable table = VirtualPositionPlcAddressTable.Create(1);

        foreach (HardwareAddressPoint p in table.Points)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Address.PhysicalAddress), $"逻辑键 {p.LogicalKey} 地址为空");
        }
    }

    [Fact]
    public void Create_KindAnnotations_MatchDataTypeSemantics()
    {
        IPlcAddressTable table = VirtualPositionPlcAddressTable.Create(1);

        Assert.Equal(AddressKind.Bool, Resolve(table, nameof(VirtualPositionPlcAddresses.ServoAlarmAddr)).Address.Kind);
        Assert.Equal(AddressKind.Bool, Resolve(table, nameof(VirtualPositionPlcAddresses.MaterialNotRemovedAlarmAddr)).Address.Kind);
        Assert.Equal(AddressKind.Int16, Resolve(table, nameof(VirtualPositionPlcAddresses.CollectFlagAddr)).Address.Kind);
        Assert.Equal(AddressKind.Int32, Resolve(table, nameof(VirtualPositionPlcAddresses.SpaceTimesAddr)).Address.Kind);
        Assert.Equal(AddressKind.Float, Resolve(table, nameof(VirtualPositionPlcAddresses.TestBackPauseTimeAddr)).Address.Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CreateForStation_StationBelowOne_ThrowsArgumentOutOfRange(int station)
    {
        // 越界校验位于读取配置之前，纯抛出（异常消息走 i18n 键 EXC_StationNumRange）
        Assert.Throws<ArgumentOutOfRangeException>(() => VirtualPositionPlcAddresses.CreateForStation(station));
    }

    private static HardwareAddressPoint Resolve(IPlcAddressTable table, string logicalKey)
    {
        Assert.True(table.TryResolve(logicalKey, out HardwareAddressPoint point), $"缺少逻辑键 {logicalKey}");
        return point;
    }
}
