using AppFramework.Data.Processing.Models;
using AppFramework.Service.Upload;

namespace AppFramework.Module.HipotTest.Upload
{
    /// <summary>
    /// 绝缘耐压测试上传编排（需求2）：本测试类型实际往各通道发什么，由模块自己声明。
    ///
    /// 口径（可按现场协议调整，改这里即可，通道实现与 Mapper 零改动）：
    /// · MES：只发参与判定的项（直流耐压/绝缘电阻及其判定）；
    /// · IoT：全量产出项（含未判定，供数据采集平台留档）；
    /// · 数采（DataSend）：只发两个关键步骤结果（直流耐压、绝缘电阻）；
    /// · MQTT：全量 + <c>TestType=HipotTest</c> 常量项（下游按测试类型分流）。
    ///
    /// 关键项名直接取 <see cref="HipotTestResultComposer"/> 的稳定常量（与持久化/报表列同源）。
    /// </summary>
    public sealed class HipotUploadContribution : IModuleUploadContribution
    {
        /// <summary>补充项名（测试类型常量，MQTT 下游分流用）</summary>
        public const string TestTypeItemName = "TestType";

        /// <summary>无状态单例（描述符与测试共用）</summary>
        public static HipotUploadContribution Instance { get; } = new();

        private HipotUploadContribution()
        {
        }

        /// <inheritdoc />
        public UploadPlan? BuildPlan(UploadPlanInput input)
        {
            ArgumentNullException.ThrowIfNull(input);

            List<UploadItemProjection> all =
                [.. input.ExecutionResult.ItemResults.Select(UploadItemProjection.From)];
            if (all.Count == 0)
            {
                // 无产出项：不干预，交给装配器（全量即空，行为与改造前一致）
                return null;
            }

            List<UploadItemProjection> judged = [.. all.Where(item => item.IsJudged)];
            List<UploadItemProjection> key = [.. all.Where(item => IsKeyItem(item.ItemName))];

            return new UploadPlan(
            [
                new UploadChannelPlan(UploadChannelIds.Mes, judged),
                new UploadChannelPlan(UploadChannelIds.IoT, all),
                new UploadChannelPlan(UploadChannelIds.DataSend, key.Count > 0 ? key : all),
                new UploadChannelPlan(
                    UploadChannelIds.Mqtt,
                    all,
                    ExtraItems:
                    [
                        new UploadItemProjection(
                            TestTypeItemName, null, HipotTestContext.ModuleIdValue, IsOk: true, IsJudged: false, Level: null),
                    ]),
            ]);
        }

        /// <summary>关键步骤结果项（与结果合成器的稳定常量名同源）</summary>
        private static bool IsKeyItem(string itemName) =>
            string.Equals(itemName, HipotTestResultComposer.DcItemName, StringComparison.Ordinal)
            || string.Equals(itemName, HipotTestResultComposer.IrItemName, StringComparison.Ordinal);
    }
}
