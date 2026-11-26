using AppFramework.Module.ResistanceTest.Protocol;

namespace AppFramework.Module.ResistanceTest.Models;

public sealed record SectionValidationError(string Key, string Member);

public static class ResistanceTestSectionValidator
{
    public const int PlcBlockWords = 32;
    public const int PhysicalChannelCount = 16;

    public static IReadOnlyList<SectionValidationError> ValidateProfile(
        ResistanceTestProfileSection profile, ResistanceTestDefinition? definition = null)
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
        foreach (ResistanceTestChannelConfig channel in profile.Channels.Where(c => c.Enabled))
        {
            string member = $"CH{channel.ChannelId}";
            if (!double.IsFinite(channel.Compensation)) errors.Add(new("RT_Err_Compensation", member));
            if (channel.LowerLimit is null || channel.UpperLimit is null)
                errors.Add(new("RT_Err_Limits", member));
            else if (!double.IsFinite(channel.LowerLimit.Value) || !double.IsFinite(channel.UpperLimit.Value)
                     || channel.LowerLimit >= channel.UpperLimit)
                errors.Add(new("RT_Err_LimitOrder", member));
            if (profile.EngineKind == ResistanceTestEngineKind.LcrSerial
                && (channel.LowerLimit is < 0 || channel.UpperLimit is < 0))
                errors.Add(new("RT_Err_LimitOrder", member));
        }

        switch (profile.EngineKind)
        {
            case ResistanceTestEngineKind.Keithley2602:
                if (profile.TestVoltage != 5) errors.Add(new("RT_Err_Fixed5V", nameof(profile.TestVoltage)));
                if (!PositiveFinite(profile.CurrentLimitA)) errors.Add(new("RT_Err_CurrentLimit", nameof(profile.CurrentLimitA)));
                if (!PositiveFinite(profile.CurrentRangeA)) errors.Add(new("RT_Err_CurrentRange", nameof(profile.CurrentRangeA)));
                if (!PositiveFinite(profile.Nplc) || profile.Nplc > 10) errors.Add(new("RT_Err_Nplc", nameof(profile.Nplc)));
                if (!NonNegativeFinite(profile.SoakSeconds)) errors.Add(new("RT_Err_Soak", nameof(profile.SoakSeconds)));
                if (!NonNegativeFinite(profile.SampleOffsetSeconds)) errors.Add(new("RT_Err_SampleOffset", nameof(profile.SampleOffsetSeconds)));
                if (!PositiveFinite(profile.VoltageTolerancePercent) || profile.VoltageTolerancePercent > 100)
                    errors.Add(new("RT_Err_VoltageTolerance", nameof(profile.VoltageTolerancePercent)));
                if (!PositiveFinite(profile.MinReportableCurrentA)) errors.Add(new("RT_Err_MinCurrent", nameof(profile.MinReportableCurrentA)));
                if (profile.MinReportableCurrentA > profile.CurrentLimitA) errors.Add(new("RT_Err_MinCurrent", nameof(profile.MinReportableCurrentA)));
                if (profile.SerialChannel is < 1 or > 2) errors.Add(new("RT_Err_SerialChannel", nameof(profile.SerialChannel)));
                break;
            case ResistanceTestEngineKind.LcrSerial:
                if (!PositiveFinite(profile.FrequencyHz)) errors.Add(new("RT_Err_Frequency", nameof(profile.FrequencyHz)));
                if (!PositiveFinite(profile.AcVoltage)) errors.Add(new("RT_Err_AcVoltage", nameof(profile.AcVoltage)));
                if (profile.MeasurementFunction is not ("Cp" or "Cs" or "Lp" or "Ls" or "Z" or "D" or "Q"))
                    errors.Add(new("RT_Err_MeasureFunction", nameof(profile.MeasurementFunction)));
                if (profile.SetupCommands is null || !profile.SetupCommands.Any(c => !string.IsNullOrWhiteSpace(c)))
                    errors.Add(new("RT_Err_SetupCommands", nameof(profile.SetupCommands)));
                if (string.IsNullOrWhiteSpace(profile.QueryCommand)) errors.Add(new("RT_Err_QueryCommand", nameof(profile.QueryCommand)));
                break;
            case ResistanceTestEngineKind.Th2518A30:
                break;
            default:
                errors.Add(new("RT_Err_EngineKind", nameof(profile.EngineKind)));
                break;
        }
        return errors;
    }

    public static IReadOnlyList<SectionValidationError> ValidateStation(
        ResistanceTestStationSection station, ResistanceTestProfileSection profile)
    {
        List<SectionValidationError> errors = [];
        if (station.BarcodeLength is < 1 or > ResistanceTestAddressTable.BarcodeCharCount)
            errors.Add(new("RT_Err_BarcodeLength", nameof(station.BarcodeLength)));
        if (station.NgRetryCount is < 0 or > 10) errors.Add(new("RT_Err_RetryCount", nameof(station.NgRetryCount)));
        List<ResistanceTestSubStation> enabled = [.. station.SubStations.Where(s => s.Enabled)];
        if (enabled.Count == 0) errors.Add(new("RT_Err_NoEnabledSubStation", nameof(station.SubStations)));
        foreach (ResistanceTestSubStation sub in enabled)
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
                ResistanceTestSubStation a = enabled[i], b = enabled[j];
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
