// ============================================================================
//  文件：ServoPressUploadContribution.cs
//  说明：伺服压机上传编排（需求2）：本测试类型实际往各通道发什么，由模块自己声明。
//        口径（对齐老程序 CommonDisplacementForceTest 的 MES / MQTT 报文）：
//        · MQTT：全量（每步 _Pressure / _Displacement，携带阈值、单位、备注、耗时）；
//        · MES：全量（mapper 只取参与判定的项）；
//        · IoT：全量（带单位，供数据采集平台留档）；
//        · 数采（DataSend）：全量；
//        · MESSendValue：只发头部 OK/NG（列表为空）。
//        通道实现与 Mapper 零改动——模块只声明视图。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Service.Upload;

namespace AppFramework.Module.ServoPress.Upload;

/// <summary>
/// 伺服压机上传编排。无状态，描述符与主页共用单例。
/// </summary>
public sealed class ServoPressUploadContribution : IModuleUploadContribution
{
    /// <summary>无状态单例（描述符与测试共用）</summary>
    public static ServoPressUploadContribution Instance { get; } = new();

    /// <summary>构造（显式 public 供 DI 以 Singleton 注册；无状态，多实例等价）</summary>
    public ServoPressUploadContribution()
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

        return new UploadPlan(
        [
            // 全量：阈值/单位/备注/耗时随投影一并透传，MQTT 侧直接对齐老程序字段
            new UploadChannelPlan(UploadChannelIds.Mqtt, all),
            new UploadChannelPlan(UploadChannelIds.Mes, all),
            new UploadChannelPlan(UploadChannelIds.IoT, all),
            new UploadChannelPlan(UploadChannelIds.DataSend, all),
            // 过站接口只需要头部（OK/NG），不发项目
            new UploadChannelPlan(UploadChannelIds.MesSendValue, []),
        ]);
    }
}
