namespace AppFramework.Core.Config.Model.Base
{
    /// <summary>
    /// 自动清理模式：建议 + 待人工确认，或明确自动执行。
    /// </summary>
    public enum AutoCleanupMode
    {
        /// <summary>建议模式：后台检测过期数据后发出清理建议，等待人工确认后执行。</summary>
        Suggest = 0,

        /// <summary>自动模式：低峰期（全部工位 Idle）自动执行清理，无需人工确认。</summary>
        Auto = 1,
    }
}
