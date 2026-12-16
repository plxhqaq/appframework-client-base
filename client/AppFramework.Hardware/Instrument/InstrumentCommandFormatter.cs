using System.Text;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Instrument;

/// <summary>仪器指令集（当前三个仪表仅实现 SCPI；MODBUS 预留）。</summary>
public enum InstrumentCommandSet
{
    Scpi,
    Modbus
}

/// <summary>SCPI 指令结束符。</summary>
public enum InstrumentCommandDelimiter
{
    Lf,
    Cr,
    CrLf
}

/// <summary>SCPI 指令助记符大小写风格。</summary>
public enum InstrumentCommandCase
{
    Upper,
    Lower,
    Mixed
}

/// <summary>统一的指令格式化选项：分隔符 + 大小写 + 指令集。</summary>
public sealed record InstrumentCommandFormatOptions
{
    public InstrumentCommandSet CommandSet { get; init; } = InstrumentCommandSet.Scpi;

    public InstrumentCommandDelimiter Delimiter { get; init; } = InstrumentCommandDelimiter.Lf;

    public InstrumentCommandCase CommandCase { get; init; } = InstrumentCommandCase.Mixed;

    /// <summary>实际写入传输层的结束符文本。</summary>
    public string DelimiterText => Delimiter switch
    {
        InstrumentCommandDelimiter.Cr => "\r",
        InstrumentCommandDelimiter.CrLf => "\r\n",
        _ => "\n"
    };

    /// <summary>格式化指令正文（不含结束符）：去除首尾空白与尾随换行，按配置转换大小写（不改变引号内文本）。</summary>
    public string FormatLine(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        string text = command.Trim().TrimEnd('\r', '\n').Trim();
        return CommandCase == InstrumentCommandCase.Mixed ? text : ConvertCase(text, CommandCase == InstrumentCommandCase.Upper);
    }

    /// <summary>格式化送往仪表的完整报文（指令正文 + 结束符）。</summary>
    public string FormatCommand(string command)
    {
        string line = FormatLine(command);
        return line + DelimiterText;
    }

    private static string ConvertCase(string text, bool upper)
    {
        StringBuilder builder = new(text.Length);
        char quote = '\0';
        foreach (char c in text)
        {
            if (quote != '\0')
            {
                builder.Append(c);
                if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                builder.Append(c);
                continue;
            }

            builder.Append(upper ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }

    public static InstrumentCommandSet ParseCommandSet(string? value)
        => Enum.TryParse(value?.Trim(), ignoreCase: true, out InstrumentCommandSet parsed)
            ? parsed
            : InstrumentCommandSet.Scpi;

    public static InstrumentCommandDelimiter ParseDelimiter(string? value)
        => Enum.TryParse(value?.Trim(), ignoreCase: true, out InstrumentCommandDelimiter parsed)
            ? parsed
            : InstrumentCommandDelimiter.Lf;

    public static InstrumentCommandCase ParseCase(string? value)
        => Enum.TryParse(value?.Trim(), ignoreCase: true, out InstrumentCommandCase parsed)
            ? parsed
            : InstrumentCommandCase.Mixed;

    /// <summary>校验指令集是否已实现；MODBUS 当前一律拒绝并给出本地化提示。</summary>
    public void EnsureSupported()
    {
        if (CommandSet == InstrumentCommandSet.Modbus)
        {
            string message = LanguageManager.Instance.TryGet("HSW_Error_ModbusUnsupported")
                ?? "MODBUS 指令集暂未实现，当前仅支持 SCPI";
            throw new NotSupportedException(message);
        }
    }
}

/// <summary>三个仪器插件共用的「指令集 / 分隔符 / 大小写」连接参数声明与读取。</summary>
public static class InstrumentCommandPropertyFactory
{
    public const string CommandSetKey = "CommandSet";
    public const string CommandDelimiterKey = "CommandDelimiter";
    public const string CommandCaseKey = "CommandCase";

    private static readonly ChoiceOption[] CommandSetChoices =
    [
        new(nameof(InstrumentCommandSet.Scpi), "SCPI") { DisplayKey = "HSW_Opt_CommandSetScpi" },
        new(nameof(InstrumentCommandSet.Modbus), "MODBUS") { DisplayKey = "HSW_Opt_CommandSetModbus" }
    ];

    private static readonly ChoiceOption[] DelimiterChoices =
    [
        new(nameof(InstrumentCommandDelimiter.Lf), "LF"),
        new(nameof(InstrumentCommandDelimiter.Cr), "CR"),
        new(nameof(InstrumentCommandDelimiter.CrLf), "CRLF")
    ];

    private static readonly ChoiceOption[] CommandCaseChoices =
    [
        new(nameof(InstrumentCommandCase.Upper), "UPPER") { DisplayKey = "HSW_Opt_CaseUpper" },
        new(nameof(InstrumentCommandCase.Lower), "lower") { DisplayKey = "HSW_Opt_CaseLower" },
        new(nameof(InstrumentCommandCase.Mixed), "Mixed") { DisplayKey = "HSW_Opt_CaseMixed" }
    ];

    public static IReadOnlyList<ConnectionPropertyDescriptor> CreateProperties(InstrumentCommandDelimiter defaultDelimiter) =>
    [
        new()
        {
            Key = CommandSetKey,
            DisplayNameKey = "HSW_CommandSet",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(InstrumentCommandSet.Scpi),
            ChoicesProvider = static () => CommandSetChoices
        },
        new()
        {
            Key = CommandDelimiterKey,
            DisplayNameKey = "HSW_CommandDelimiter",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = defaultDelimiter.ToString(),
            ChoicesProvider = static () => DelimiterChoices
        },
        new()
        {
            Key = CommandCaseKey,
            DisplayNameKey = "HSW_CommandCase",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(InstrumentCommandCase.Mixed),
            ChoicesProvider = static () => CommandCaseChoices
        }
    ];

    public static InstrumentCommandFormatOptions Read(
        IReadOnlyList<ConnectionPropertyDescriptor> properties,
        InstrumentInstanceConfig config,
        InstrumentCommandDelimiter defaultDelimiter)
    {
        string commandSet = InstrumentConfigReader.GetString(properties, config, CommandSetKey);
        string delimiter = InstrumentConfigReader.GetString(properties, config, CommandDelimiterKey);
        string commandCase = InstrumentConfigReader.GetString(properties, config, CommandCaseKey);
        return new InstrumentCommandFormatOptions
        {
            CommandSet = InstrumentCommandFormatOptions.ParseCommandSet(commandSet),
            Delimiter = string.IsNullOrWhiteSpace(delimiter)
                ? defaultDelimiter
                : InstrumentCommandFormatOptions.ParseDelimiter(delimiter),
            CommandCase = InstrumentCommandFormatOptions.ParseCase(commandCase)
        };
    }
}
