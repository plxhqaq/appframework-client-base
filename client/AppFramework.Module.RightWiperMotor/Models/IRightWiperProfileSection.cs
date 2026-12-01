using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor.Models;

/// <summary>右边刷各测试类型档案段的公共视图，供工位主页与结果保存按测试类型复用。</summary>
public interface IRightWiperProfileSection : IModuleProfileSection
{
    IReadOnlyList<RightWiperNumericItemSetting> GetNumericItems();

    IReadOnlyList<RightWiperNumericItemSetting> GetOrderedNumericItems();

    IReadOnlyList<string> Validate();

    string DriveLetter { get; }

    string StationId { get; }

    string StationName { get; }

    string TestSite { get; }

    string ProjectName { get; }

    string OperatorId { get; }

    string TestSoftwareRevision { get; }

    string PcName { get; }

    bool EnableSingleItemFile { get; }

    bool EnableDailySummaryFile { get; }

    bool EnableStationSummaryFile { get; }

    string SummaryRoot { get; }

    string TemplateVersion { get; }
}
