using AppFramework.Module.TorqueTest.Models;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 扭力测试工位 PLC 地址映射 <see cref="TorqueTestPlcAddresses.CreateForStation"/>（纯静态函数）。
///
/// 为什么值得测：这是旧程序 PLCUtils.InitAddress 工位偏移规则的移植，是状态机与设备调试页
/// 所有读写的地址源头——一旦偏移基数、步长或特例分支漂移，整张地址表会系统性错位且现场难察觉。
/// 尤其 ScanFlag 是硬编码特例（工位 1=240、2=242、3 及以上恒 236，不随 D 区偏移增长），
/// 与 VirtualPosition 的同名特例逐字一致（两边旧程序 PLCUtils 完全相同），必须逐字锁定。
/// 该函数无 IO、无状态、不触碰 PLC，可确定性断言。
/// </summary>
public sealed class TorqueTestPlcAddressesTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 100)]
    [InlineData(3, 200)]
    [InlineData(5, 400)]
    [InlineData(10, 900)]
    public void CreateForStation_DRegion_BasePlusStrideTimesStationMinusOne(int station, int expectedD)
    {
        // D 区偏移 = (工位号-1)*100；抽查若干带代表性的 D 区地址
        TorqueTestPlcAddresses a = TorqueTestPlcAddresses.CreateForStation(station);

        Assert.Equal($"{200 + expectedD}", a.TestBackPauseTimeAddr);
        Assert.Equal($"{232 + expectedD}", a.CollectFlagAddr);
        Assert.Equal($"{270 + expectedD}", a.PositionChangeFlagAddr);
        Assert.Equal($"{1020 + expectedD}", a.ZeroPointSetAddr);
        Assert.Equal($"{2000 + expectedD}", a.NowPositionAddr);
    }

    [Theory]
    [InlineData(1, 22528)]
    [InlineData(2, 22529)]
    [InlineData(3, 22530)]
    [InlineData(10, 22537)]
    public void CreateForStation_LRegionAlarmBits_BaseOffsetPlusStationMinusOne(int station, int expectedL)
    {
        // L 区报警位偏移 = 22528 + (工位号-1)
        TorqueTestPlcAddresses a = TorqueTestPlcAddresses.CreateForStation(station);

        Assert.Equal($"{501 + expectedL}", a.ServoAlarmAddr);
        Assert.Equal($"{519 + expectedL}", a.GratingShieldingAlarmAddr);
        Assert.Equal($"{525 + expectedL}", a.BackToOriginAlarmAddr);
        Assert.Equal($"{531 + expectedL}", a.EmergencyStopAlarmAddr);
        // 物料未取出无法复位：现场接线为工位 1/2/3 = L128/L129/L130，同样落在「L 标号 + (工位号-1)」布局上
        Assert.Equal($"{128 + expectedL}", a.MaterialNotRemovedAlarmAddr);
    }

    [Theory]
    [InlineData(1, "240")]
    [InlineData(2, "242")]
    [InlineData(3, "236")]   // 特例：不随 D 区偏移增长
    [InlineData(4, "236")]
    [InlineData(10, "236")]
    public void CreateForStation_ScanFlag_HardcodedSpecialCaseDoesNotGrow(int station, string expected)
    {
        // 硬编码特例锁定：工位 3 及以上恒 "236"（偏离 D 区 +100/站 的偏移规律，与 VirtualPosition 同口径）
        TorqueTestPlcAddresses a = TorqueTestPlcAddresses.CreateForStation(station);

        Assert.Equal(expected, a.ScanFlagAddr);
    }

    [Fact]
    public void CreateForStation_StationOne_MatchesLegacyBaseline()
    {
        // 工位 1（d=0、l=22528）逐字对齐旧程序基线，作为回归锚点
        TorqueTestPlcAddresses a = TorqueTestPlcAddresses.CreateForStation(1);

        Assert.Equal("200", a.TestBackPauseTimeAddr);
        Assert.Equal("210", a.TestWaitTimeAddr);
        Assert.Equal("220", a.AutoSwitchAddr);
        Assert.Equal("222", a.AxisResetAddr);
        Assert.Equal("224", a.FaultSilencingAddr);
        Assert.Equal("226", a.JogPosAddr);
        Assert.Equal("228", a.JogNegAddr);
        Assert.Equal("230", a.GratingShieldingAddr);
        Assert.Equal("250", a.ScanShieldingAddr);
        Assert.Equal("232", a.CollectFlagAddr);
        Assert.Equal("240", a.ScanFlagAddr);
        Assert.Equal("234", a.TestEndFlagAddr);
        Assert.Equal("238", a.SpaceTimesAddr);
        Assert.Equal("272", a.TestRunNegFlagAddr);
        Assert.Equal("1022", a.TestStartPositionAddr);
        Assert.Equal("1024", a.TestEndPositionAddr);
        Assert.Equal("1026", a.PositionChangeSetPositionAddr);
        Assert.Equal("2050", a.ManualSpeedAddr);
        Assert.Equal("2060", a.TestReturnSpeedAddr);
        Assert.Equal("2070", a.TestGoSpeedAddr);
        Assert.Equal("2080", a.TestSpaceReturnSpeedAddr);
        Assert.Equal("2090", a.TestSpaceGoSpeedAddr);
        Assert.Equal("23029", a.ServoAlarmAddr);        // 501 + 22528
        Assert.Equal("23047", a.GratingShieldingAlarmAddr); // 519 + 22528
        Assert.Equal("23053", a.BackToOriginAlarmAddr);     // 525 + 22528
        Assert.Equal("23059", a.EmergencyStopAlarmAddr);    // 531 + 22528
        Assert.Equal("22656", a.MaterialNotRemovedAlarmAddr); // 128 + 22528（即 L128）
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void CreateForStation_StationBelowOne_ThrowsArgumentOutOfRange(int station)
    {
        // 工位号从 1 起；越界在计算偏移前即抛出（异常消息走 i18n 键 EXC_StationNumRange）
        Assert.Throws<ArgumentOutOfRangeException>(() => TorqueTestPlcAddresses.CreateForStation(station));
    }
}
