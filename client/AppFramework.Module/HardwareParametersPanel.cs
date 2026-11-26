// ============================================================================
//  文件：HardwareParametersPanel.cs
//  说明：需求4（伺服压机独立硬件）参数面板契约面。
//
//  背景：模块专属参数原先挂在「工位」（StationHardwareConfig.ModuleSectionJson），
//  但按设备归属语义，一台压机的安装/调试参数属于设备本身，多工位共用同一台压机时
//  必须共享同一份参数。因此参数下沉到硬件实例（ServoPressInstanceConfig.ParametersJson），
//  由模块自己编解码，宿主只负责搬运这段 JSON。
//
//  分工：
//    · 宿主（硬件设置页）只认本接口：Load 传入 JSON + 标脏回调，WriteTo 取回 JSON，
//      Validate 取回错误文案；面板实例由模块描述符
//      ITestModuleDescriptor.CreateHardwareParametersPanel 产出，
//      渲染走隐式 DataTemplate——宿主不引用任何模块类型，无 #if 也能编译；
//    · 模块（如伺服压机）实现本接口，把自有参数段（强类型 Section）反序列化/序列化，
//      并对外暴露面板 ViewModel 供 DataTemplate 渲染。
//
//  回归保证：旧模块不实现本面（DIM 默认 null）→ 宿主不显示参数区，
//  配置里的 ParametersJson 原样保留（不丢旧配置）。
// ============================================================================

namespace AppFramework.Module
{
    /// <summary>
    /// 硬件实例参数面板契约（需求4）：把「模块专属设备参数」的编解码权交给模块，
    /// 宿主只按硬件类别与类型创建面板并把 JSON 原样搬运。
    ///
    /// 约定：
    ///  · 面板持有自己的参数副本，<see cref="Load"/> 之后所有编辑都落在副本上；
    ///  · <see cref="WriteTo"/> 必须返回「完整、可独立反序列化」的 JSON（宿主不再合并任何片段）；
    ///  · <paramref name="changed"/> 由宿主提供，面板在任意编辑动作后调用以标脏（驱动保存按钮状态）；
    ///  · <see cref="Validate"/> 返回的错误文案由宿主聚合后阻断保存。
    /// </summary>
    public interface IHardwareParametersPanel
    {
        /// <summary>
        /// 载入参数：<paramref name="parametersJson"/> 为上次保存的 JSON（空 = 首次使用，面板回退出厂默认）；
        /// <paramref name="changed"/> 供面板标脏。
        /// </summary>
        void Load(string parametersJson, Action changed);

        /// <summary>把面板编辑结果序列化为 JSON（返回空串 = 尚无参数，宿主原样保存空串）。</summary>
        string WriteTo();

        /// <summary>校验面板字段；返回空 = 通过（默认实现 = 无约束，旧面板零改动）。</summary>
        IReadOnlyList<string> Validate() => [];
    }
}
