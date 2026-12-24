using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.PLC.Abstractions;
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
        if (profile.Channels.Count != 1)
            errors.Add(new("RT_Err_ChannelCount", nameof(profile.Channels)));
        if (!profile.Channels.Any(c => c.Enabled))
            errors.Add(new("RT_Err_NoEnabledTestItem", nameof(profile.Channels)));
        if (profile.TriggerTimeoutMs is < 1000 or > 120000)
            errors.Add(new("RT_Err_TriggerTimeout", nameof(profile.TriggerTimeoutMs)));
        if (profile.NgRetryCount is < 0 or > 10)
            errors.Add(new("RT_Err_RetryCount", nameof(profile.NgRetryCount)));
        if (!CapacitanceUnits.IsValid(profile.DisplayUnit))
            errors.Add(new("RT_Err_DisplayUnit", nameof(profile.DisplayUnit)));

        foreach (var group in profile.Channels.GroupBy(c => c.ChannelId))
        {
            if (group.Count() > 1) errors.Add(new("RT_Err_ChannelDuplicate", $"CH{group.Key}"));
            if (group.Key is < 1 or > PhysicalChannelCount)
                errors.Add(new("RT_Err_ChannelOutOfRange", $"CH{group.Key}"));
        }
        foreach (CapacitanceChannelConfig channel in profile.Channels.Where(c => c.Enabled))
        {
            string member = $"CH{channel.ChannelId}";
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
        if (!string.IsNullOrWhiteSpace(station.SerialNumberStartAddress)
            && !PlcAddressFormat.TryParseWordAddress(station.SerialNumberStartAddress, out _))
            errors.Add(new("RT_Err_SerialNumberStartAddress", nameof(station.SerialNumberStartAddress)));
        if (station.BarcodeLength is < 1 or > CapacitanceAddressTable.BarcodeCharCount)
            errors.Add(new("RT_Err_BarcodeLength", nameof(station.BarcodeLength)));
        if (station.ResultReceivedTimeoutMs is < 100 or > 60000)
            errors.Add(new("RT_Err_ResultReceivedTimeout", nameof(station.ResultReceivedTimeoutMs)));
        List<CapacitanceSubStation> enabled = [.. station.SubStations.Where(s => s.Enabled)];
        if (enabled.Count == 0) errors.Add(new("RT_Err_NoEnabledSubStation", nameof(station.SubStations)));
        foreach (CapacitanceSubStation sub in enabled)
        {
            string member = string.IsNullOrWhiteSpace(sub.Name) ? "(未命名)" : sub.Name;
            if (string.IsNullOrWhiteSpace(sub.Name)) errors.Add(new("RT_Err_SubStationName", member));
            else if (enabled.Count(s => string.Equals(s.Name.Trim(), sub.Name.Trim(), StringComparison.OrdinalIgnoreCase)) > 1)
                errors.Add(new("RT_Err_SubStationNameDuplicate", member));
        }
        return errors;
    }

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
