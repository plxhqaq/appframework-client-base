using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.TorqueTest.Models;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 扭力测试 PLC 地址权限表 <see cref="TorqueTestPlcAddressTable.Create"/>。
///
/// 为什么值得测：这张表是状态机 / 设备调试页读写网关（PlcAccessGuard）的唯一授权源，
/// 权限位以「实测用法」为准——只读监视位、只写命令/参数位、读写握手位一旦标错，
/// 轻则调试页显示错误权限，重则运行期读写被守卫误拦。且表内物理地址必须与
/// <see cref="TorqueTestPlcAddresses.CreateForStation"/> 同源一致，否则「声明的地址」与
/// 「实际读写的地址」会脱节。Create 是纯函数（仅依赖同族地址映射），可确定性断言。
/// </summary>
public sealed class TorqueTestPlcAddressTableTests
{
    [Fact]
    public void Create_DeclaresExactlyThirtyPoints()
    {
        IPlcAddressTable table = TorqueTestPlcAddressTable.Create(1);

        Assert.Equal(30, table.Count);
        Assert.Equal(30, table.Points.Count);
    }

    [Fact]
    public void Create_ReadWriteHandshakeFlags_HaveReadWriteAccess()
    {
        // 握手/状态交互 + 模式屏蔽切换共 8 个：状态机既轮询读又置位写
        string[] rwKeys =
        [
            nameof(TorqueTestPlcAddresses.CollectFlagAddr),
            nameof(TorqueTestPlcAddresses.ScanFlagAddr),
            nameof(TorqueTestPlcAddresses.TestEndFlagAddr),
            nameof(TorqueTestPlcAddresses.PositionChangeFlagAddr),
            nameof(TorqueTestPlcAddresses.TestRunNegFlagAddr),
            nameof(TorqueTestPlcAddresses.AutoSwitchAddr),
            nameof(TorqueTestPlcAddresses.GratingShieldingAddr),
            nameof(TorqueTestPlcAddresses.ScanShieldingAddr),
        ];

        IPlcAddressTable table = TorqueTestPlcAddressTable.Create(1);
        foreach (string key in rwKeys)
        {
            Assert.True(table.TryResolve(key, out HardwareAddressPoint p), $"缺少逻辑键 {key}");
            Assert.Equal(AddressAccess.ReadWrite, p.Address.Access);
        }
    }

    [Fact]
    public void Create_MonitorAddresses_Readonly()
    {
        // 当前位置与 L 区报警位仅监视，无写入方（报警位由 PLC 置位/复位，上位机不写）
        string[] readKeys =
        [
            nameof(TorqueTestPlcAddresses.NowPositionAddr),
            nameof(TorqueTestPlcAddresses.ServoAlarmAddr),
            nameof(TorqueTestPlcAddresses.GratingShieldingAlarmAddr),
            nameof(TorqueTestPlcAddresses.BackToOriginAlarmAddr),
            nameof(TorqueTestPlcAddresses.EmergencyStopAlarmAddr),
            nameof(TorqueTestPlcAddresses.MaterialNotRemovedAlarmAddr),
        ];

        IPlcAddressTable table = TorqueTestPlcAddressTable.Create(1);
        foreach (string key in readKeys)
        {
            Assert.True(table.TryResolve(key, out HardwareAddressPoint p), $"缺少逻辑键 {key}");
            Assert.Equal(AddressAccess.Read, p.Address.Access);
        }
    }

