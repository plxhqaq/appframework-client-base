// ============================================================================
//  文件：ServoPressStepFieldRulesTests.cs
//  说明：步序「指令模式 × 完成条件 → 生效参数」矩阵的逐格断言。
//        判据来自《XINJE HPF 伺服专机（伺服压机）参数表 250901》工作表「任务参数」
//        H0 各格的「该参数仅在以下模式生效！」，并与老程序 EditStepView.EnableUIControls()
//        互证。这里把它钉死的原因：显隐判据一旦写歪，用户就会在触摸屏上设了不生效的
//        参数（现场表现为「压力模式怎么压不动」），而界面看不出任何异常。
//        同时钉住三条边界：常显字段不落矩阵、同名寄存器随模式改名、缺省值提醒只看生效项。
// ============================================================================

using System.Reflection;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary><see cref="ServoPressStepFieldRules"/> 的矩阵、取词键与缺省值告警断言。</summary>
public sealed class ServoPressStepFieldRulesTests
{
    private const int Disable = (int)ServoStepInstructionMode.Disable;
    private const int PositionMode = (int)ServoStepInstructionMode.PositionMode;
    private const int PressureMode = (int)ServoStepInstructionMode.PressureMode;
    private const int SpeedMode = (int)ServoStepInstructionMode.SpeedMode;
    private const int WaitMode = (int)ServoStepInstructionMode.WaitMode;
    private const int EndOrigin = (int)ServoStepInstructionMode.EndToOriginal;
    private const int EndTarget = (int)ServoStepInstructionMode.EndToTargetLocation;

    private const int External = (int)ServoStepCompletionCondition.ExternalSignalInput;
    private const int PositionReached = (int)ServoStepCompletionCondition.ReachTheTargetPosition;
    private const int TimeOrPressure = (int)ServoStepCompletionCondition.ReachTheTimeOrReachThePressure;

    // ===== 矩阵逐格 =====

    [Theory]
    [InlineData(External)]
    [InlineData(PositionReached)]
    [InlineData(TimeOrPressure)]
    public void PositionMode_ShowsMotionAndPosition_Only(int completion)
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(PositionMode, completion);

