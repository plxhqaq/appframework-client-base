// ============================================================================
//  文件：ServoPressProfileSectionTests.cs
//  说明：档案段与步序模型断言（实施计划 §8.1「64 步上限与重排」）。
//        步序序号既是 PLC H 区任务序号（决定寄存器基址），也是结果合成与上传项名的
//        序号来源：越界不裁剪就会写到 H 区之外，重排错就会让上传项与档案显示错位。
// ============================================================================

using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary>步序 / 档案段模型断言。</summary>
public sealed class ServoPressProfileSectionTests
{
    [Fact]
    public void StepSortNumber_ClampsToOneThroughMaxSteps()
    {
        Assert.Equal(64, ServoPressStep.MaxSteps);

        Assert.Equal(1, new ServoPressStep { StepSortNumber = 0 }.StepSortNumber);
        Assert.Equal(1, new ServoPressStep { StepSortNumber = -3 }.StepSortNumber);
        Assert.Equal(64, new ServoPressStep { StepSortNumber = 65 }.StepSortNumber);
        Assert.Equal(64, new ServoPressStep { StepSortNumber = 4096 }.StepSortNumber);
        Assert.Equal(7, new ServoPressStep { StepSortNumber = 7 }.StepSortNumber);
    }

    [Fact]
    public void ActiveSteps_SortsAscendingBySortNumber_RegardlessOfListOrder()
    {
        ServoPressProfileSection section = new()
        {
            Steps =
            [
                new ServoPressStep { StepSortNumber = 3, StepName = "C", StepInstructioMode = (int)ServoStepInstructionMode.PositionMode },
                new ServoPressStep { StepSortNumber = 1, StepName = "A", StepInstructioMode = (int)ServoStepInstructionMode.PositionMode },
                new ServoPressStep { StepSortNumber = 2, StepName = "B", StepInstructioMode = (int)ServoStepInstructionMode.PositionMode },
            ],
        };

        Assert.Equal(
            ["A", "B", "C"],
            section.ActiveSteps.Select(step => step.StepName).ToArray());
        Assert.Equal([1, 2, 3], section.ActiveSteps.Select(step => step.StepSortNumber).ToArray());
    }

    [Fact]
    public void ActiveSteps_IsEmptyForEmptySection()
    {
        ServoPressProfileSection section = new();

        Assert.Empty(section.Steps);
        Assert.Empty(section.ActiveSteps);
    }

    [Fact]
    public void ModuleId_MatchesModuleConstant()
    {
        // 多态序列化判别器：与档案 ModuleId 不一致时档案段反序列化失败（步序全丢）
        Assert.Equal(ServoPressContext.ModuleIdValue, new ServoPressProfileSection().ModuleId);
        Assert.Equal("ServoPress", ServoPressContext.ModuleIdValue);
    }

    [Fact]
    public void Defaults_MatchOldProgramUnlimitedJudgeAnd300sTimeout()
    {
        ServoPressStep step = new();

        // 老程序缺省：位置 0..999999、压力 -10..999999 均视为「不限」，不参与判定
        Assert.Equal(0, step.StepPositiosMin);
        Assert.Equal(999999, step.StepPositiosMax);
        Assert.Equal(-10, step.StepPressureMin);
        Assert.Equal(999999, step.StepPressureMax);
        Assert.False(step.HasPositionJudge);
        Assert.False(step.HasPressureJudge);

        Assert.Equal(300, new ServoPressProfileSection().OverallTimeoutSeconds);
        Assert.Equal(string.Empty, new ServoPressProfileSection().SerialNumberPattern);
    }

    [Fact]
    public void JudgeFlags_TurnOnWhenThresholdNarrowed()
    {
        Assert.True(new ServoPressStep { StepPositiosMin = 1 }.HasPositionJudge);
        Assert.True(new ServoPressStep { StepPositiosMax = 999998 }.HasPositionJudge);
        Assert.True(new ServoPressStep { StepPressureMin = -9 }.HasPressureJudge);
        Assert.True(new ServoPressStep { StepPressureMax = 999998 }.HasPressureJudge);
    }

    [Fact]
    public void EnsureName_FallsBackToStepNumberAndTrims()
    {
        Assert.Equal("步序4", new ServoPressStep { StepName = string.Empty }.EnsureName(4));
        Assert.Equal("步序9", new ServoPressStep { StepName = "   " }.EnsureName(9));
        Assert.Equal("预压", new ServoPressStep { StepName = "  预压  " }.EnsureName(1));
    }

    [Fact]
    public void TimeTotalMs_CombinesHoursMinutesSecondsMilliseconds()
    {
        ServoPressStep step = new()
        {
            StepTimeHours = 1,
            StepTimeMinutes = 2,
            StepTimeSeconds = 3,
            StepTimeMilliseconds = 4,
        };

        Assert.Equal(3_723_004, step.TimeTotalMs);
    }

