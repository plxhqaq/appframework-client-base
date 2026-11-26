using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels
{
    /// <summary>
    /// 错误页面的ViewModel，用于显示页面加载异常信息
    /// </summary>
    public class ErrorViewModel : ViewModelBase
    {
        private string _errorTitle = LanguageManager.Instance["ERV_DefaultErrorTitle"];
        /// <summary>
        /// 错误标题
        /// </summary>
        public string ErrorTitle
        {
            get => _errorTitle;
            set => this.RaiseAndSetIfChanged(ref _errorTitle, value);
        }

        private string _errorMessage = LanguageManager.Instance["ERV_DefaultErrorMessage"];
        /// <summary>
        /// 错误消息
        /// </summary>
        public string ErrorMessage
        {
            get => _errorMessage;
            set => this.RaiseAndSetIfChanged(ref _errorMessage, value);
        }

        private string _errorDetails = string.Empty;
        /// <summary>
        /// 错误详细信息（异常堆栈等）
        /// </summary>
        public string ErrorDetails
        {
            get => _errorDetails;
            set => this.RaiseAndSetIfChanged(ref _errorDetails, value);
        }

        private string _originalPageName = string.Empty;
        /// <summary>
        /// 原始请求的页面名称
        /// </summary>
        public string OriginalPageName
        {
            get => _originalPageName;
            set => this.RaiseAndSetIfChanged(ref _originalPageName, value);
        }

        /// <summary>
        /// 返回主页命令
        /// </summary>
        public ReactiveCommand<RxVoid, RxVoid> ReturnToHomeCommand { get; }

        /// <summary>
        /// 重新加载页面命令
        /// </summary>
        public ReactiveCommand<RxVoid, RxVoid> ReloadPageCommand { get; }

        /// <summary>由宿主 MainViewModel 创建错误页时注入的导航回调（导航键 → 执行壳层 SelectCmd）。
        /// 取代原先在命令内从宿主全局容器反查 MainViewModel 的服务定位：
        /// ErrorView 本就由 MainViewModel 构造，把其导航能力以回调直接传入，既消除壳↔错误页的容器往返，
        /// 也让本 VM 不再触碰宿主全局容器。null（设计期/无参构造）时命令静默不执行，与旧路径容器未就绪时行为一致。</summary>
        private readonly Action<string>? _navigateToPage;

        /// <summary>
        /// 初始化ErrorViewModel（设计期/兼容用，导航回调为空）
        /// </summary>
        public ErrorViewModel() : this(null)
        {
        }

        private ErrorViewModel(Action<string>? navigateToPage)
        {
            _navigateToPage = navigateToPage;

            // 初始化命令
            ReturnToHomeCommand = ReactiveCommand.Create(() =>
            {
                try
                {
                    // 经注入回调切换到主页（不再从全局容器反查 MainViewModel）
                    // 导航键与侧栏 HomeMenuItem 同键：原先传的是资源文本，文案一改就落到 ExecuteSelectCmd 的未知键回退分支
                    _navigateToPage?.Invoke("HomeMenuItem");
                }
                catch (Exception ex)
                {
                    // 添加错误日志记录
                    AppLogger.Error(LanguageManager.Instance["ERV_ReturnHomeFailedLogPrefix"] + ex.Message, category: LogCategory.UserAction);
                }
            });

            ReloadPageCommand = ReactiveCommand.Create(() =>
            {
                try
                {
                    // 经注入回调重新加载原始页面
                    if (!string.IsNullOrEmpty(OriginalPageName) && _navigateToPage != null)
                    {
                        // 正确执行命令
                        AppMessage.Success(LanguageManager.Instance["ERV_ReloadAttemptSuccessText"]);
                        _navigateToPage(OriginalPageName);
                    }
                }
                catch (Exception ex)
                {
                    // 添加错误日志记录
                    AppLogger.Error(LanguageManager.Instance["ERV_ReloadPageFailedLogPrefix"] + ex.Message, category: LogCategory.UserAction);
                    AppMessage.Error(LanguageManager.Instance["ERV_ReloadPageFailedGrowlPrefix"] + ex.Message);
                }
            });
        }

        /// <summary>
        /// 使用异常信息初始化ErrorViewModel
        /// </summary>
        /// <param name="ex">异常对象</param>
        /// <param name="pageName">请求的页面名称</param>
        /// <param name="navigateToPage">宿主 MainViewModel 注入的导航回调（导航键 → 壳层 SelectCmd）</param>
        public ErrorViewModel(Exception ex, string pageName = "", Action<string>? navigateToPage = null) : this(navigateToPage)
        {
            ErrorMessage = ex.Message;
            ErrorDetails = ex.ToString();
            OriginalPageName = pageName;
        }
    }
}
