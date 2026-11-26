using System.Windows;
using AppFramework.Core.Share.Model;
using AppFramework.ViewModels.SysUser;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// LoginUserInfoView.xaml 的交互逻辑
    /// </summary>
    public partial class UserInfoView : IViewFor<UserInfoViewModel>
    {
        private UserInfoViewModel? _viewModel;
        public UserInfoViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as UserInfoViewModel; }

        // 保留无参构造：子类 LoginUserInfoView 经 GetView<T>()（where T : new()）实例化，依赖无参构造链
        public UserInfoView()
        {
            InitializeComponent();
            ViewModel = App.RootServiceProvider.GetService<UserInfoViewModel>();

            // 用户信息页的 VM 是单例，页面本身也可能被复用：每次重新显示都回读登录态，
            // 否则会停留在上次打开时的资料，直到页内切页签触发内容重建。
            Loaded += (_, _) => ViewModel?.RefreshFromLoginUser();

            // G8-5：只迁根 DataContext 作用域的“外层壳”到 WhenActivated（本页为“只迁安全子集、风险项就地保留”的部分迁移页）。
            // 本页 VM 经 service-locator 解析（可空，非 ctor 注入）且子类 LoginUserInfoView 会在 base 构造后再置 SysUser，
            // 故用 `if (ViewModel != null)` 守卫激活注册（ViewModel 在构造期定死），保留 WPF “无 DataContext 则静默”语义、避免激活时抛异常。
            // 有意保留 XAML（高风险）：`SysUser.*` 嵌套路径（ShowUserName/Description/ShowRoleName/Telephone/Email/Remark/LastLoginTime/Gavatar/Avatar）——同 UserManagementView 内层 EditUser.* 风险；
            // 逐行 `Visibility={Binding IsChecked, ElementName=UserInfoEditToggle/OtherInfoEditToggle}` 跨控件镜像、Style 内 DataTrigger（IsUserAvailable/HasCustomAvatar）、各 x:Static 标签。
            if (ViewModel != null)
            {
                this.WhenActivated(disposables =>
                {
                    // 用户信息区可用态：表单区显隐（原 Boolean2VisibilityConverter → lambda）+ 头像登录态（自定义 bool DP）
                    this.OneWayBind(ViewModel, vm => vm.IsUserAvailable, view => view.UserInfoFormGrid.Visibility,
                        v => v ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                    this.OneWayBind(ViewModel, vm => vm.IsUserAvailable, view => view.AvatarControlHost.IsLoggedIn).DisposeWith(disposables);
                    // 头像设置命令：AvatarControl.Command 是自定义 ICommand DP（非 ButtonBase）。
                    // BindCommand 的 target 必须是“控件表达式”（框架需在控件上查找 Command 属性/事件），
                    // 传入 Command 属性本身会静默不绑定（无异常、无日志）——直接按 WPF 语义赋值 DP。
                    AvatarControlHost.Command = ViewModel.AvatarSettingsCommand;
                    // 两分区编辑开关（双向；setter 内“退出编辑→自动保存”，ReactiveUI 平铺双向 this.Bind 与 WPF TwoWay(PropertyChanged) 等价）
                    this.Bind(ViewModel, vm => vm.IsUserInfoEditing, view => view.UserInfoEditToggle.IsChecked).DisposeWith(disposables);
                    this.Bind(ViewModel, vm => vm.IsOtherInfoEditing, view => view.OtherInfoEditToggle.IsChecked).DisposeWith(disposables);
                });
            }
        }
    }

    public partial class LoginUserInfoView : UserInfoView
    {
        public LoginUserInfoView() : base()
        {
            var provider = App.RootServiceProvider;
            var res = provider?.GetService<SysSharedResources>();
            if (ViewModel != null && res != null)
            {
                ViewModel.SysUser = res.NowLoginUser;
            }
        }
    }
}
