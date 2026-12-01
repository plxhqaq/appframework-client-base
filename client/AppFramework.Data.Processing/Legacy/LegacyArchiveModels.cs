using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 老程序档案 JSON 的逐字段映射（以扭力工程 ExportArchiveModel 为准）。
    /// 老程序用 Newtonsoft 序列化：PascalCase 字段名、枚举存数字、<c>System.Drawing.Color</c> 存
    /// <c>{A,R,G,B,Name,...}</c> 对象、<c>LevelSettingModelList</c>/<c>TestMathExpression</c> 存数组。
    /// 字段名与老模型严格对齐，改名即等于破坏导入；未知字段由 <see cref="JsonExtensionData"/> 兜底接收。
    /// </summary>
    internal sealed class LegacyArchive
    {
        public string ArchiveName { get; set; } = string.Empty;

        /// <summary>总等级来源测试项 Id（<see cref="Guid.Empty"/> = 未指定）</summary>
        public Guid TestGradeBasis { get; set; }

        public List<LegacyTestParam> TestParams { get; set; } = [];

        public List<LegacyCalculateParam> CalculateTestParams { get; set; } = [];

        // ===== 采集相关（与模块档案段同名同义） =====
        public double DegInterval { get; set; } = 0.1;

        public bool IsIgnoreOrigin { get; set; }

        public bool IsIgnoreMutationAngle { get; set; }

        public double AngleMutationInterval { get; set; } = 0.2;

        // ===== 测试参数（与模块档案段同名同义） =====
        public double TestBackPauseTime { get; set; } = 1.0;

        public double TestWaitTime { get; set; } = 1.0;

        public double TestSpeedPos { get; set; } = 600;

        public double TestSpeedNeg { get; set; } = 600;

        public double TestSpaceSpeedPos { get; set; } = 1800;

        public double TestSpaceSpeedNeg { get; set; } = 1800;

        public double TestAngleLow { get; set; }

        public double TestAngleHigh { get; set; } = 170;

        public int TestSpaceTimes { get; set; } = 1;

        public bool TestTorqueChecked { get; set; }

        public double TestTorqueLimitLow { get; set; }

        public double TestTorqueLimitHigh { get; set; }

        public double TestTorqueLimitPercentLow { get; set; } = 0.9;

        public double TestTorqueLimitPercentHigh { get; set; } = 0.9;

        // ===== 变位参数 =====
        public bool PositionChange_Enable_Go { get; set; }

        public bool PositionChange_X_Reverse_Enable_Go { get; set; }

        public double PositionChange_Torque_Go { get; set; }

        public double PositionChange_Position_Go { get; set; }

        public double PositionChange_X_TheoryPosition_Go { get; set; }

        // ===== 启测力设置 =====
        public bool StartCheckEnable_Zero { get; set; }

        public double StartCheckTorque_Zero { get; set; }

        public double StartCheckAngle_Zero { get; set; }

        public bool StartCheckEnable_TestStart { get; set; }

        public double StartCheckTorque_TestStart { get; set; }

        // ===== 电机参数设置（老程序为 double，导入时取整） =====
        public double ReductionratioNumerator { get; set; } = 18;

        public double ReductionratioDenominator { get; set; } = 1;

        // ===== 档案级滤波：老程序在采集完成后统一对去程/回程曲线应用（见 StateCompleted） =====
        public int SmoothFilterType { get; set; }

        public int SmoothFilterTimes { get; set; } = 3;

        public int SmoothWindowSize { get; set; } = 3;

        public double SmoothFilterAlpha { get; set; } = 0.2;

        public double SmoothFilterCutoffFrequency { get; set; } = 10;

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    /// <summary>老程序测试项（对标新图 Output 节点 + 前置算法/校正链）。</summary>
    internal sealed class LegacyTestParam
    {
        public Guid Id { get; set; }

        public int SortNumber { get; set; } = -1;

        public string? TestName { get; set; }

        /// <summary>ArchiveTestType 数值（1-12/14-17/20-31 支持，0/13/18/19 舍弃）</summary>
        public int TestType { get; set; }

        public string? TorqueRange { get; set; }

        public string? AngleRange { get; set; }

        public double CompensationValueK { get; set; } = 1.0d;

        public double CompensationValueB { get; set; } = 0.0d;

        public bool IsHidden { get; set; }

        /// <summary>忽略判定显示（同时不计入总结果，但仍按范围计算 OK/NG）</summary>
        public bool IsIgnore { get; set; }

        public bool Enable { get; set; }

        public List<LegacyLevelSetting> LevelSettings { get; set; } = [];

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    /// <summary>老程序计算项（对标新图 Math.Expression → 校正 → Output）。</summary>
    internal sealed class LegacyCalculateParam
    {
        public Guid Id { get; set; }

        public int SortNumber { get; set; } = -1;

        public string? TestName { get; set; }

        /// <summary>ArchiveCalculateTestType 数值（仅 CustomFormula=0 支持）</summary>
        public int CalculateType { get; set; }

        public List<LegacySingleExpression>? CalculateExpression { get; set; }

        public string? SelectRange { get; set; }

        public string? JudgeRange { get; set; }

        public double CompensationValueK { get; set; } = 1.0d;

        public double CompensationValueB { get; set; } = 0.0d;

        public bool IsHidden { get; set; }

        public bool IsIgnore { get; set; }

        public bool Enable { get; set; }

        public List<LegacyLevelSetting> LevelSettings { get; set; } = [];

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    /// <summary>老程序分级规则（颜色在 JSON 里是 Newtonsoft 的 Color 对象）。</summary>
    internal sealed class LegacyLevelSetting
    {
        public string? LevelName { get; set; }

        public int LevelSortNumber { get; set; } = -1;

        public string? LevelJudgeRange { get; set; }

        [JsonConverter(typeof(LegacyColorJsonConverter))]
        public string LevelShowBackgroundColor { get; set; } = string.Empty;

        [JsonConverter(typeof(LegacyColorJsonConverter))]
        public string LevelShowForeColor { get; set; } = "#FF000000";

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    /// <summary>老程序表达式元素（Symbol=运算符/常量文本，Variable=变量引用）。</summary>
    internal sealed class LegacySingleExpression
    {
        /// <summary>SingleExpressionType：Symbol=0 / Variable=1 / Const=2</summary>
        public int ExpressionType { get; set; }

        public string? Symbol { get; set; }

        public LegacyVariable? Variable { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }

    /// <summary>
    /// 老程序表达式变量：<see cref="TestParamId"/> 精确指向被引用的测试项行，
    /// <see cref="ValueAxis"/> 决定取该行结果的 X 还是 Y。
    /// 导出时 <see cref="Index"/> 未赋值（全部为 0），变量名必须由导入方按出现顺序重建。
    /// </summary>
    internal sealed class LegacyVariable
    {
        public int Index { get; set; }

        public Guid TestParamId { get; set; }

        public string? Name { get; set; }

        public double Value { get; set; }

        /// <summary>VariableAxisType：None=0 / X=1 / Y=2 / XY=3</summary>
        public int ValueAxis { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtraFields { get; set; }
    }
}
