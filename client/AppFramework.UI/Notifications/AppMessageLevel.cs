namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// 提示级别。取值语义与 HandyControl 的 Growl 方法一一对应，
    /// 换通道（自建顶部提示）时不改变"这是什么级别的提示"的判断标准。
    /// </summary>
    public enum AppMessageLevel
    {
        /// <summary>普通信息</summary>
        Info,
        /// <summary>操作成功</summary>
        Success,
        /// <summary>可继续的警告</summary>
        Warning,
        /// <summary>操作失败</summary>
        Error,
    }
}
