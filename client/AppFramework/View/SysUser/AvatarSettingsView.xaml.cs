using AppFramework.ViewModels.SysUser;
using HandyControl.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.SysUser
{
    /// <summary>
    /// AvatarSettingsView.xaml 的交互逻辑
    /// </summary>
    public partial class AvatarSettingsView : GlowWindow, IViewFor<AvatarSettingsViewModel>
    {
        private AvatarSettingsViewModel? _viewModel;
        public AvatarSettingsViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as AvatarSettingsViewModel; }

        public AvatarSettingsView(AvatarSettingsViewModel viewModel)
        {
            InitializeComponent();
            AppFramework.UI.Controls.WindowWorkAreaFitter.Attach(this);
            ViewModel = viewModel;
            viewModel.CloseAction = () => Close();

            // G8-5：把根 DataContext 作用域的 {Binding} 改为强类型绑定（WhenActivated + OneWayBind/BindCommand/this.Bind）。
            // 保留 XAML：全部 LanguageManager/TitleElement/Placeholder 的 x:Static 动态源；hc:Watermark.Mark（object DP、string→object 无默认绑定类型转换器）；
            // UploadImagePath→StringToVisibility、SavedAvatarPaths.Count→CountToVisibility 两处转换器可见性；保存头像列表 ItemTemplate 内 item 作用域绑定
            // 及 RelativeSource 回找 VM 的 SelectSavedAvatarCommand。
            this.WhenActivated(disposables =>
            {
                this.OneWayBind(ViewModel, vm => vm.PreviewAvatar, view => view.AvatarPreviewControl.Avatar).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.PreviewStatusText, view => view.PreviewStatusTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.UploadImagePath, view => view.UploadImagePathTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.SavedAvatarPaths, view => view.SavedAvatarsItemsControl.ItemsSource).DisposeWith(disposables);

                // 三个模式 RadioButton 的 IsChecked 为普通 bool 双向（无 setter 互斥逻辑，互斥靠 GroupName/命令），this.Bind 与原 WPF TwoWay 逐字等价。
                this.Bind(ViewModel, vm => vm.IsRandomAvatarSelected, view => view.RandomAvatarRadio.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IsUploadImageSelected, view => view.UploadImageRadio.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.IsCustomPathSelected, view => view.CustomPathRadio.IsChecked).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.CustomImagePath, view => view.CustomPathTextBox.Text).DisposeWith(disposables);

                this.BindCommand(ViewModel, vm => vm.GenerateRandomGuidCommand, view => view.GenerateRandomGuidButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.UploadImageCommand, view => view.UploadImageButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.BrowsePathCommand, view => view.BrowsePathButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.LoadFromPathCommand, view => view.LoadFromPathButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveCommand, view => view.SaveButton).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.CancelCommand, view => view.CancelButton).DisposeWith(disposables);

                this.OneWayBind(ViewModel, vm => vm.IsRandomAvatarSelected, view => view.GenerateRandomGuidButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsUploadImageSelected, view => view.UploadImageButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsCustomPathSelected, view => view.BrowsePathButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsCustomPathSelected, view => view.LoadFromPathButton.IsEnabled).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsCustomPathSelected, view => view.CustomPathTextBox.IsEnabled).DisposeWith(disposables);
            });
        }
    }
}
