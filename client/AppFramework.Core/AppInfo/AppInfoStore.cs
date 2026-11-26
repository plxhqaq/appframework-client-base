using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.AppInfo
{
    /// <summary>
    /// 应用程序信息的全局访问点。视图侧（状态栏应用信息卡片）直接读 <see cref="Current"/>，
    /// 不需要沿宿主注入链往下传 —— 版本是全局静态事实，注入链纯属样板。
    ///
    /// 装配时机：App 构造函数读完 appsettings.json 的 AppInfo 节后调用 <see cref="Initialize"/>，
    /// 该时刻早于任何窗口创建，所以 <see cref="Current"/> 对绑定方而言始终已就绪，
    /// 本类因此不做变更通知（快照不可变）。
    /// </summary>
    public static class AppInfoStore
    {
        private static readonly object Sync = new();
        private static bool _initialized;
        private static AppInfoSnapshot _current = AppInfoSnapshot.Fallback;

        /// <summary>当前应用信息；未装配时为回退快照（程序集版本 + 文件写入时间）</summary>
        public static AppInfoSnapshot Current
        {
            get
            {
                lock (Sync)
                {
                    return _current;
                }
            }
        }

        /// <summary>
        /// 用配置文件里的信息覆盖回退值。只承认第一次调用，二次调用忽略并记警告
        /// （多处装配会让"版本比对"的事实源变得不确定）。
        /// </summary>
        public static void Initialize(AppInfoSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            lock (Sync)
            {
                if (_initialized)
                {
                    AppLogger.Warn("AppInfoStore.Initialize 被重复调用，后续调用已忽略。", nameof(AppInfoStore), category: LogCategory.System);
                    return;
                }

                _current = snapshot;
                _initialized = true;
            }
        }
    }
}
