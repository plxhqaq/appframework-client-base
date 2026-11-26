namespace AppFramework.UI.Notifications
{
    /// <summary>居中弹窗的用户操作结果。</summary>
    public enum CenteredNoticeResult
    {
        /// <summary>无结果（自动关闭、去重续期命中或窗口被系统关闭）</summary>
        None,
        /// <summary>确认（解锁模式下代表校验通过并放行关闭）</summary>
        Ok,
        /// <summary>取消</summary>
        Cancel,
    }

    /// <summary>居中弹窗显示的按钮组合。</summary>
    public enum NoticeButtons
    {
        /// <summary>仅「确定」</summary>
        Ok,
        /// <summary>「确定」+「取消」</summary>
        OkCancel,
    }

    /// <summary>居中提示弹窗（<see cref="Controls.CenteredNoticeWindow"/>）的入参模型。
    /// 仅用于“系统自带弹窗”同形的轻量提示（信息/警告/错误 + 确定/取消），不涉及解锁与闪烁
    /// （那些属于独立的 <see cref="Controls.PermissionUnlockWindow"/>）。
    /// 阻塞与非阻塞共用同一份描述，差别只在调用方用 <c>ShowDialog</c> 还是 <c>Show</c>
    /// （由 <see cref="NotificationManager"/> 决定），因此这里不含"是否阻塞"字段。</summary>
    public sealed class CenteredNoticeOptions
    {
        /// <summary>标题；留空则按 <see cref="Level"/> 取本地化默认标题</summary>
        public string? Title { get; init; }

        /// <summary>正文（保证非空白，空消息在门面处已丢弃）</summary>
        public string Message { get; init; } = string.Empty;

        /// <summary>级别（决定标题配色与默认标题文案）</summary>
        public AppMessageLevel Level { get; init; } = AppMessageLevel.Info;

        /// <summary>按钮组合（确定 / 确定+取消）</summary>
        public NoticeButtons Buttons { get; init; } = NoticeButtons.Ok;

        /// <summary>非阻塞超时自动关闭时长；null=不自动关闭</summary>
        public TimeSpan? AutoClose { get; init; }
    }
}
