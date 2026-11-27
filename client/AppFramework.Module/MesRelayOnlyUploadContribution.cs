using AppFramework.Service.Upload;

namespace AppFramework.Module;

/// <summary>只允许通过 MES 中转站上报的模块上传策略。</summary>
public sealed class MesRelayOnlyUploadContribution : IModuleUploadContribution
{
    public static readonly MesRelayOnlyUploadContribution Instance = new();

    public IReadOnlyList<string> AllowedChannelIds { get; } = [UploadChannelIds.MesRelay];

    public UploadPlan BuildPlan(UploadPlanInput input) => new(
        [new UploadChannelPlan(UploadChannelIds.MesRelay, null)],
        AllowedChannelIds);
}
