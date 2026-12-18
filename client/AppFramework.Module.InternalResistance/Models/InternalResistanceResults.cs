namespace AppFramework.Module.InternalResistance.Models;

/// <summary>单个通道本轮读数（Value=null 表示仪器未返回该通道）。</summary>
public sealed record InternalResistanceChannelReading(
    int ChannelId,
    string Label,
    double? Value,
    double? LowerLimit,
    double? UpperLimit,
    bool IsOk,
    double? RawValue = null,
    string? RawResponse = null);

/// <summary>单个子站一轮测试结果（每子站生成一条历史记录）。</summary>
public sealed record InternalResistanceSubStationResult(
    string SubStationName,
    string SerialNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<InternalResistanceChannelReading> Channels,
    int Attempts = 0,
    string DisplayUnit = InternalResistanceUnits.Default)
{
    public bool IsOk => Channels.Count > 0 && Channels.All(c => c.IsOk);
}

/// <summary>执行器结局：Result 恒有值，Error 非空表示仪器/通讯异常原因。</summary>
public sealed record InternalResistanceSubStationRunOutcome(
    InternalResistanceSubStationResult Result,
    string? Error);
