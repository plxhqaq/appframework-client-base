using AppFramework.Data.Processing.Models;
using AppFramework.Module.Capacitance.Protocol;
using AppFramework.Module.Capacitance.Testing;

namespace AppFramework.Module.Capacitance.Models;

public sealed record SectionValidationError(string Key, string Member);

public static class CapacitanceSectionValidator
{
    public const int PlcBlockWords = 32;
    public const int PhysicalChannelCount = 16;

    public static IReadOnlyList<SectionValidationError> ValidateProfile(
        CapacitanceProfileSection profile, CapacitanceDefinition? definition = null,
        ICapacitanceEngine? engine = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (definition is not null && profile.ModuleId != definition.ModuleId)
            errors.Add(new("RT_Err_ModuleId", nameof(profile.ModuleId)));
        if (profile.ChannelCount is < 1 or > PhysicalChannelCount)
            errors.Add(new("RT_Err_ChannelCount", nameof(profile.ChannelCount)));
        if (profile.Channels.Count != profile.ChannelCount)
            errors.Add(new("RT_Err_ChannelCountMismatch", nameof(profile.Channels)));
        if (!profile.Channels.Any(c => c.Enabled))
            errors.Add(new("RT_Err_NoEnabledTestItem", nameof(profile.Channels)));
        if (profile.TriggerTimeoutMs is < 1000 or > 120000)
            errors.Add(new("RT_Err_TriggerTimeout", nameof(profile.TriggerTimeoutMs)));
        if (!double.IsFinite(profile.Compensation))
            errors.Add(new("RT_Err_Compensation", nameof(profile.Compensation)));

        foreach (var group in profile.Channels.GroupBy(c => c.ChannelId))
        {
            if (group.Count() > 1) errors.Add(new("RT_Err_ChannelDuplicate", $"CH{group.Key}"));
            if (group.Key is < 1 or > PhysicalChannelCount)
                errors.Add(new("RT_Err_ChannelOutOfRange", $"CH{group.Key}"));
        }
        foreach (CapacitanceChannelConfig channel in profile.Channels.Where(c => c.Enabled))
        {
            string member = $"CH{channel.ChannelId}";
            if (!double.IsFinite(channel.Compensation)) errors.Add(new("RT_Err_Compensation", member));
            if (!double.IsFinite(channel.CorrectionK) || !double.IsFinite(channel.CorrectionB))
                errors.Add(new("RT_Err_Correction", member));
            if (!string.IsNullOrWhiteSpace(channel.RangeText))
            {
                RangeCollection range = RangeCollection.Parse(channel.RangeText);
                if (range.IsEmpty || range.Segments.Any(s => !double.IsFinite(s.Low) || !double.IsFinite(s.High) || s.High <= s.Low))
                    errors.Add(new("RT_Err_Limits", member));
            }
            else if (channel.LowerLimit is null || channel.UpperLimit is null)
                errors.Add(new("RT_Err_Limits", member));
            else if (!double.IsFinite(channel.LowerLimit.Value) || !double.IsFinite(channel.UpperLimit.Value)
                     || channel.LowerLimit >= channel.UpperLimit)
                errors.Add(new("RT_Err_LimitOrder", member));
        }
        if (engine is not null) errors.AddRange(engine.ValidateProfile(profile));
        return errors;
    }

    public static IReadOnlyList<SectionValidationError> ValidateStation(
        CapacitanceStationSection station, CapacitanceProfileSection profile)
    {
        List<SectionValidationError> errors = [];
        if (station.BarcodeLength is < 1 or > CapacitanceAddressTable.BarcodeCharCount)
            errors.Add(new("RT_Err_BarcodeLength", nameof(station.BarcodeLength)));
        if (station.NgRetryCount is < 0 or > 10) errors.Add(new("RT_Err_RetryCount", nameof(station.NgRetryCount)));
        if (station.PlcHeartbeatPeriodMs is < 100 or > 60000) errors.Add(new("PLC_Err_HeartbeatPeriod", nameof(station.PlcHeartbeatPeriodMs)));
        if (station.PlcHeartbeatTimeoutMs is < 100 or > 120000 || station.PlcHeartbeatTimeoutMs < station.PlcHeartbeatPeriodMs)
            errors.Add(new("PLC_Err_HeartbeatTimeout", nameof(station.PlcHeartbeatTimeoutMs)));
        List<CapacitanceSubStation> enabled = [.. station.SubStations.Where(s => s.Enabled)];
        if (enabled.Count == 0) errors.Add(new("RT_Err_NoEnabledSubStation", nameof(station.SubStations)));
        foreach (CapacitanceSubStation sub in enabled)
        {
            string member = string.IsNullOrWhiteSpace(sub.Name) ? "(未命名)" : sub.Name;
            if (string.IsNullOrWhiteSpace(sub.Name)) errors.Add(new("RT_Err_SubStationName", member));
            else if (enabled.Count(s => string.Equals(s.Name.Trim(), sub.Name.Trim(), StringComparison.OrdinalIgnoreCase)) > 1)
                errors.Add(new("RT_Err_SubStationNameDuplicate", member));
            if (sub.AddressStart < 0 || (long)sub.AddressStart + PlcBlockWords - 1 > ushort.MaxValue)
                errors.Add(new("RT_Err_AddressRange", member));
            if (sub.FirstChannel < 1 || sub.ChannelCount < 1 || sub.LastChannel > PhysicalChannelCount)
                errors.Add(new("RT_Err_ChannelRange", member));
            if (profile.Channels.Where(c => c.Enabled).All(c => c.ChannelId < sub.FirstChannel || c.ChannelId > sub.LastChannel))
                errors.Add(new("RT_Err_NoEnabledTestItem", member));
        }
        for (int i = 0; i < enabled.Count; i++)
            for (int j = i + 1; j < enabled.Count; j++)
            {
                CapacitanceSubStation a = enabled[i], b = enabled[j];
                if (a.FirstChannel <= b.LastChannel && b.FirstChannel <= a.LastChannel)
                    errors.Add(new("RT_Err_ChannelOverlap", $"{a.Name}/{b.Name}"));
                if ((long)a.AddressStart < (long)b.AddressStart + PlcBlockWords && (long)b.AddressStart < (long)a.AddressStart + PlcBlockWords)
                    errors.Add(new("RT_Err_AddressOverlap", $"{a.Name}/{b.Name}"));
            }
        return errors;
    }

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
