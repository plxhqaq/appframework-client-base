namespace AppFramework.Core.Config.Model.Base
{
    public enum AppCloseEventType
    {
        /// <summary>
        /// 显示关闭确认框
        /// </summary>
        ShowCloseConfirmation = 0,
        /// <summary>
        /// 最小化到系统托盘
        /// </summary>
        MinimizeToSystemTray = 1,
        /// <summary>
        /// 直接关闭
        /// </summary>
        CloseDirectly = 2,
    }
}
