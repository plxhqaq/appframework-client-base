using System;
using System.Windows;
using System.Windows.Threading;
using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;
#if LICENSE_GUARD
using AppFramework.Core.Utils;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace AppFramework.View.Setting
{
    /// <summary>
    /// VersionUpdateView.xaml 的交互逻辑（「关于」页，原 ST-12 版本与更新页）。
    /// 与其它 Setting 页同构：<see cref="IViewFor{T}"/> 显式接 DataContext。
    /// 页序：应用信息卡 → 授权信息卡（仅授权版） → 检查更新卡；
    /// 载入时刷新一次只读区；运行时长与状态栏同源，页面打开期间由秒级定时器持续刷新（离页即停）。
    /// </summary>
    public partial class VersionUpdateView : IViewFor<VersionUpdateViewModel>
    {
        private VersionUpdateViewModel? _viewModel;

        // 运行时长秒级刷新定时器：只在页面处于视觉树内（Loaded~Unloaded）时运行，离页停表避免后台空转。
        private readonly DispatcherTimer _runTimeTimer = new() { Interval = TimeSpan.FromSeconds(1) };

        public VersionUpdateViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as VersionUpdateViewModel; }

        public VersionUpdateView(VersionUpdateViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

#if LICENSE_GUARD
            // 授权信息并入关于页（仅授权版显示）：控件类型位于被裁剪目录，XAML 不支持条件编译，
            // 所以 XAML 侧只留空宿主 ContentControl，挂载写在这里（与 SoftwareSettingView 同范式）。
            // 再按产品身份收口：不带授权的产品线即使编进了授权程序集，也不挂载该区域。
            if (AppBranchIdentity.IsLicensed)
            {
                LicenseInfoHost.Content = new AppFramework.View.Licensing.LicenseInfoCard(
                    App.RootServiceProvider.GetRequiredService<AppFramework.Services.Licensing.ILicenseService>());
                LicenseInfoHost.Visibility = Visibility.Visible;
            }
#endif

            // G8-5：把根 DataContext 作用域绑定（只读文本/下载进度/命令/双向 SaveButtonState/可见性）迁到强类型。
            // 保留 XAML：各 x:Static LanguageManager.Instance[..]/FontSizeManager 动态源；Style 内 DataTrigger（{Binding Description}/空判定）。
            this.WhenActivated(disposables =>
            {
                // 页标题「关于 {产品名}」：语言切换由 VM 重算后回抬
                this.OneWayBind(ViewModel, vm => vm.PageTitle, view => view.PageTitleTextBlock.Text).DisposeWith(disposables);

                // 应用信息（只读文本；分支为安装器固化后的快照值，需求3 不再提供切换入口）
                this.OneWayBind(ViewModel, vm => vm.ProductName, view => view.ProductNameTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Version, view => view.VersionBadgeTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.UpdateTime, view => view.UpdateTimeTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Description, view => view.DescriptionTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.RunTimeText, view => view.RunTimeTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CurrentBranchText, view => view.CurrentBranchTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ServerStateText, view => view.ServerStateTextBlock.Text).DisposeWith(disposables);

                // Tab1 检查更新（命令 + 双向按钮态 + 结果文本）
                this.BindCommand(ViewModel, vm => vm.CheckUpdateCommand, view => view.CheckUpdateButton).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.CheckUpdateState, view => view.CheckUpdateButton.SaveButtonState).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.UpdateStatusText, view => view.UpdateStatusTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.HasUpdate, view => view.UpdateDetailPanel.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.LatestVersion, view => view.LatestVersionTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Version, view => view.LocalVersionTextBlock.Text).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ReleaseNotes, view => view.ReleaseNotesTextBlock.Text).DisposeWith(disposables);
                // 更新内容卡片：服务端没填 release_notes 就整卡不占位（不留一个空壳灰块）
                this.OneWayBind(ViewModel, vm => vm.ReleaseNotes, view => view.ReleaseNotesCard.Visibility,
                    text => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.DownloadPercent, view => view.DownloadProgressBar.Value).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsDownloadIndeterminate, view => view.DownloadProgressBar.IsIndeterminate).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.DownloadText, view => view.DownloadTextBlock.Text).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.DownloadAndInstallCommand, view => view.DownloadInstallButton).DisposeWith(disposables);
                // 取消下载（需求2）：只在下载中占位；CanExecute 同样绑 IsDownloading，隐藏与禁用同一判据不矛盾
                this.BindCommand(ViewModel, vm => vm.CancelDownloadCommand, view => view.CancelButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.IsDownloading, view => view.CancelButton.Visibility,
                    value => value ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
            });

            Loaded += (_, _) =>
            {
                ViewModel?.Refresh();
                // 进入页面后运行时长逐秒跳动（与状态栏时钟同口径），不再停留在打开时的快照。
                _runTimeTimer.Tick += OnRunTimeTick;
                _runTimeTimer.Start();
            };
            Unloaded += (_, _) =>
            {
                _runTimeTimer.Stop();
                _runTimeTimer.Tick -= OnRunTimeTick;
            };
        }

        private void OnRunTimeTick(object? sender, EventArgs e) => ViewModel?.RefreshRunTime();
    }
}
