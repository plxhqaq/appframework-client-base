using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Services;

/// <summary>
/// <see cref="INavigationService"/> 的容器实现：持有注入的 <see cref="IServiceProvider"/>，
/// 是应用内唯一按 Type 做服务定位的收敛点（G7-3）。刻意用 <c>GetService</c>（未注册返回 null，
/// 由调用方兜底）而非会抛异常的必得式解析，与旧导航路径的 null 兜底行为保持一致。
/// </summary>
public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _services;

    public NavigationService(IServiceProvider services)
    {
        _services = services;
    }

    public object? ResolveView(Type viewType) => _services.GetService(viewType);

    public TView? ResolveView<TView>() where TView : class => _services.GetService<TView>();
}
