using HandyControl.Controls;

namespace AppFramework.UI.Notifications
{
    /// <summary>
    /// Growl 通道：把统一入口的四种级别 1:1 映射到 HandyControl 的 Growl，
    /// 保持"切回 Growl 后行为与收口前完全一致"，不夹带任何自建控件的语义。
    /// </summary>
    public sealed class GrowlMessageChannel : IAppMessageChannel
    {
        /// <inheritdoc />
        public void Show(AppMessageLevel level, string message, bool global)
        {
            if (global)
            {
                switch (level)
                {
                    case AppMessageLevel.Info:
                        Growl.InfoGlobal(message);
                        break;
                    case AppMessageLevel.Success:
                        Growl.SuccessGlobal(message);
                        break;
                    case AppMessageLevel.Warning:
                        Growl.WarningGlobal(message);
                        break;
                    default:
                        Growl.ErrorGlobal(message);
                        break;
                }

                return;
            }

            switch (level)
            {
                case AppMessageLevel.Info:
                    Growl.Info(message);
                    break;
                case AppMessageLevel.Success:
                    Growl.Success(message);
                    break;
                case AppMessageLevel.Warning:
                    Growl.Warning(message);
                    break;
                default:
                    Growl.Error(message);
                    break;
            }
        }
    }
}
