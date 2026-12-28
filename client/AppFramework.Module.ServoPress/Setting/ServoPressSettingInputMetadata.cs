// ============================================================================
//  文件：ServoPressSettingInputMetadata.cs
//  说明：寄存器设置项的输入控件类型与选项定义（单一源头，供行 VM 与设置页 XAML 使用）：
//        · 仅 0/1 的开关项 → Switch；
//        · 有明确枚举语义的寄存器 → Enum 下拉；
//        · P5 IO 映射编码（00/01..0C/10/11..1C 等）→ IoMapping 下拉；
//        · 其余数值参数 → Number 数值输入框。
// ============================================================================

using AppFramework.Module.ServoPress.Addressing;

namespace AppFramework.Module.ServoPress.Setting;

/// <summary>设置项适用的输入控件类型。</summary>
public enum ServoPressSettingInputKind
{
    Number = 0,
    Switch = 1,
    Enum = 2,
    IoMapping = 3,
}

/// <summary>下拉选项：Value 为寄存器原始工程整数，Label 为界面显示文本。</summary>
public sealed record ServoPressSettingOption(long Value, string Label);

/// <summary>寄存器设置项输入类型与下拉选项解析。</summary>
internal static class ServoPressSettingInputMetadata
{
    private static readonly HashSet<string> SwitchCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "P0-05", "P0-53", "G0-03", "G0-28", "G0-31", "G0-56", "G0-70", "G0-72", "P5-77", "P5-78"
    };

    private static readonly HashSet<string> InputMappingCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "P5-20", "P5-24",
        "P5-80", "P5-81", "P5-82", "P5-83", "P5-84", "P5-85",
        "P5-86", "P5-87", "P5-88", "P5-89", "P5-90", "P5-91"
    };

    private static readonly IReadOnlyList<ServoPressSettingOption> InputMappingOptions = BuildInputMappingOptions();
    private static readonly IReadOnlyList<ServoPressSettingOption> OutputMappingOptions = BuildOutputMappingOptions();

    private static readonly Dictionary<string, IReadOnlyList<ServoPressSettingOption>> EnumOptions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["P0-03"] =
            [
                new(0, "0 · 不使能"),
                new(1, "1 · IO使能"),
                new(2, "2 · 软件使能"),
            ],
            ["G0-05"] =
            [
                new(0, "0 · 5K"),
                new(1, "1 · 1K"),
            ],
            ["G0-29"] =
            [
                new(0, "0 · 自动模式生效"),
                new(1, "1 · 手动模式生效"),
                new(2, "2 · 同时生效"),
            ],
            ["G0-30"] =
            [
                new(0, "0 · 原点开关信号回原"),
                new(1, "1 · 编码器绝对位置回原"),
            ],
            ["G0-50"] =
            [
                new(0, "0 · 启用软限位"),
                new(1, "1 · 启用硬限位"),
                new(2, "2 · 软硬限位同时生效"),
            ],
            ["G0-55"] =
            [
                new(0, "0 · 高电平触发/低电平撤销"),
                new(1, "1 · 上升沿触发（手动复位）"),
            ],
            ["G0-57"] =
            [
                new(0, "0 · 进入NG状态并执行NG动作"),
                new(1, "1 · 自动继续任务"),
                new(2, "2 · 暂停等待"),
            ],
            ["G0-58"] =
            [
                new(0, "0 · 回原时光幕不生效"),
                new(1, "1 · 自动继续回原"),
                new(2, "2 · 暂停等待"),
            ],
            ["G0-59"] =
            [
                new(0, "0 · 进入待机需手动复位回原"),
                new(1, "1 · 自动执行回原"),
            ],
            ["G0-60"] =
            [
                new(0, "0 · 需手动复位回原"),
                new(1, "1 · 自动复位回原"),
                new(2, "2 · 自动执行END"),
                new(3, "3 · 进入待机状态"),
            ],
            ["P5-70"] =
            [
                new(0, "0 · 初始化完成且无报警输出"),
                new(1, "1 · 使能后且无报警输出"),
            ],
            ["P5-76"] =
            [
                new(0, "0 · END步开始时输出"),
                new(1, "1 · END步结束时输出"),
            ],
        };

    public static ServoPressSettingInputKind ResolveKind(ServoPressRegisterDescriptor descriptor)
    {
        if (IsIoMappingCode(descriptor))
        {
            return ServoPressSettingInputKind.IoMapping;
        }

        if (SwitchCodes.Contains(descriptor.Code))
        {
            return ServoPressSettingInputKind.Switch;
        }

        return EnumOptions.ContainsKey(descriptor.Code)
            ? ServoPressSettingInputKind.Enum
            : ServoPressSettingInputKind.Number;
    }

    public static IReadOnlyList<ServoPressSettingOption> ResolveOptions(
        ServoPressRegisterDescriptor descriptor,
        ServoPressSettingInputKind kind)
    {
        if (kind == ServoPressSettingInputKind.IoMapping)
        {
            return InputMappingCodes.Contains(descriptor.Code) ? InputMappingOptions : OutputMappingOptions;
        }

        return kind == ServoPressSettingInputKind.Enum && EnumOptions.TryGetValue(descriptor.Code, out IReadOnlyList<ServoPressSettingOption>? options)
            ? options
            : [];
    }

    public static bool IsIoMappingCode(ServoPressRegisterDescriptor descriptor) =>
        descriptor.Category == ServoPressSettingCategory.IoMapping
        && descriptor.ValueKind == ServoPressSettingValueKind.Hex16
        && descriptor.MaxValue == 255;

    private static IReadOnlyList<ServoPressSettingOption> BuildInputMappingOptions()
    {
        List<ServoPressSettingOption> options =
        [
            new(0x00, "00 · 禁用"),
        ];
        for (int i = 1; i <= 12; i++)
        {
            options.Add(new(i, $"{i:X2} · Si{i} 正逻辑"));
        }
        options.Add(new(0x10, "10 · 始终有效"));
        for (int i = 1; i <= 12; i++)
        {
            options.Add(new(0x10 + i, $"{0x10 + i:X2} · Si{i} 负逻辑"));
        }
        return options;
    }

    private static IReadOnlyList<ServoPressSettingOption> BuildOutputMappingOptions()
    {
        List<ServoPressSettingOption> options =
        [
            new(0x00, "00 · 禁用"),
        ];
        for (int i = 1; i <= 8; i++)
        {
            options.Add(new(i, $"{i:X2} · SO{i} 正逻辑"));
        }
        options.Add(new(0x10, "10 · 始终有效"));
        for (int i = 1; i <= 8; i++)
        {
            options.Add(new(0x10 + i, $"{0x10 + i:X2} · SO{i} 负逻辑"));
        }
        return options;
    }
}
