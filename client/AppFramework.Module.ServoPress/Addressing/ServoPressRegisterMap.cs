// ============================================================================
//  文件：ServoPressRegisterMap.cs
//  说明：信捷 HPF 伺服压机寄存器单一事实源（设置项 + 监控/命令地址 + 步序模板）。
//        《XINJE HPF伺服专机（伺服压机）参数表 250901》+ 审计确认补入项：
//          · 步序 64 步（每步 50 寄存器，文档仅列前 24 步）
//          · 物料检测 P5-91(1371) / U5-17 bit13 / NG 码 51
//          · 位置补偿 PA-00..（2560 开关 + 10 组 int32 阈值/补偿值）
//        数值单位：描述符 DefaultValue/Min/Max 均为“寄存器工程整数”：
//          32 位字段为低字在前组合后的 int32/uint32；压力类字段为 kgf(kg)；
//          位置/速度带 Scale 以便界面换算（0.01mm / 0.1mm/s）。
// ============================================================================

namespace AppFramework.Module.ServoPress.Addressing;

/// <summary>硬件设置寄存器分类（硬件设置页按 6 页签归并展示）。</summary>
public enum ServoPressSettingCategory
{
    ConnectionAcquisitionUnit = 0,
    MechanicalHoming = 1,
    SensorPressure = 2,
    LimitSafety = 3,
    IoMapping = 4,
    CompensationMaterial = 5,
    Trigger = 6,
    ClosedLoop = 7,
    Calibration = 8
}

/// <summary>寄存器值类型（决定读写拆字与有符号解释）。</summary>
public enum ServoPressSettingValueKind
{
    Unsigned16 = 0,
    Signed16 = 1,
    Hex16 = 2,
    Unsigned32 = 3,
    Signed32 = 4
}

/// <summary>一条可读写的压机参数描述（寄存器级元数据 + 界面语义）。</summary>
public sealed record ServoPressRegisterDescriptor(
    string Code,
    string DisplayName,
    ushort Address,
    int RegisterCount,
    ServoPressSettingValueKind ValueKind,
    double Scale,
    string Unit,
    long DefaultValue,
    long MinValue,
    long MaxValue,
    ServoPressSettingCategory Category,
    string Description = "")
{
    public bool Is32Bit => RegisterCount == 2;

    /// <summary>压力类字段（界面按显示单位换算）。</summary>
    public bool IsPressure => Unit is "kgf" or "kg";
}

/// <summary>步序字段模板（偏移相对步基址，H 区每步 50 寄存器）。</summary>
public sealed record ServoPressStepFieldDescriptor(
    int Offset,
    string Code,
    string DisplayName,
    int RegisterCount,
    ServoPressSettingValueKind ValueKind,
    double Scale,
    string Unit,
    long DefaultValue,
    long MinValue,
    long MaxValue,
    string Description = "");

public static partial class ServoPressRegisterCatalog
{
    private static readonly Lazy<IReadOnlyList<ServoPressRegisterDescriptor>> LazyAll = new(() =>
    {
        List<ServoPressRegisterDescriptor> list = [];
        AddCatalog(list);
        return list;
    });

    private static readonly Lazy<IReadOnlyDictionary<string, ServoPressRegisterDescriptor>> LazyByCode = new(() =>
        LazyAll.Value.ToDictionary(d => d.Code, StringComparer.OrdinalIgnoreCase));

    private static readonly Lazy<IReadOnlyDictionary<ushort, ServoPressRegisterDescriptor>> LazyByAddress = new(() =>
    {
        Dictionary<ushort, ServoPressRegisterDescriptor> map = [];
        foreach (ServoPressRegisterDescriptor d in LazyAll.Value)
        {
            map[d.Address] = d;
        }
        return map;
    });

    /// <summary>全部设置寄存器描述（系统/IO/位置补偿/校正；不含步序）。</summary>
    public static IReadOnlyList<ServoPressRegisterDescriptor> All => LazyAll.Value;

    /// <summary>按功能码查找。</summary>
    public static ServoPressRegisterDescriptor? Find(string code) =>
        LazyByCode.Value.TryGetValue(code, out ServoPressRegisterDescriptor? d) ? d : null;

    /// <summary>按起始寄存器地址查找。</summary>
    public static ServoPressRegisterDescriptor? FindByAddress(ushort address) =>
        LazyByAddress.Value.TryGetValue(address, out ServoPressRegisterDescriptor? d) ? d : null;

    /// <summary>按分类筛选（保持定义顺序）。</summary>
    public static IReadOnlyList<ServoPressRegisterDescriptor> ByCategory(ServoPressSettingCategory category) =>
        [.. All.Where(d => d.Category == category)];

    /// <summary>取某条参数的默认值；未知功能码抛异常（防止拼错 key）。</summary>
    public static long DefaultOf(string code) =>
        Find(code)?.DefaultValue ?? throw new KeyNotFoundException($"未知压机参数功能码：{code}");

    /// <summary>
    /// 写入设备参数的安全策略：压机运行/使能时固件会拒绝部分寄存器写入，
    /// 所有设备级参数（非步序 H 区）统一在写入前断开使能；步序参数不经过此清单、无需断使能。
    /// </summary>
    public static bool RequiresServoDisabledForWrite(string code) =>
        Find(code) is not null;

    /// <summary>修改后需断电重启才生效的参数（P0-05 旋转方向、G0-72 外部光栅尺计数方向）。</summary>
    public static bool RequiresPowerCycle(string code) =>
        code.Equals("P0-05", StringComparison.OrdinalIgnoreCase)
        || code.Equals("G0-72", StringComparison.OrdinalIgnoreCase);

