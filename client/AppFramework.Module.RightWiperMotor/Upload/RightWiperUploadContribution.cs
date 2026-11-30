using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Service.Upload;

namespace AppFramework.Module.RightWiperMotor.Upload;

public sealed class RightWiperUploadContribution : IModuleUploadContribution
{
    public static RightWiperUploadContribution Instance { get; } = new();

    private RightWiperUploadContribution()
    {
    }

    public UploadPlan? BuildPlan(UploadPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        List<UploadItemProjection> completed = [.. input.ExecutionResult.ItemResults
            .Where(IsCompleted)
            .Select(UploadItemProjection.From)];
        UploadHeaderProjection header = new()
        {
            OverallOk = input.ExecutionResult.OverallOk,
        };
        UploadChannelPlan[] channels =
        [
            Channel(UploadChannelIds.Mes, completed, header),
            Channel(UploadChannelIds.MesSendValue, completed, header),
            Channel(UploadChannelIds.IoT, completed, header),
            Channel(UploadChannelIds.DataSend, completed, header),
            Channel(UploadChannelIds.Mqtt, completed, header),
        ];

        return new UploadPlan(channels)
        {
            ExcludedChannelIds = [UploadChannelIds.MesRelay],
        };
    }

    private static UploadChannelPlan Channel(
        string channelId,
        IReadOnlyList<UploadItemProjection> items,
        UploadHeaderProjection header) => new(channelId, items, header);

    private static bool IsCompleted(TestItemResult item) =>
        item.ItemName is RightWiperResultProjection.RotationDirectionItemName or RightWiperResultProjection.TakebackHallItemName
            ? !string.IsNullOrEmpty(item.StringValue)
            : item.Value.HasValue;
}
