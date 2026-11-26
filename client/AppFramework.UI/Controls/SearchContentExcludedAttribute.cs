namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 标记一个界面类型不参与侧栏全站内容搜索（既不贡献自己的文案，也不被宿主页面合并进去）。
    ///
    /// 为什么需要显式标注：全站内容搜索的事实源是各 View 编译后的 BAML 里的语言资源键，
    /// 组合页会把内嵌自研控件的键一起算作"这一页能搜到的文案"。这对同页可见的子控件是对的，
    /// 但对"要再点一层才出现的二级页"就是误报：侧栏会说"这页有这段文字"，跳过去却看不到。
    /// BAML 是扁平的字符串表，反查不出某个键属于哪一层界面，所以这一层判断只能由人来标注。
    ///
    /// 用法边界（判定标准写死在这里，避免各人凭感觉加标记）：
    /// · 弹窗类（<c>Window</c> / <c>hc:Window</c> 派生）由 <c>PageTextIndex</c> 自动排除，不需要标；
    /// · 与宿主同屏、切 Tab 或滚动就能看到的内嵌控件不要标（标了就是把可搜内容删掉）；
    /// · 需要独立导航/弹出才出现的整页控件（例如以后从某页二级进入的编辑页）才标，并写明入口。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public sealed class SearchContentExcludedAttribute : Attribute
    {
    }
}
