using AppFramework.Service.Upload;

namespace AppFramework.Module
{
    /// <summary>
    /// 模块上传编排贡献（需求2）：模块自己决定「本测试类型实际要往各通道发什么」。
    ///
    /// 与 <see cref="IModulePersistenceContribution"/> 的分工：
    /// 持久化面决定「写什么进历史/文件」，上传面决定「发什么给 MES/IoT/数采/MQTT」，
    /// 两者互不替代——例如全部测试项都入库，但 MES 只发参与判定的项。
    /// </summary>
    public interface IModuleUploadContribution
    {
        /// <summary>
        /// 为一次测试结果产出上传编排。
        /// 返回 null 或空 <see cref="UploadPlan.Channels"/> = 走框架全量行为（向后兼容）。
        /// 实现内不得做 IO/网络，只做纯投影（装配器在落库成功后的后台线程调用）。
        /// </summary>
        /// <param name="input">本次测试的模块/工位/结果投影</param>
        UploadPlan? BuildPlan(UploadPlanInput input);

        /// <summary>模块固定通道约束；投影失败或未产出视图时仍须保持，避免退化为全量上传。</summary>
        IReadOnlyList<string>? AllowedChannelIds => null;

        /// <summary>模块固定禁用的通道；优先于允许清单和缺省全量回退。</summary>
        IReadOnlyList<string> ExcludedChannelIds => [];
    }

    /// <summary>
    /// 模块上传编排贡献提供者（<see cref="ITestModuleDescriptor"/> 第六面）。
    /// </summary>
    public interface IModuleUploadContributionProvider
    {
        /// <summary>
        /// 获取模块的上传编排贡献声明。
        /// 返回 null = 使用框架全量上传行为（向后兼容，旧模块零改动）。
        /// </summary>
        IModuleUploadContribution? UploadContribution => null;
    }
}
