using AppFramework.Module.InternalResistance.Protocol;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>段校验错误：Key 为 i18n 资源键，Member 为出错字段/通道名。</summary>
public sealed record SectionValidationError(string Key, string Member);

/// <summary>档案段与工位段纯校验（不依赖语言/UI，便于单测）。</summary>
public static class InternalResistanceSectionValidator
{
    /// <summary>PLC 地址块宽度（字）</summary>
    public const int PlcBlockWords = 32;
    public const int PhysicalChannelCount = 16;

    public static IReadOnlyList<SectionValidationError> ValidateProfile(InternalResistanceProfileSection profile)
    {
        List<SectionValidationError> errors = [];

        if (profile.ChannelCount is < 1 or > PhysicalChannelCount)
        {
            errors.Add(new("IR_Err_ProfileChannelCount", nameof(profile.ChannelCount)));
        }

        if (profile.ComparatorMode is null
            || (!profile.ComparatorMode.Equals("ATOL", StringComparison.OrdinalIgnoreCase)
                && !profile.ComparatorMode.Equals("PTOL", StringComparison.OrdinalIgnoreCase)
                && !profile.ComparatorMode.Equals("ABS", StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new("IR_Err_ComparatorMode", nameof(profile.ComparatorMode)));
        }

        if (profile.TriggerTimeoutMs is < 1000 or > 120000)
        {
            errors.Add(new("IR_Err_TriggerTimeout", nameof(profile.TriggerTimeoutMs)));
        }

        if (profile.Channels.Count != profile.ChannelCount)
        {
            errors.Add(new("IR_Err_ChannelCountMismatch", nameof(profile.ChannelCount)));
        }

        foreach (IGrouping<int, InternalResistanceChannelConfig> group in profile.Channels.GroupBy(c => c.ChannelId))
        {
            if (group.Count() > 1)
            {
                errors.Add(new("IR_Err_ChannelDuplicate", $"CH{group.Key}"));
            }
            if (group.Key is < 1 or > PhysicalChannelCount)
            {
                errors.Add(new("IR_Err_ChannelOutOfRange", $"CH{group.Key}"));
            }
        }

        foreach (InternalResistanceChannelConfig channel in profile.Channels.Where(c => c.Enabled))
        {
            if (!double.IsFinite(channel.Compensation))
            {
                errors.Add(new("IR_Err_ChannelCompensation", $"CH{channel.ChannelId}"));
            }
            if (!double.IsFinite(channel.CorrectionK) || !double.IsFinite(channel.CorrectionB))
            {
                errors.Add(new("IR_Err_ChannelCorrection", $"CH{channel.ChannelId}"));
            }
            if (channel.LowerLimit is null || channel.UpperLimit is null)
            {
                errors.Add(new("IR_Err_ChannelLimits", $"CH{channel.ChannelId}"));
            }
            else if (!double.IsFinite(channel.LowerLimit.Value) || !double.IsFinite(channel.UpperLimit.Value)
                || channel.LowerLimit >= channel.UpperLimit)
            {
                errors.Add(new("IR_Err_ChannelLimitOrder", $"CH{channel.ChannelId}"));
            }
        }

        return errors;
    }

    public static IReadOnlyList<SectionValidationError> ValidateStation(
        InternalResistanceStationSection station,
        InternalResistanceProfileSection profile)
    {
        List<SectionValidationError> errors = [];
        if (station.BarcodeLength is < 1 or > InternalResistanceAddressTable.BarcodeCharCount)
        {
            errors.Add(new("IR_Err_BarcodeLength", nameof(station.BarcodeLength)));
        }
        if (station.NgRetryCount is < 0 or > 10)
        {
            errors.Add(new("IR_Err_NgRetryCount", nameof(station.NgRetryCount)));
        }
        if (station.PlcHeartbeatPeriodMs is < 100 or > 60000)
        {
            errors.Add(new("PLC_Err_HeartbeatPeriod", nameof(station.PlcHeartbeatPeriodMs)));
        }
        if (station.PlcHeartbeatTimeoutMs is < 100 or > 120000 || station.PlcHeartbeatTimeoutMs < station.PlcHeartbeatPeriodMs)
        {
            errors.Add(new("PLC_Err_HeartbeatTimeout", nameof(station.PlcHeartbeatTimeoutMs)));
        }

        List<InternalResistanceSubStation> enabled = [.. station.SubStations.Where(s => s.Enabled)];
        if (enabled.Count == 0)
        {
            errors.Add(new("IR_Err_NoEnabledSubStation", nameof(station.SubStations)));
        }

        foreach (InternalResistanceSubStation sub in enabled)
        {
            string member = string.IsNullOrWhiteSpace(sub.Name) ? "(未命名)" : sub.Name;
            if (string.IsNullOrWhiteSpace(sub.Name))
            {
                errors.Add(new("IR_Err_SubStationName", member));
            }
            else if (enabled.Count(s => string.Equals(s.Name.Trim(), sub.Name.Trim(), StringComparison.OrdinalIgnoreCase)) > 1)
            {
                errors.Add(new("IR_Err_SubStationNameDuplicate", member));
            }
            long end = (long)sub.AddressStart + PlcBlockWords - 1;
            if (sub.AddressStart < 0 || end > ushort.MaxValue)
            {
                errors.Add(new("IR_Err_AddressRange", member));
            }
            if (sub.FirstChannel < 1 || sub.ChannelCount < 1 || sub.LastChannel > PhysicalChannelCount)
            {
                errors.Add(new("IR_Err_StationChannelRange", member));
            }
        }

        for (int i = 0; i < enabled.Count; i++)
        {
            for (int j = i + 1; j < enabled.Count; j++)
            {
                InternalResistanceSubStation a = enabled[i];
                InternalResistanceSubStation b = enabled[j];
                if (a.FirstChannel <= b.LastChannel && b.FirstChannel <= a.LastChannel)
                {
                    errors.Add(new("IR_Err_ChannelOverlap", $"{a.Name}/{b.Name}"));
                }
                if ((long)a.AddressStart < (long)b.AddressStart + PlcBlockWords
                    && (long)b.AddressStart < (long)a.AddressStart + PlcBlockWords)
                {
                    errors.Add(new("IR_Err_AddressOverlap", $"{a.Name}/{b.Name}"));
                }
            }
        }

        return errors;
    }
}
