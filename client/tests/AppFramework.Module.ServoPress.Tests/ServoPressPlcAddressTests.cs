// ============================================================================
//  文件：ServoPressPlcAddressTests.cs
//  说明：伺服压机 PLC 地址模型与地址表断言（实施计划 §8.1）。
//        地址是「老程序 PLCUtils.InitAddress + 参数表」的单一事实源，写错一位
//        就是静默写坏 PLC 参数；地址表同时被参数下发器、调试卡片与权限守卫共用，
//        所以这里锁定：步序 H 区基址/步长/32 位双寄存器占位、校正与补偿点地址、
//        F4 单步触发、以及地址表对每个写入点的覆盖与读写权限。
// ============================================================================

using AppFramework.Hardware.Addressing;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary>
/// 地址计算与地址表断言。数值口径：《XINJE HPF 伺服压机参数表 250901》，
/// 老程序 D_OffSet = 0（单站不偏移）。
/// </summary>
public sealed class ServoPressPlcAddressTests
{
    // ---- 步序 H 区：基址 / 步长 / 越界裁剪 ----

    [Theory]
    [InlineData(1, 36864)]   // H0-00
    [InlineData(2, 36914)]   // 36864 + 1×50
    [InlineData(3, 36964)]
    [InlineData(64, 40014)]  // 36864 + 63×50（H2-49 段末）
    public void StepBaseAddress_MatchesParameterTable(int stepSortNumber, int expected)
    {
        Assert.Equal(expected, ServoPressPlcAddresses.StepBaseAddress(stepSortNumber));
    }

    [Theory]
    [InlineData(0, 36864)]    // 序号 0 按第 1 步裁剪（不允许基址落到 H 区之前）
    [InlineData(-7, 36864)]
    [InlineData(65, 40014)]   // 超上限按第 64 步裁剪（不得越过 H 区）
    [InlineData(1000, 40014)]
    public void StepBaseAddress_ClampsOutOfRange(int stepSortNumber, int expected)
    {
        Assert.Equal(expected, ServoPressPlcAddresses.StepBaseAddress(stepSortNumber));
    }

    [Fact]
    public void StepAddress_AddsFieldOffsetToStepBase()
    {
        Assert.Equal(36864 + 11, ServoPressPlcAddresses.StepAddress(1, 11));
        Assert.Equal(36914 + 46, ServoPressPlcAddresses.StepAddress(2, 46));
        Assert.Equal(40014 + 46, ServoPressPlcAddresses.StepAddress(64, 46));
    }

    [Fact]
    public void StepRegisterSpan_IsFiftyRegistersPerStep()
    {
        // 参数表每步固定 50 个寄存器：步序 N 的字段区不会越到步序 N+1 的基址
        Assert.Equal(50, ServoPressPlcAddresses.StepRegisterSpan);

        int lastFieldOfStep1 = ServoPressPlcAddresses.StepAddress(1, 47);
        Assert.True(lastFieldOfStep1 < ServoPressPlcAddresses.StepBaseAddress(2));
    }

    [Fact]
    public void StepWriteRegisterCount_Equals16BitPlusDoubleWidthOf32BitFields()
    {
        // 23 个字段：6 个 32 位（各占 2 个寄存器）+ 17 个 16 位 = 29 个寄存器
        Assert.Equal(29, ServoPressPlcAddresses.StepWriteRegisterCount);
        Assert.Equal(17 + (6 * 2), ServoPressPlcAddresses.StepWriteRegisterCount);
    }

    [Fact]
    public void StepAddress_DoubleWidthFieldsDoNotOverlapNeighbours()
    {
        // 32 位字段（+11、+20、+40、+42、+44、+46）占两个寄存器，不得与前一个 16 位字段重叠
        int[] doubleWidthOffsets = [11, 20, 40, 42, 44, 46];
        foreach (int offset in doubleWidthOffsets)
        {
            int low = ServoPressPlcAddresses.StepAddress(1, offset);
            int high = low + 1;

            // 每个 32 位字段结束后仍有下一个字段起始地址（不重叠且不越过步区）
            Assert.Equal(low + 2, ServoPressPlcAddresses.StepAddress(1, offset + 2));
            Assert.True(high < ServoPressPlcAddresses.StepBaseAddress(2));
        }
    }

