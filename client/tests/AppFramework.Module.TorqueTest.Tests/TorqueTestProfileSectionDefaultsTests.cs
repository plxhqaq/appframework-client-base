using System.Text.Json;
using AppFramework.Module.TorqueTest.Models;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 扭力档案段 <see cref="TorqueTestProfileSection"/> 的字段初始化默认值。
///
/// 为什么值得测：默认段由 ModuleProfileSectionRegistry.CreateDefaultSection 经
/// Activator.CreateInstance 用字段初始化器构造，仅作用于「新建档案」。历史默认 600/600/1800/1800
/// rpm 对实机过快（一般 1~5rpm），一旦有人误改初始化器或新增速度字段忘了设安全默认，
/// 会直接产出不安全的出厂档案。此处锁定四个速度默认值均为 1rpm 这一安全下限契约（纯内存、确定性）。
/// 另需锁定小精度契约：档案设置 UI 已把双精度字段限定到小数点后 3 位（SettingDecimalNumberUpDownStyle
/// DecimalPlaces=3），这里验证模型 + JSON 序列化不丢失这 3 位精度（否则 UI 能输入但存不了，将
/// 退化为整数，与需求相左）。
/// </summary>
public sealed class TorqueTestProfileSectionDefaultsTests
{
    [Fact]
    public void NewSection_SpeedDefaults_AreOneRpm()
    {
        TorqueTestProfileSection section = new();

        Assert.Equal(1d, section.SpeedPos);
        Assert.Equal(1d, section.SpeedNeg);
        Assert.Equal(1d, section.SpaceSpeedPos);
        Assert.Equal(1d, section.SpaceSpeedNeg);
    }

    [Fact]
    public void DecimalFields_RoundTripThreePlaces()
    {
        // 档案 UI 新样式将小数精度定到 3 位（SettingDecimalNumberUpDownStyle.DecimalPlaces=3），
        // 需验证模型 + System.Text.Json（生产档案序列化器）能保存这 3 位，避免“能输入不能保存”的错差。
        TorqueTestProfileSection section = new()
        {
            SpeedPos = 1.234,
            SpeedNeg = 2.345,
            SpaceSpeedPos = 0.567,
            SpaceSpeedNeg = 3.891,
            AngleLow = -45.123,
            AngleHigh = 170.456,
            BackPauseTime = 1.789,
            WaitTime = 0.001,
            TorqueLimitLow = 0.555,
            TorqueLimitHigh = 100.999,
            TorqueLimitPercentLow = 0.912,
            TorqueLimitPercentHigh = 1.098,
        };

        string json = JsonSerializer.Serialize(section);
        TorqueTestProfileSection restored = JsonSerializer.Deserialize<TorqueTestProfileSection>(json)!;

        Assert.Equal(1.234, restored.SpeedPos, 3);
        Assert.Equal(2.345, restored.SpeedNeg, 3);
        Assert.Equal(0.567, restored.SpaceSpeedPos, 3);
        Assert.Equal(3.891, restored.SpaceSpeedNeg, 3);
        Assert.Equal(-45.123, restored.AngleLow, 3);
        Assert.Equal(170.456, restored.AngleHigh, 3);
        Assert.Equal(1.789, restored.BackPauseTime, 3);
        Assert.Equal(0.001, restored.WaitTime, 3);
        Assert.Equal(0.555, restored.TorqueLimitLow, 3);
        Assert.Equal(100.999, restored.TorqueLimitHigh, 3);
        Assert.Equal(0.912, restored.TorqueLimitPercentLow, 3);
        Assert.Equal(1.098, restored.TorqueLimitPercentHigh, 3);
    }
}