        Assert.True(matrix.Speed);
        Assert.True(matrix.Acceleration);
        Assert.True(matrix.Deceleration);
        Assert.True(matrix.PositionAndMode);
        // 文档没给位置模式的完成条件语义（到位即完成），压力/PID/时间一概不生效
        Assert.False(matrix.Completion);
        Assert.False(matrix.TargetPressure);
        Assert.False(matrix.Pid);
        Assert.False(matrix.Time);
    }

    [Fact]
    public void PressureMode_WithPositionReached_AddsPositionAndHoldLimitTime()
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(PressureMode, PositionReached);

        Assert.True(matrix.Completion);
        Assert.True(matrix.Speed);
        Assert.True(matrix.TargetPressure);
        Assert.True(matrix.Pid);
        Assert.True(matrix.PositionAndMode);
        Assert.True(matrix.Time);
        Assert.False(matrix.Acceleration);
        Assert.False(matrix.Deceleration);
    }

    [Fact]
    public void PressureMode_WithTimeReached_HasPidHoldTime_ButNoPosition()
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(PressureMode, TimeOrPressure);

        Assert.True(matrix.Time);
        Assert.True(matrix.TargetPressure);
        Assert.True(matrix.Pid);
        Assert.False(matrix.PositionAndMode);
        Assert.False(matrix.Acceleration);
    }

    [Fact]
    public void PressureMode_WithExternalSignal_KeepsOnlySpeedPressurePid()
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(PressureMode, External);

        Assert.True(matrix.Completion);
        Assert.True(matrix.Speed);
        Assert.True(matrix.TargetPressure);
        Assert.True(matrix.Pid);
        Assert.False(matrix.PositionAndMode);
        Assert.False(matrix.Time);
    }

    [Fact]
    public void SpeedMode_WithPositionReached_ShowsTargetPositionNotPressure()
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(SpeedMode, PositionReached);

        Assert.True(matrix.Completion);
        Assert.True(matrix.Speed);
        Assert.True(matrix.Acceleration);
        Assert.True(matrix.PositionAndMode);
        Assert.False(matrix.TargetPressure);
    }

    [Fact]
    public void SpeedMode_WithPressureReached_ShowsTargetPressureNotPosition()
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(SpeedMode, TimeOrPressure);

        Assert.True(matrix.TargetPressure);
        Assert.False(matrix.PositionAndMode);
        Assert.False(matrix.Pid);
    }

    [Theory]
    [InlineData(External)]
    [InlineData(PositionReached)]
    [InlineData(TimeOrPressure)]
    public void SpeedMode_HasNoDecelerationAndNoTime(int completion)
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(SpeedMode, completion);

        Assert.False(matrix.Deceleration);
        Assert.False(matrix.Time);
    }

    [Theory]
    [InlineData(External)]
    [InlineData(PositionReached)]
    [InlineData(TimeOrPressure)]
    public void WaitMode_HasOnlyShaftWaitTime(int completion)
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(WaitMode, completion);

        Assert.True(matrix.Time);
        Assert.False(matrix.Completion);
        Assert.False(matrix.PositionAndMode);
        Assert.False(matrix.Speed);
        Assert.False(matrix.Acceleration);
        Assert.False(matrix.Deceleration);
        Assert.False(matrix.TargetPressure);
        Assert.False(matrix.Pid);
    }

    [Theory]
    [InlineData(External)]
    [InlineData(PositionReached)]
    [InlineData(TimeOrPressure)]
    public void EndToTargetLocation_ShowsBackSpeedAndTargetPosition(int completion)
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(EndTarget, completion);

        Assert.True(matrix.Speed);
        Assert.True(matrix.PositionAndMode);
        Assert.False(matrix.Completion);
        Assert.False(matrix.Acceleration);
        Assert.False(matrix.Deceleration);
        Assert.False(matrix.TargetPressure);
        Assert.False(matrix.Pid);
        Assert.False(matrix.Time);
    }

    [Theory]
    [InlineData(Disable)]
    [InlineData(EndOrigin)]
    [InlineData(99)] // 越界值按「无生效参数」处理，不得抛异常或落到默认分支之外
    public void DisabledModes_HaveNoEffectiveParameter_AtAll(int mode)
    {
        ServoPressStepFieldRules.Matrix matrix = ServoPressStepFieldRules.Resolve(mode, PositionReached);

        Assert.False(matrix.Completion);
        Assert.False(matrix.PositionAndMode);
        Assert.False(matrix.Speed);
        Assert.False(matrix.Acceleration);
        Assert.False(matrix.Deceleration);
        Assert.False(matrix.TargetPressure);
        Assert.False(matrix.Pid);
        Assert.False(matrix.Time);
        // 钉住边界：常显字段（触发/完成输出/光幕/判定上下限）不进矩阵，由视图直接显示
        Assert.Equal(default, matrix);
    }

    // ===== 随模式改名的取词键 =====

    [Theory]
    [InlineData(PositionMode, "SP_Fld_DownSpeed")]
    [InlineData(SpeedMode, "SP_Fld_DownSpeed")]
    [InlineData(PressureMode, "SP_Fld_SpeedLimit")]
    [InlineData(EndTarget, "SP_Fld_BackSpeed")]
    [InlineData(Disable, "SP_Fld_DownSpeed")]
    public void SpeedLabelKey_RenamesSameRegister_PerMode(int mode, string expectedKey) =>
        Assert.Equal(expectedKey, ServoPressStepFieldRules.SpeedLabelKey(mode));

    [Theory]
    [InlineData(WaitMode, External, "SP_Fld_ShaftWaitTime")]
    [InlineData(WaitMode, PositionReached, "SP_Fld_ShaftWaitTime")]
    [InlineData(PressureMode, PositionReached, "SP_Fld_HoldLimitTime")]
    [InlineData(PressureMode, TimeOrPressure, "SP_Fld_PidHoldTime")]
    [InlineData(PressureMode, External, "SP_Fld_Time")]
    [InlineData(PositionMode, PositionReached, "SP_Fld_Time")]   // 时间不生效：不借压力模式语义
    [InlineData(SpeedMode, TimeOrPressure, "SP_Fld_Time")]
    [InlineData(Disable, External, "SP_Fld_Time")]
    public void TimeLabelKey_PicksModeAwareKey(int mode, int completion, string expectedKey) =>
        Assert.Equal(expectedKey, ServoPressStepFieldRules.TimeLabelKey(mode, completion));

    [Theory]
    [InlineData(PressureMode, TimeOrPressure, "SP_Enum_Complete_TimeReached")]
    [InlineData(SpeedMode, TimeOrPressure, "SP_Enum_Complete_PressureReached")]
    [InlineData(PositionMode, TimeOrPressure, "SP_Enum_Complete_TimeOrPressure")]
    [InlineData(PressureMode, PositionReached, "SP_Enum_Complete_Position")]
    [InlineData(SpeedMode, External, "SP_Enum_Complete_External")]
    public void CompletionOptionKey_SplitsSameValueTwoMeanings(int mode, int value, string expectedKey) =>
        Assert.Equal(expectedKey, ServoPressStepFieldRules.CompletionOptionKey(mode, value));

    [Theory]
    [InlineData(PositionMode, "SP_Guide_Mode_Position")]
    [InlineData(PressureMode, "SP_Guide_Mode_Pressure")]
    [InlineData(SpeedMode, "SP_Guide_Mode_Speed")]
    [InlineData(WaitMode, "SP_Guide_Mode_Wait")]
    [InlineData(EndOrigin, "SP_Guide_Mode_EndOrigin")]
    [InlineData(EndTarget, "SP_Guide_Mode_EndTarget")]
    [InlineData(Disable, "SP_Guide_Mode_Disable")]
    public void ModeGuideKey_HasGuideForEveryMode(int mode, string expectedKey) =>
        Assert.Equal(expectedKey, ServoPressStepFieldRules.ModeGuideKey(mode));

    // ===== 缺省值提醒：只看当前模式生效的项 =====

    [Fact]
    public void SpeedDefault_IsWarnedOnlyWhenSpeedEffective()
    {
        Assert.Equal(
            "SP_Warn_SpeedDefault",
            ServoPressStepFieldRules.FirstRequiredWarningKey(
                ServoPressStepFieldRules.Resolve(PositionMode, PositionReached),
                new ServoPressStep { StepSpeedLimit = 0 }));

        // 等待模式没有速度项：速度为 0 不该刷屏
        Assert.Null(ServoPressStepFieldRules.FirstRequiredWarningKey(
            ServoPressStepFieldRules.Resolve(WaitMode, External),
            new ServoPressStep { StepSpeedLimit = 0, StepTimeSeconds = 5 }));
    }

    [Fact]
    public void TargetPressureDefault_IsTheFirstWarningForFreshPressureStep()
    {
        ServoPressStepFieldRules.Matrix pressure = ServoPressStepFieldRules.Resolve(PressureMode, External);

        // 速度缺省 1（老程序口径）即过校验，新建压力步首项被提醒的就是目标压力
        Assert.Equal(
            "SP_Warn_TargetPressureDefault",
            ServoPressStepFieldRules.FirstRequiredWarningKey(pressure, new ServoPressStep { StepSpeedLimit = 10 }));
        Assert.Equal(
            "SP_Warn_TargetPressureDefault",
            ServoPressStepFieldRules.FirstRequiredWarningKey(pressure, new ServoPressStep()));

        // 用户把速度清回 0 才优先提醒速度（提醒按设置顺序：速度 → 压力 → 位置 → 时间 → PID）
        Assert.Equal(
            "SP_Warn_SpeedDefault",
            ServoPressStepFieldRules.FirstRequiredWarningKey(pressure, new ServoPressStep { StepSpeedLimit = 0 }));
    }

    [Fact]
    public void TargetPositionDefault_WarnedWhenPositionEffective()
    {
        Assert.Equal(
            "SP_Warn_TargetPosDefault",
            ServoPressStepFieldRules.FirstRequiredWarningKey(
                ServoPressStepFieldRules.Resolve(PositionMode, PositionReached),
                new ServoPressStep { StepSpeedLimit = 10, StepTargetPositios = 0 }));
        Assert.Null(ServoPressStepFieldRules.FirstRequiredWarningKey(
            ServoPressStepFieldRules.Resolve(PositionMode, PositionReached),
            new ServoPressStep { StepSpeedLimit = 10, StepTargetPositios = 12_000 }));
    }

    [Fact]
    public void TimeDefault_WarnedForWaitMode_OnlyWhenAllZero()
    {
        ServoPressStepFieldRules.Matrix wait = ServoPressStepFieldRules.Resolve(WaitMode, External);

        Assert.Equal("SP_Warn_TimeDefault", ServoPressStepFieldRules.FirstRequiredWarningKey(wait, new ServoPressStep()));
        Assert.Null(ServoPressStepFieldRules.FirstRequiredWarningKey(
            wait, new ServoPressStep { StepTimeMilliseconds = 500 }));
    }

    [Fact]
    public void PidDefault_WarnedLast_WhenOtherPressureItemsSet()
    {
        ServoPressStepFieldRules.Matrix pressure = ServoPressStepFieldRules.Resolve(PressureMode, External);

        Assert.Equal(
            "SP_Warn_PidDefault",
            ServoPressStepFieldRules.FirstRequiredWarningKey(pressure, new ServoPressStep
            {
                StepSpeedLimit = 10,
                StepTargetPressure = 1500,
                StepPidProportionalGain = 0,
                StepPidIntegralGain = 0,
                StepPidDifferentialGain = 0,
                StepPidCoefficient = 0,
            }));

        // PID 任一项非 0 即视为已设
        Assert.Null(ServoPressStepFieldRules.FirstRequiredWarningKey(pressure, new ServoPressStep
        {
            StepSpeedLimit = 10,
            StepTargetPressure = 1500,
            StepPidCoefficient = 1,
        }));
    }

    [Fact]
    public void DisabledMode_HasNoWarning_EvenWithAllDefaults()
    {
        Assert.Null(ServoPressStepFieldRules.FirstRequiredWarningKey(
            ServoPressStepFieldRules.Resolve(Disable, External),
            new ServoPressStep()));
    }

    // ===== 弹窗写回：除序号外全字段覆盖 =====

    [Fact]
    public void CopyFrom_CoversEveryWritableField_ButNeverSortNumber()
    {
        PropertyInfo[] editable = typeof(ServoPressStep)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
            .ToArray();
        Assert.NotEmpty(editable);

        // 源步：每个可编辑字段都在其缺省值上加一档，保证「漏复制某个字段」一定能被测出
        ServoPressStep source = new();
        foreach (PropertyInfo property in editable)
        {
            if (property.Name == nameof(ServoPressStep.StepSortNumber))
            {
                continue;
            }

            property.SetValue(source, NextValue(property.GetValue(source)));
        }

        int sourceSortNumber = source.StepSortNumber;
        ServoPressStep target = new() { StepSortNumber = sourceSortNumber + 3 };
        target.CopyFrom(source);

        foreach (PropertyInfo property in editable)
        {
            if (property.Name == nameof(ServoPressStep.StepSortNumber))
            {
                // 序号即 PLC H 区基址与上传项序号，只能由列表重排管理
                Assert.Equal(sourceSortNumber + 3, target.StepSortNumber);
                continue;
            }

            object? expected = property.GetValue(source);
            object? actual = property.GetValue(target);
            Assert.True(
                Equals(expected, actual),
                $"字段 {property.Name} 未被 CopyFrom 覆盖（弹窗确定会丢值）");
        }
    }

    [Fact]
    public void CopyFrom_DoesNotAliasSource_ChangesAfterConfirmAreIndependent()
    {
        ServoPressStep source = new() { StepName = "预压", StepTargetPressure = 1200 };
        ServoPressStep target = new() { StepSortNumber = 2 };

        target.CopyFrom(source);
        source.StepName = "改名";
        source.StepTargetPressure = 999;

        Assert.Equal("预压", target.StepName);
        Assert.Equal(1200, target.StepTargetPressure);
        Assert.Equal(2, target.StepSortNumber);
    }

    [Fact]
    public void CopyFrom_RejectsNullSource() =>
        Assert.Throws<ArgumentNullException>(() => new ServoPressStep().CopyFrom(null!));

    /// <summary>在该字段的缺省值上加一档（int/其它类型各给确定值），用于制造「与源不同」的目标值。</summary>
    private static object NextValue(object? current) => current switch
    {
        int number => number + 7,
        string => "字段值",
        bool => true,
        _ => current ?? 1,
    };
}
