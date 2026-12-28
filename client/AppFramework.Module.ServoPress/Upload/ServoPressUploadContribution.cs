// ============================================================================
//  文件：ServoPressUploadContribution.cs
//  说明：伺服压机上传编排（各通道发什么由模块决定；通道协议不改）。
//        · 压机 OK：按数据链输出项上传（MES 仅已判定项；MQTT/IoT/DataSend 全量）；
//        · 压机 NG/异常：整体 FAIL，数据链项全部按 FAIL 投影（沿用老程序“驱动器 NG 全项 NG”
//          口径，保证 MES FailedItems 非空），并附带“压机判定”项（NG/异常原因）；
//        · MESSendValue 仅发总结果头部，不发项目。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress;
using AppFramework.Service.Upload;

namespace AppFramework.Module.ServoPress.Upload;

public sealed class ServoPressUploadContribution : IModuleUploadContribution
{
    public static ServoPressUploadContribution Instance { get; } = new();

    public ServoPressUploadContribution()
    {
    }

    public UploadPlan? BuildPlan(UploadPlanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        IReadOnlyList<TestItemResult> results = input.ExecutionResult.ItemResults;
        if (results.Count == 0)
        {
            return null;
        }

        bool pressFailed = results.Any(i =>
            string.Equals(i.ItemName, ServoPressResultEvaluator.PressResultItemName, StringComparison.Ordinal) && i.IsJudged && !i.IsOk);

        List<UploadItemProjection> all = [];
        foreach (TestItemResult item in results)
        {
            UploadItemProjection projection = UploadItemProjection.From(item);
            if (pressFailed && !string.Equals(item.ItemName, ServoPressResultEvaluator.PressResultItemName, StringComparison.Ordinal))
            {
                // 压机侧 NG/异常：软件范围判定未生效；对外按 FAIL 投影并标记已判定
                projection = projection with
                {
                    IsOk = false,
                    IsJudged = true,
                    Remark = string.IsNullOrWhiteSpace(projection.Remark) ? "压机侧未通过" : projection.Remark
                };
            }
            all.Add(projection);
        }

        // MES TestUpload 只发 Passed/FailedItems：压机 OK 时数据链项未设范围（IsJudged=false）也按 PASS 上送，
        // 保证默认“最大压力”项不会因未配软件范围而从 MES 明细中消失；压机 NG 时上一段已全项 FAIL。
        List<UploadItemProjection> mesItems = [.. all.Select(i => i.IsJudged ? i : i with { IsJudged = true })];

        return new UploadPlan(
        [
            new UploadChannelPlan(UploadChannelIds.Mqtt, all),
            new UploadChannelPlan(UploadChannelIds.Mes, mesItems),
            new UploadChannelPlan(UploadChannelIds.IoT, all),
            new UploadChannelPlan(UploadChannelIds.DataSend, all),
            new UploadChannelPlan(UploadChannelIds.MesSendValue, []),
        ]);
    }
}
