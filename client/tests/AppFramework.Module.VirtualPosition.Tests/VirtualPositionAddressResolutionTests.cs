using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 虚位测试地址解析的纯逻辑入口：<see cref="VirtualPositionAddressSettings.Resolve"/> 与
/// <see cref="VirtualPositionAddressSettings.CheckAddress"/>。
///
/// 为什么走这两个入口而非直接测 CreateForStation：虚位地址是「配置驱动」的——
/// CreateForStation 经 ConfigManager 读取全局配置，断言其地址字面值会与开发机 / CI 上
/// 可能存在的配置文件耦合（不确定性）。而 CheckAddress 用的默认公式与 CreateForStation 的
/// 回退分支逐字一致，且是纯实例方法（无 IO / 无 ConfigManager），可确定性锁定默认布局。
/// ScanFlag 与 TorqueTest 同一口径：工位 1=240、2=242、3 及以上恒 236（不随 D 区偏移）。
/// </summary>
public sealed class VirtualPositionAddressResolutionTests
{
    [Fact]
    public void Resolve_EmptyGroup_FallsBackToDefault()
    {
        var group = new Dictionary<int, string>();

        Assert.Equal("232", VirtualPositionAddressSettings.Resolve(group, 1, "232"));
    }

    [Fact]
    public void Resolve_StationOverride_Wins()
    {
        var group = new Dictionary<int, string> { [3] = "9999" };

        // 命中站点取配置值，未命中站点回退默认公式
        Assert.Equal("9999", VirtualPositionAddressSettings.Resolve(group, 3, "436"));
        Assert.Equal("232", VirtualPositionAddressSettings.Resolve(group, 1, "232"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_BlankOverride_FallsBackToDefault(string blank)
    {
        var group = new Dictionary<int, string> { [2] = blank };

        Assert.Equal("332", VirtualPositionAddressSettings.Resolve(group, 2, "332"));
    }

    [Fact]
    public void CheckAddress_FillsDefaultLayout_ByLegacyOffsetFormula()
    {
        var s = new VirtualPositionAddressSettings();

        Assert.True(s.CheckAddress()); // 空配置 → 补齐 → 返回有改动

        // D 区：基址 + (站号-1)*100
        Assert.Equal("232", s.Address_CollectFlag[1]);
        Assert.Equal("332", s.Address_CollectFlag[2]);
        Assert.Equal("200", s.Address_TestBackPauseTime[1]);
        Assert.Equal("2000", s.Address_NowPosition[1]);
        Assert.Equal("2100", s.Address_NowPosition[2]);

        // L 区报警位：22528 + (站号-1) 为偏移，各告警位在基址上再加固定量
        Assert.Equal("23029", s.Address_ServoAlarm[1]);     // 501 + 22528
        Assert.Equal("23030", s.Address_ServoAlarm[2]);     // 501 + 22529
        Assert.Equal("23059", s.Address_EmergencyStopAlarm[1]); // 531 + 22528

        // 物料未取出无法复位：现场接线工位 1/2/3 = L128/L129/L130（128 + 22528 = 22656）
        Assert.Equal("22656", s.Address_MaterialNotRemovedAlarm[1]);
        Assert.Equal("22657", s.Address_MaterialNotRemovedAlarm[2]);
        Assert.Equal("22658", s.Address_MaterialNotRemovedAlarm[3]);
    }

    [Theory]
    [InlineData(1, "240")]
    [InlineData(2, "242")]
    [InlineData(3, "236")]   // 旧虚位 PLCUtils：else 分支也是 236，不随 D 区偏移
    [InlineData(4, "236")]
    [InlineData(10, "236")]
    public void CheckAddress_ScanFlag_HardcodedSpecialCases_MatchingTorqueTest(int station, string expected)
    {
        // 旧虚位 PLCUtils.InitAddress：i==0→240、i==1→242、i==2→236、else→236，与扭力逐字一致
        var s = new VirtualPositionAddressSettings();
        s.CheckAddress();

        Assert.Equal(expected, s.Address_ScanFlag[station]);
    }

    [Fact]
    public void CheckAddress_IsIdempotent_SecondCallReportsNoChange()
    {
        var s = new VirtualPositionAddressSettings();

        Assert.True(s.CheckAddress());     // 首次补齐
        Assert.False(s.CheckAddress());    // 已填满，二次无改动
    }

    [Fact]
    public void CheckAddress_PreservesExistingOverride()
    {
        var s = new VirtualPositionAddressSettings();
        s.Address_CollectFlag[1] = "7777"; // 现场覆盖

        s.CheckAddress();

        // 非空既有值不得被默认公式覆盖（幂等填充只补缺失/空）
        Assert.Equal("7777", s.Address_CollectFlag[1]);
    }

    [Fact]
    public void ResetToDefault_ClearsOverridesAndRefills()
    {
        var s = new VirtualPositionAddressSettings();
        s.CheckAddress();
        s.Address_CollectFlag[1] = "7777";

        s.ResetToDefault();

        Assert.Equal("232", s.Address_CollectFlag[1]); // 覆盖被清除并回到默认
    }
}