    // ---- 校正 / 补偿 / F4 单步触发 ----

    [Fact]
    public void CalibrationAddresses_CoverTwentyPointsOfFourRegisters()
    {
        // G1-00 为使能（33024），点区从 G1-01 = 33025 起，20 点 × 4 寄存器 → 33104
        Assert.Equal("33024", ServoPressPlcAddresses.CalibrationEnable);
        Assert.Equal(33025, ServoPressPlcAddresses.CalibrationAddress(0, 0));
        Assert.Equal(33028, ServoPressPlcAddresses.CalibrationAddress(0, 3));
        Assert.Equal(33104, ServoPressPlcAddresses.CalibrationAddress(19, 3));
        Assert.Equal(
            ServoPressPlcAddresses.CalibrationPointBase + (20 * 4) - 1,
            ServoPressPlcAddresses.CalibrationAddress(19, 3));
    }

    [Fact]
    public void CompensationAddresses_CoverTenPointsOfTwoRegisters()
    {
        // 2560 使能 → 2561 起 10 点 × 2 寄存器（压力阈值 + 位置系数）
        Assert.Equal("2560", ServoPressPlcAddresses.CompensationEnable);
        Assert.Equal(2561, ServoPressPlcAddresses.CompensationAddress(0, 0));
        Assert.Equal(2562, ServoPressPlcAddresses.CompensationAddress(0, 1));
        Assert.Equal(2580, ServoPressPlcAddresses.CompensationAddress(9, 1));
    }

    [Theory]
    [InlineData(1, "9216")]    // F4-00
    [InlineData(2, "9217")]
    [InlineData(64, "9279")]   // F4-63
    [InlineData(0, "9216")]    // 越界裁剪到下界
    [InlineData(99, "9279")]   // 越界裁剪到上界
    public void SingleStepTrigger_MapsStepNumberToF4Register(int stepSortNumber, string expected)
    {
        Assert.Equal(expected, ServoPressPlcAddresses.SingleStepTrigger(stepSortNumber));
    }

    [Fact]
    public void P5_ReturnsRegisterNumberAsAddressText()
    {
        Assert.Equal("1354", ServoPressPlcAddresses.P5(1354));
        Assert.Equal("1380", ServoPressPlcAddresses.P5(1380));
    }

    // ---- 地址表（权限守卫 / 调试卡片共用） ----

    [Fact]
    public void AddressTable_CoversEveryStepFieldOfAll64Steps()
    {
        var table = ServoPressPlcAddressTable.Create(1);

        Assert.Equal(
            ServoPressStep.MaxSteps * 23,
            table.Points.Count(point => System.Text.RegularExpressions.Regex.IsMatch(point.LogicalKey, "^H\\d{2}_\\d{2}$")));
        Assert.Equal(
            ServoPressStep.MaxSteps,
            table.Points.Count(point => point.LogicalKey.StartsWith("F4_", StringComparison.Ordinal)));
        Assert.Equal(
            ServoPressPlcAddresses.CalibrationPointCount * ServoPressPlcAddresses.CalibrationRegistersPerPoint,
            table.Points.Count(point => point.LogicalKey.StartsWith("G1_", StringComparison.Ordinal)));
        Assert.Equal(
            ServoPressPlcAddresses.CompensationPointCount * ServoPressPlcAddresses.CompensationRegistersPerPoint,
            table.Points.Count(point => point.LogicalKey.StartsWith("Comp_", StringComparison.Ordinal)));
    }

