namespace AppFramework.Services;

/// <summary>
/// 导航视图解析服务（G7-3）：把「按 Type 从 DI 容器取 View 实例」这类服务定位收敛到单一基础设施类，
/// 让 <c>MainViewModel</c> 等业务 VM 不再直接触碰宿主全局容器。
/// 容器经构造函数注入（组合根已 <c>AddSingleton&lt;IServiceProvider&gt;</c>），本接口把「合法持有容器」
/// 的职责限定在这一个类，其余消费方只依赖抽象。
/// </summary>
public interface INavigationService
{
    /// <summary>按视图类型解析已注册的 View 实例；未注册返回 null（由调用方兜底，与旧导航路径一致）。</summary>
    object? ResolveView(Type viewType);

    /// <summary>按泛型解析 View 实例（模态登录窗等强类型场景）；未注册返回 null。</summary>
    TView? ResolveView<TView>() where TView : class;
}
