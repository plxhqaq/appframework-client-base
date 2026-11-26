using AppFramework.Core.Config.Model.Base;

namespace AppFramework.Core.Themes
{
    /// <summary>
    /// 全局主题管理抽象（G7-4）。
    /// <para>
    /// 用途：让 ViewModel 等消费方通过依赖注入获得主题服务，而不必直接引用静态门面的具体类型；
    /// 单元测试可注入假实现。容器注册的始终是 <see cref="ThemeManager.Instance"/> 同一进程级实例，
    /// 以保证换肤对 <c>Application.Resources</c> 皮肤槽位的改写与 <see cref="ThemeChanged"/> 订阅方保持单一事实源、行为中性。
    /// </para>
    /// </summary>
    public interface IThemeManager
    {
        /// <summary>当前主题模型</summary>
        ThemeInfo NowThemeModel { get; set; }

        /// <summary>主题变更事件，供视图模型订阅以同步选择状态</summary>
        event Action? ThemeChanged;

        /// <summary>切换主题</summary>
        /// <param name="themeType">目标主题</param>
        /// <param name="isForcedRefresh">即便目标与当前相同，也强制重挂皮肤字典</param>
        ThemeInfo ChangeTheme(ThemeTypes themeType, bool isForcedRefresh = false);
    }
}