    [Fact]
    public void AddressTable_StepRegisterIsAddressableByLogicalKey()
    {
        var table = ServoPressPlcAddressTable.Create(1);

        Assert.True(table.TryResolve("H01_00", out HardwareAddressPoint trigger));
        Assert.Equal("36864", trigger.Address.PhysicalAddress);
        Assert.Equal(AddressAccess.ReadWrite, trigger.Address.Access);

        Assert.True(table.TryResolve("H01_11", out HardwareAddressPoint targetPosition));
        Assert.Equal("36875", targetPosition.Address.PhysicalAddress);
        Assert.Equal(AddressKind.Int32, targetPosition.Address.Kind);

        Assert.True(table.TryResolve("H64_46", out HardwareAddressPoint lastStepPressureMax));
        Assert.Equal("40060", lastStepPressureMax.Address.PhysicalAddress);
        Assert.Equal(AddressKind.Int32, lastStepPressureMax.Address.Kind);
    }

    [Fact]
    public void AddressTable_SingleStepTriggerIsWriteOnly()
    {
        var table = ServoPressPlcAddressTable.Create(1);

        Assert.True(table.TryResolve("F4_00", out HardwareAddressPoint first));
        Assert.Equal("9216", first.Address.PhysicalAddress);
        Assert.Equal(AddressAccess.Write, first.Address.Access);

        Assert.True(table.TryResolve("F4_63", out HardwareAddressPoint last));
        Assert.Equal("9279", last.Address.PhysicalAddress);
    }

    [Theory]
    [InlineData("5376", AddressAccess.Read)]        // 使能状态：只读监视
    [InlineData("5377", AddressAccess.Read)]        // 状态字
    [InlineData("5383", AddressAccess.Read)]        // 当前压力
    [InlineData("1300", AddressAccess.Write)]       // 伺服使能：只写命令
    [InlineData("8960", AddressAccess.Write)]       // F3-00 运行触发
    [InlineData("1382", AddressAccess.Read)]        // NG 信号由 PLC 置位
    [InlineData("32773", AddressAccess.ReadWrite)]  // G0-05：需读回校验
    [InlineData("33024", AddressAccess.ReadWrite)]  // 校正使能
    public void AddressTable_DeclaresExpectedAccessForKeySignals(string address, AddressAccess expected)
    {
        var table = ServoPressPlcAddressTable.Create(1);

        Assert.True(table.TryResolveByAddress(address, out HardwareAddressPoint point));
        Assert.Equal(expected, point.Address.Access);
    }

    [Fact]
    public void AddressTable_LogicalKeysAreUnique()
    {
        // 逻辑键重复会让 TryResolve 随机命中一条（Dictionary 覆盖），
        // 物理地址允许重复（G0-05 与点动速度同址，语义别名），逻辑键不允许。
        var table = ServoPressPlcAddressTable.Create(1);
        string[] keys = [.. table.Points.Select(point => point.LogicalKey)];

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(keys.Length, table.Count);
    }

    [Fact]
    public void AddressTable_CountMatchesDeclaredSegments()
    {
        // 固定点 73 + 校正 80 + 补偿 20 + 步序 1472 + F4 64
        var table = ServoPressPlcAddressTable.Create(1);

        Assert.Equal(73 + 80 + 20 + (ServoPressStep.MaxSteps * 23) + ServoPressStep.MaxSteps, table.Count);
    }

    [Fact]
    public void AddressTable_IsStationNumberIndependent()
    {
        // 老程序各工位地址相同（D_OffSet = 0）：多工位靠多 PLC 实例区分，不做寄存器偏移
        var station1 = ServoPressPlcAddressTable.Create(1);
        var station3 = ServoPressPlcAddressTable.Create(3);

        Assert.Equal(station1.Count, station3.Count);
        Assert.True(station3.TryResolve("H01_00", out HardwareAddressPoint point));
        Assert.Equal("36864", point.Address.PhysicalAddress);
    }

    [Fact]
    public void AddressTable_DeclaresDescriptionKeyForEveryPoint()
    {
        // 调试卡片与设备主页按 DescriptionKey 取词；缺失即显示空描述
        var table = ServoPressPlcAddressTable.Create(1);

        Assert.All(table.Points, point => Assert.False(string.IsNullOrWhiteSpace(point.Address.DescriptionKey)));
    }
}
