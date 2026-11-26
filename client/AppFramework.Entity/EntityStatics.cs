namespace AppFramework.Entity
{
    /// <summary>
    /// Entity 层通过此静态委托访问外部能力（本地化、密码验证），
    /// 使 Entity 工程无需引用 Core，保持 POCO 特性。
    /// 由组合根（App.xaml.cs）在启动时注入实现。
    /// </summary>
    public static class EntityStatics
    {
        /// <summary>
        /// 本地化翻译委托：key → 当前语言的显示文本。
        /// 默认行为：直接返回 key（降级为英文键名显示）。
        /// </summary>
        public static Func<string, string> Localizer { get; set; } = static key => key;

        /// <summary>
        /// 密码验证委托：(明文, 盐, 哈希) → 是否匹配。
        /// 默认行为：抛出异常（表示组合根未注入）。
        /// </summary>
        public static Func<string, byte[], byte[], bool> PasswordVerifier { get; set; }
            = static (_, _, _) => throw new InvalidOperationException("EntityStatics.PasswordVerifier not configured");

        /// <summary>
        /// 语言切换时由组合根触发，供需要通知 UI 的实体订阅。
        /// </summary>
        public static event Action? LocalizationChanged;

        /// <summary>由组合根调用，触发语言变更通知。</summary>
        public static void RaiseLocalizationChanged() => LocalizationChanged?.Invoke();
    }
}
