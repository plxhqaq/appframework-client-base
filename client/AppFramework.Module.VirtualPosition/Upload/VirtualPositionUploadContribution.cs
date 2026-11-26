using AppFramework.Data.Processing.Models;
using AppFramework.Service.Upload;

namespace AppFramework.Module.VirtualPosition.Upload
{
    /// <summary>
    /// 虚位测试上传编排（需求2）：本测试类型实际往各通道发什么，由模块自己声明。
    ///
    /// 口径（可按现场协议调整，改这里即可，通道实现与 Mapper 零改动）：
    /// · MES：只发参与判定的项；
    /// · IoT：全量产出项（含未判定，供数据采集平台画曲线）；
    /// · 数采（DataSend）：只发 Go/Back/Go2/Total 四个关键项；
    /// · MQTT：全量 + <c>TestType=VirtualPosition</c> 常量项。
    ///
    /// 关键项名与 <c>VirtualPositionModuleDescriptor.DataSources</c> 的数据源键同源（输出节点默认名），
    /// 用户改过输出节点名时 Key 匹配会落空——此时退化为全量，保证不会「一项都不发」。
    /// </summary>
    public sealed class VirtualPositionUploadContribution : IModuleUploadContribution
    {
        /// <summary>补充项名（测试类型常量，MQTT 下游分流用）</summary>
        public const string TestTypeItemName = "TestType";

        /// <summary>关键项名（与数据源键同源：Go/Back/Go2/Total）</summary>
        private static readonly string[] KeyItemNames = ["Go", "Back", "Go2", "Total"];

        /// <summary>无状态单例（描述符与测试共用）</summary>
        public static VirtualPositionUploadContribution Instance { get; } = new();

        private VirtualPositionUploadContribution()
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
            List<UploadItemProjection> key = [.. all.Where(item =>
                KeyItemNames.Contains(item.ItemName, StringComparer.OrdinalIgnoreCase))];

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
                            TestTypeItemName, null, VirtualPositionContext.ModuleIdValue, IsOk: true, IsJudged: false, Level: null),
                    ]),
            ]);
        }
    }
}