    [Fact]
    public void Create_CommandAndParameterAddresses_Writeonly()
    {
        // 参数下发（Float/Int）与命令位：Write 允许、Read 拒绝
        string[] writeKeys =
        [
            nameof(TorqueTestPlcAddresses.TestBackPauseTimeAddr),
            nameof(TorqueTestPlcAddresses.TestWaitTimeAddr),
            nameof(TorqueTestPlcAddresses.SpaceTimesAddr),
            nameof(TorqueTestPlcAddresses.TestStartPositionAddr),
            nameof(TorqueTestPlcAddresses.TestEndPositionAddr),
            nameof(TorqueTestPlcAddresses.PositionChangeSetPositionAddr),
            nameof(TorqueTestPlcAddresses.ZeroPointSetAddr),
            nameof(TorqueTestPlcAddresses.ManualSpeedAddr),
            nameof(TorqueTestPlcAddresses.TestReturnSpeedAddr),
            nameof(TorqueTestPlcAddresses.TestGoSpeedAddr),
            nameof(TorqueTestPlcAddresses.TestSpaceReturnSpeedAddr),
            nameof(TorqueTestPlcAddresses.TestSpaceGoSpeedAddr),
            nameof(TorqueTestPlcAddresses.AxisResetAddr),
            nameof(TorqueTestPlcAddresses.FaultSilencingAddr),
            nameof(TorqueTestPlcAddresses.JogPosAddr),
            nameof(TorqueTestPlcAddresses.JogNegAddr),
        ];

        IPlcAddressTable table = TorqueTestPlcAddressTable.Create(1);
        foreach (string key in writeKeys)
        {
            Assert.True(table.TryResolve(key, out HardwareAddressPoint p), $"缺少逻辑键 {key}");
            Assert.Equal(AddressAccess.Write, p.Address.Access);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Create_PhysicalAddresses_MirrorCreateForStation_SameSourceInvariant(int station)
    {
        // 权限表声明的物理地址必须逐键等于地址映射结果，否则「声明」与「实际读写」脱节
        TorqueTestPlcAddresses a = TorqueTestPlcAddresses.CreateForStation(station);
        IPlcAddressTable table = TorqueTestPlcAddressTable.Create(station);

        Assert.Equal(a.CollectFlagAddr, Resolve(table, nameof(a.CollectFlagAddr)).Address.PhysicalAddress);
        Assert.Equal(a.ScanFlagAddr, Resolve(table, nameof(a.ScanFlagAddr)).Address.PhysicalAddress);
        Assert.Equal(a.NowPositionAddr, Resolve(table, nameof(a.NowPositionAddr)).Address.PhysicalAddress);
        Assert.Equal(a.ServoAlarmAddr, Resolve(table, nameof(a.ServoAlarmAddr)).Address.PhysicalAddress);
        Assert.Equal(a.EmergencyStopAlarmAddr, Resolve(table, nameof(a.EmergencyStopAlarmAddr)).Address.PhysicalAddress);
        Assert.Equal(a.MaterialNotRemovedAlarmAddr, Resolve(table, nameof(a.MaterialNotRemovedAlarmAddr)).Address.PhysicalAddress);
        Assert.Equal(a.ZeroPointSetAddr, Resolve(table, nameof(a.ZeroPointSetAddr)).Address.PhysicalAddress);
    }

    [Fact]
    public void Create_KindAnnotations_MatchDataTypeSemantics()
    {
        // 抽查数据标注：报警位为布尔、握手标志为 Int16、变位次数为 Int32、速度/位置为 Float
        IPlcAddressTable table = TorqueTestPlcAddressTable.Create(1);

        Assert.Equal(AddressKind.Bool, Resolve(table, nameof(TorqueTestPlcAddresses.ServoAlarmAddr)).Address.Kind);
        Assert.Equal(AddressKind.Bool, Resolve(table, nameof(TorqueTestPlcAddresses.MaterialNotRemovedAlarmAddr)).Address.Kind);
        Assert.Equal(AddressKind.Int16, Resolve(table, nameof(TorqueTestPlcAddresses.CollectFlagAddr)).Address.Kind);
        Assert.Equal(AddressKind.Int32, Resolve(table, nameof(TorqueTestPlcAddresses.SpaceTimesAddr)).Address.Kind);
        Assert.Equal(AddressKind.Float, Resolve(table, nameof(TorqueTestPlcAddresses.TestBackPauseTimeAddr)).Address.Kind);
        Assert.Equal(AddressKind.Float, Resolve(table, nameof(TorqueTestPlcAddresses.NowPositionAddr)).Address.Kind);
    }

    private static HardwareAddressPoint Resolve(IPlcAddressTable table, string logicalKey)
    {
        Assert.True(table.TryResolve(logicalKey, out HardwareAddressPoint point), $"缺少逻辑键 {logicalKey}");
        return point;
    }
}
