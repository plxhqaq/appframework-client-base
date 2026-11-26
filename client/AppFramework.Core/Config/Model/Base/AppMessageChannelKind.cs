namespace AppFramework.Core.Config.Model.Base
{
    /// <summary>
    /// 应用内提示的通道选择（<c>SoftwareSettings.MessageChannel</c> 的取值类型）。
    ///
    /// 本枚举是配置模型的纯数据，因此留在 Core；实现（Growl 通道 / 自建顶部提示通道）与统一入口
    /// <c>AppMessage</c> 全部在 AppFramework.UI —— Core 不能反向引用 UI，把枚举放到 UI 会让
    /// <c>SoftwareSettings</c> 无法引用它，进而工程引用成环。
    ///
    /// 【顺序红线】软件设置页的单选按钮用 <c>EnumEqualsToBooleanConverter</c> + 数字参数比对枚举值，
    /// 界面上的排列顺序与这里的数值无关；改动数值会让已保存的配置指向另一个通道，不要为了"界面顺序好看"重排。
    /// </summary>
    public enum AppMessageChannelKind
    {
        /// <summary>
        /// HandyControl 的 Growl（应用内右上角通知区）
        /// </summary>
        Growl = 0,
        /// <summary>
        /// 自建顶部轻提示（Ant Design Message 式，顶部居中滑入后自动消失）—— 默认
        /// </summary>
        TopToast = 1,
    }
}