    [Fact]
    public void Clone_IsIndependentCopy()
    {
        ServoPressStep original = new()
        {
            StepSortNumber = 5,
            StepName = "保压",
            StepTargetPressure = 1500,
            StepPressureMax = 2000,
        };

        ServoPressStep copy = original.Clone();
        copy.StepName = "改名";
        copy.StepTargetPressure = 999;

        Assert.Equal("保压", original.StepName);
        Assert.Equal(1500, original.StepTargetPressure);
        Assert.Equal(5, copy.StepSortNumber);
        Assert.Equal(2000, copy.StepPressureMax);
    }

    [Fact]
    public void Steps_AllowFull64Steps()
    {
        ServoPressProfileSection section = new();
        for (int i = 1; i <= ServoPressStep.MaxSteps; i++)
        {
            section.Steps.Add(new ServoPressStep { StepSortNumber = i, StepName = $"步序{i}", StepInstructioMode = (int)ServoStepInstructionMode.PositionMode });
        }

        Assert.Equal(64, section.ActiveSteps.Count);
        Assert.Equal(1, section.ActiveSteps[0].StepSortNumber);
        Assert.Equal(64, section.ActiveSteps[^1].StepSortNumber);
    }

    [Fact]
    public void Validate_RequiresSignalFirstAndEndLast()
    {
        ServoPressProfileSection section = new()
        {
            Steps =
            [
                new ServoPressStep { StepSortNumber = 1, StepInstructioMode = (int)ServoStepInstructionMode.PositionMode, StepTriggerConditions = 0 },
                new ServoPressStep { StepSortNumber = 2, StepInstructioMode = (int)ServoStepInstructionMode.PositionMode, StepTriggerConditions = 0 },
            ]
        };
        IReadOnlyList<string> errors = section.Validate();
        Assert.Contains(errors, e => e.Contains("第 1 步", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("最后一条", StringComparison.Ordinal));

        section.Steps[0].StepTriggerConditions = 1;
        section.Steps[^1].StepInstructioMode = (int)ServoStepInstructionMode.EndToOriginal;
        Assert.Empty(section.Validate());
    }

    [Fact]
    public void Validate_DetectsEmptyOrDiscontinuousOrBadLimits()
    {
        Assert.NotEmpty(new ServoPressProfileSection().Validate());

        ServoPressProfileSection section = new()
        {
            Steps =
            [
                new ServoPressStep { StepSortNumber = 1, StepInstructioMode = 2, StepTriggerConditions = 1, StepPressureMin = 200, StepPressureMax = 100 },
                new ServoPressStep { StepSortNumber = 3, StepInstructioMode = 5, StepTriggerConditions = 0 },
            ]
        };
        IReadOnlyList<string> errors = section.Validate();
        Assert.Contains(errors, e => e.Contains("连续", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("位置最小值", StringComparison.Ordinal) || e.Contains("压力最小值", StringComparison.Ordinal));
    }

    [Fact]
    public void RangeSyncBinding_IsExplicitOnly_AndValidateChecksStepAndTarget()
    {
        ServoPressProfileSection profile = new()
        {
            Steps =
            [
                new ServoPressStep { StepSortNumber = 1, StepInstructioMode = 2, StepTriggerConditions = 1, StepTargetPressure = 150, StepPressureMin = 100, StepPressureMax = 200 },
                new ServoPressStep { StepSortNumber = 2, StepInstructioMode = 5, StepTriggerConditions = 0 },
            ]
        };

        // 不再自动/默认建立绑定：新档案无任何范围同步绑定
        Assert.Empty(profile.RangeSyncBindings);
        Assert.Null(typeof(ServoPressProfileSection).GetMethod("EnsureDefaultRangeSyncBinding"));

        PressureRangeSyncBinding binding = new()
        {
            OutputNodeId = "out_max_pressure",
            StepNumber = 1,
            Target = PressureRangeSyncBinding.TargetMaxPressure,
        };
        profile.RangeSyncBindings.Add(binding);
        Assert.Empty(profile.Validate());

        profile.RenumberSteps();
        Assert.Equal(1, binding.StepNumber);

        binding.StepNumber = 9;
        Assert.Contains(profile.Validate(), e => e.Contains("范围同步绑定的步序 9 不存在", StringComparison.Ordinal));

        binding.StepNumber = 1;
        binding.Target = "InvalidTarget";
        Assert.Contains(profile.Validate(), e => e.Contains("范围同步绑定的目标输入源非法", StringComparison.Ordinal));
    }
}
