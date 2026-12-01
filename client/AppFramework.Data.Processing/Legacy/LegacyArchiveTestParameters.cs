namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 老程序档案中可与新模块档案段对齐的测试参数（扭力/虚位两工程导出字段同名同义）。
    /// 向导导入老档案时把这些值同步到当前档案的「测试参数」页；老档案里没有对应新字段的项
    /// （如 PositionChange_X_OffSet_Enable_Go）不在此列。
    /// </summary>
    public sealed class LegacyArchiveTestParameters
    {
        public double SpeedPos { get; init; } = 1;

        public double SpeedNeg { get; init; } = 1;

        public double SpaceSpeedPos { get; init; } = 1;

        public double SpaceSpeedNeg { get; init; } = 1;

        public double AngleLow { get; init; }

        public double AngleHigh { get; init; } = 170;

        public double BackPauseTime { get; init; } = 1.0;

        public double WaitTime { get; init; } = 1.0;

        public int SpaceTimes { get; init; } = 1;

        public bool TorqueChecked { get; init; }

        public double TorqueLimitLow { get; init; }

        public double TorqueLimitHigh { get; init; }

        public double TorqueLimitPercentLow { get; init; } = 0.9;

        public double TorqueLimitPercentHigh { get; init; } = 0.9;

        public bool PositionChangeEnableGo { get; init; }

        public bool PositionChangeXReverseEnableGo { get; init; }

        public double PositionChangeTorqueGo { get; init; }

        public double PositionChangePositionGo { get; init; }

        public double PositionChangeXTheoryPositionGo { get; init; }

        public bool StartCheckEnableZero { get; init; }

        public double StartCheckTorqueZero { get; init; }

        public double StartCheckAngleZero { get; init; }

        public bool StartCheckEnableTestStart { get; init; }

        public double StartCheckTorqueTestStart { get; init; }

        public int ReductionRatioNumerator { get; init; } = 18;

        public int ReductionRatioDenominator { get; init; } = 1;

        public double DegInterval { get; init; } = 0.1;

        public bool IsIgnoreOrigin { get; init; }

        public bool IsIgnoreMutationAngle { get; init; }

        public double AngleMutationInterval { get; init; } = 0.2;
    }
}
