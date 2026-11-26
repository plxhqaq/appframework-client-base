using AppFramework.Module;

namespace AppFramework.Services;

/// <summary>
/// 工位主页 ViewModel 工厂（G7-7 生命周期主体）：把「按工位构造主页 VM」收敛到容器托管的单一工厂，
/// 让 <c>HomeViewModel</c> 不再自己持有各服务字段去手工拼装 <c>StationViewModel</c>。
/// 混合策略与改造前一致：模块自定义主页优先（复合工位），返回 null 则回退宿主共享默认 <c>StationViewModel</c>。
/// 工位运行时 <c>context</c> 是运行期工位实例、非容器服务，故由调用方在创建时传入，
/// 其余依赖由工厂经构造函数从容器解析（即 StationViewModel「纳入容器」构造的落点）。
/// </summary>
public interface IStationViewModelFactory
{
    /// <summary>为指定工位创建主页 VM：模块自定义页优先，否则容器解析依赖构造宿主默认 StationViewModel。</summary>
    /// <param name="context">工位运行时（状态机/曲线快照/档案/结果数据源，编排服务装配时捕获）</param>
    /// <param name="module">工位绑定的测试模块描述符（可为 null，则直接走宿主默认页）</param>
    object Create(IStationRuntime context, ITestModuleDescriptor? module);
}
