using System.Windows.Input;

namespace AppFramework.View
{
    /// <summary>
    /// 未登录提示视图：居中显示登录图标、提示文案与登录按钮。
    /// 轻量无 ViewModel，登录命令经 CLR 属性由宿主注入。
    /// 基类用完全限定名：项目同时启用了 WPF 与 WinForms，UserControl 存在二义性。
    /// </summary>
    public partial class LoginPromptView : System.Windows.Controls.UserControl
    {
        public LoginPromptView()
        {
            InitializeComponent();
        }

        /// <summary>登录命令（由 MainViewModel 注入，点击登录按钮执行）</summary>
        public ICommand? LoginCommand
        {
            get { return LoginButton.Command; }
            set { LoginButton.Command = value; }
        }
    }
}