    public static bool RequiresPowerCycle(ServoPressRegisterDescriptor descriptor) =>
        RequiresPowerCycle(descriptor.Code);

    /// <summary>
    /// 步序字段模板（29 个寄存器 / 23 个字段；32 位字段为 2 寄存器）。
    /// 参数表字段说明见 ServoPressStepFieldRules；每个字段偏移固定。
    /// </summary>
    public static IReadOnlyList<ServoPressStepFieldDescriptor> StepFields { get; } =
    [
        new(0, "H+00", "触发条件", 1, ServoPressSettingValueKind.Hex16, 1, "-", 0, 0, 15, "0 自动 /1 启动运行信号 /2 独立参数触发"),
        new(1, "H+01", "指令模式", 1, ServoPressSettingValueKind.Hex16, 1, "-", 0, 0, 6, "0 不启用 /1 位置 /2 压力 /3 速度 /4 等待 /5 END-寻原 /6 END-回到指定位置"),
        new(2, "H+02", "完成条件", 1, ServoPressSettingValueKind.Hex16, 1, "-", 0, 0, 2, "压力：0 外部信号 /1 位置到达 /2 时间到达；速度：0 外部 /1 位置到达 /2 压力到达"),
        new(8, "H+08", "完成输出信号", 1, ServoPressSettingValueKind.Unsigned16, 1, "-", 0, 0, 8, "0=不输出，1..8=SO1..SO8"),
        new(9, "H+09", "光幕信号生效", 1, ServoPressSettingValueKind.Hex16, 1, "-", 1, 0, 1, "0 不生效 /1 生效"),
        new(10, "H+10", "绝对/相对位置", 1, ServoPressSettingValueKind.Hex16, 1, "-", 0, 0, 1, "0 绝对 /1 相对"),
        new(11, "H+11", "目标位置", 2, ServoPressSettingValueKind.Signed32, 0.01, "mm", 0, int.MinValue, int.MaxValue, "寄存器 0.01mm，int32"),
        new(15, "H+15", "速度/速度限制", 1, ServoPressSettingValueKind.Unsigned16, 0.1, "mm/s", 100, 1, 65535, "寄存器 0.1mm/s"),
        new(16, "H+16", "加速时间", 1, ServoPressSettingValueKind.Unsigned16, 1, "ms", 50, 1, 65535, ""),
        new(17, "H+17", "减速时间", 1, ServoPressSettingValueKind.Unsigned16, 1, "ms", 50, 1, 65535, ""),
        new(20, "H+20", "目标压力", 2, ServoPressSettingValueKind.Signed32, 1, "kgf", 0, int.MinValue, int.MaxValue, "寄存器 kgf，int32；界面按显示单位换算"),
        new(22, "H+22", "PID 比例增益", 1, ServoPressSettingValueKind.Unsigned16, 1, "-", 50, 0, 65535, ""),
        new(23, "H+23", "PID 积分增益", 1, ServoPressSettingValueKind.Unsigned16, 1, "-", 50, 0, 65535, ""),
        new(24, "H+24", "PID 微分增益", 1, ServoPressSettingValueKind.Unsigned16, 1, "-", 0, 0, 65535, ""),
        new(26, "H+26", "PID 系数", 1, ServoPressSettingValueKind.Unsigned16, 1, "-", 100, 0, 65535, ""),
        new(36, "H+36", "时间-小时", 1, ServoPressSettingValueKind.Unsigned16, 1, "h", 0, 0, 65535, ""),
        new(37, "H+37", "时间-分钟", 1, ServoPressSettingValueKind.Unsigned16, 1, "min", 0, 0, 59, ""),
        new(38, "H+38", "时间-秒", 1, ServoPressSettingValueKind.Unsigned16, 1, "s", 0, 0, 59, ""),
        new(39, "H+39", "时间-毫秒", 1, ServoPressSettingValueKind.Unsigned16, 1, "ms", 0, 0, 999, ""),
        new(40, "H+40", "位置最小值", 2, ServoPressSettingValueKind.Signed32, 0.01, "mm", 0, int.MinValue, int.MaxValue, "寄存器 0.01mm，int32"),
        new(42, "H+42", "位置最大值", 2, ServoPressSettingValueKind.Signed32, 0.01, "mm", 999999, int.MinValue, int.MaxValue, "寄存器 0.01mm，int32"),
        new(44, "H+44", "压力最小值", 2, ServoPressSettingValueKind.Signed32, 1, "kgf", -10, int.MinValue, int.MaxValue, "寄存器 kgf，int32"),
        new(46, "H+46", "压力最大值", 2, ServoPressSettingValueKind.Signed32, 1, "kgf", 999999, int.MinValue, int.MaxValue, "寄存器 kgf，int32"),
    ];

    /// <summary>
    /// 步序文档字段的连续合并段（每段长度；不写保留位 +13/+14 等）。
    /// +0..+2(3), +8..+12(5), +15..+17(3), +20..+24(5), +26(1), +36..+47(12)
    /// </summary>
    public static IReadOnlyList<(int Offset, int Length)> StepWriteSegments { get; } =
        [(0, 3), (8, 5), (15, 3), (20, 5), (26, 1), (36, 12)];

    /// <summary>步序写入寄存器总数（6 个 32 位 + 17 个 16 位 = 29）。</summary>
    public const int StepWriteRegisterCount = 29;

    /// <summary>按步序字段 + 偏移查找字段模板。</summary>
    public static ServoPressStepFieldDescriptor? FindStepField(int offset) =>
        StepFields.FirstOrDefault(f => f.Offset == offset);
}
